"""
Sound-based bite detector for WoW 3.3.5a fishing.
Captures system audio output (loopback via WASAPI), detects splash sound,
and serves bite status via HTTP on localhost:47777.

Usage:
    python sound_detector.py [--host 127.0.0.1] [--port 47777]
                             [--threshold 0.15] [--window-ms 100]
                             [--cooldown-ms 1500]

Endpoints:
    GET /bite  -> {"bite": true/false, "timestamp": 1234567890.xxx}
    GET /health -> {"status": "ok", "device": "..."}
    GET /stats  -> {"total_bites": N, "uptime_seconds": X}
"""

import argparse
import collections
import json
import math
import struct
import sys
import threading
import time
from http.server import HTTPServer, BaseHTTPRequestHandler

import numpy as np
import pyaudio


# ---------------------------------------------------------------------------
# Constants – tuned for WoW 3.3.5a fishing splash
# ---------------------------------------------------------------------------
# WoW fishing splash characteristics:
#   - short burst (~150-400 ms)
#   - wide frequency range (water splash = noise-like)
#   - significant amplitude jump relative to ambient
# ---------------------------------------------------------------------------
CHUNK = 512                # samples per buffer
RATE = 44100               # sample rate (WASAPI loopback is usually 48000,
#                           #  but we resample or let PyAudio match)
CHANNELS = 2               # stereo loopback
FORMAT = pyaudio.paInt16   # 16-bit PCM

# Signal processing
WINDOW_MS = 100            # RMS window in ms
COOLDOWN_MS = 1500         # minimum time between detections
THRESHOLD = 0.15           # RMS threshold (0.0-1.0 normalized)

# WoW splash frequency fingerprint (optional band-pass)
# Splash energy is concentrated in 500Hz-4000Hz. We apply a simple
# band-pass filter to reduce false positives from low hum / high hiss.
BANDPASS_LOW = 300         # Hz
BANDPASS_HIGH = 6000       # Hz


class RingBuffer:
    """Fixed-size ring buffer for storing audio samples."""
    def __init__(self, size):
        self._buf = collections.deque(maxlen=size)

    def extend(self, data):
        self._buf.extend(data)

    def snapshot(self, n):
        """Return last n samples as numpy array (padded with zeros if needed)."""
        if len(self._buf) < n:
            return np.zeros(n, dtype=np.float32)
        return np.array(list(self._buf)[-n:], dtype=np.float32)

    def clear(self):
        self._buf.clear()

    def __len__(self):
        return len(self._buf)


class BiteDetector:
    """Detects fishing bite splash in audio stream."""

    def __init__(self, threshold=THRESHOLD, window_ms=WINDOW_MS,
                 cooldown_ms=COOLDOWN_MS, rate=RATE):
        self.threshold = threshold
        self.window_samples = int(rate * window_ms / 1000)
        self.cooldown_samples = int(rate * cooldown_ms / 1000)
        self.rate = rate

        self._ring = RingBuffer(self.cooldown_samples + self.window_samples * 2)
        self._last_bite_sample = -self.cooldown_samples  # sample index
        self._sample_count = 0
        self._total_bites = 0
        self._last_bite_time = 0.0
        self._lock = threading.Lock()

        # Simple band-pass: moving-average difference approximates band-pass
        # We use a two-stage filter: low-pass + high-pass = band-pass
        self._lp_alpha = 0.15   # low-pass smoothing factor
        self._hp_alpha = 0.95   # high-pass smoothing factor
        self._lp_state = 0.0
        self._hp_state = 0.0

    def feed(self, chunk: bytes):
        """Process a chunk of raw PCM int16 stereo audio."""
        # Convert bytes -> float32 mono
        samples = np.frombuffer(chunk, dtype=np.int16).astype(np.float32) / 32768.0

        # Convert stereo -> mono by averaging channels
        if CHANNELS == 2:
            mono = (samples[0::2] + samples[1::2]) * 0.5
        else:
            mono = samples

        with self._lock:
            for s in mono:
                # Simple band-pass filter
                # Low-pass
                self._lp_state += self._lp_alpha * (s - self._lp_state)
                # High-pass (subtract low-pass from signal)
                hp = s - self._lp_state
                self._hp_state += self._hp_alpha * (hp - self._hp_state)
                filtered = self._hp_state

                self._ring.extend([filtered])
                self._sample_count += 1

                # Check cooldown
                if self._sample_count - self._last_bite_sample < self.cooldown_samples:
                    continue

                # Compute RMS over window
                window = self._ring.snapshot(self.window_samples)
                rms = math.sqrt(np.mean(np.square(window)))

                if rms > self.threshold:
                    self._last_bite_sample = self._sample_count
                    self._last_bite_time = time.time()
                    self._total_bites += 1

    @property
    def last_bite_time(self) -> float:
        with self._lock:
            return self._last_bite_time

    @property
    def total_bites(self) -> int:
        return self._total_bites


class BiteHTTPHandler(BaseHTTPRequestHandler):
    """HTTP handler for bite detection queries."""
    detector: BiteDetector = None
    start_time: float = 0.0

    def log_message(self, format, *args):
        """Suppress default HTTP logs."""
        pass

    def _json_response(self, data: dict, status=200):
        body = json.dumps(data).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", len(body))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path == "/bite":
            last_time = self.detector.last_bite_time
            # Bite is "active" if detected within last 2 seconds
            is_bite = (time.time() - last_time) < 2.0
            self._json_response({
                "bite": is_bite,
                "timestamp": last_time
            })

        elif self.path == "/health":
            self._json_response({
                "status": "ok",
                "device": "WASAPI loopback"
            })

        elif self.path == "/stats":
            self._json_response({
                "total_bites": self.detector.total_bites,
                "uptime_seconds": round(time.time() - self.start_time, 1)
            })

        elif self.path == "/reset":
            self.detector._last_bite_time = 0.0
            self.detector._last_bite_sample = -self.detector.cooldown_samples
            self._json_response({"reset": True})

        else:
            self._json_response({"error": "not found"}, 404)


def _test_device(p: pyaudio.PyAudio, device_index: int, channels: int, rate: int,
                 use_loopback: bool) -> bool:
    """Try to open a device briefly to check if it works. Returns True if OK."""
    try:
        kwargs = dict(
            format=FORMAT,
            channels=channels,
            rate=rate,
            input=True,
            input_device_index=device_index,
            frames_per_buffer=CHUNK,
        )
        if use_loopback:
            kwargs["as_loopback"] = True
        stream = p.open(**kwargs)
        stream.close()
        return True
    except Exception:
        return False


def find_loopback_device(p: pyaudio.PyAudio) -> tuple[int | None, bool, str]:
    """
    Find a working loopback / stereo mix device.
    Returns (device_index, is_loopback, description).

    Priority:
      1. WASAPI loopback (output device used as loopback input)
      2. WDM-KS stereo mix / wave mix
      3. MME/DirectSound stereo mix
      4. WASAPI output device (any — try loopback)
      5. Any input device with 2+ channels (microphone — last resort)
    
    Each candidate is tested by actually opening it briefly.
    """
    # Priority 1: WASAPI loopback – enumerate WASAPI host API output devices
    for api_idx in range(p.get_host_api_count()):
        api_info = p.get_host_api_info_by_index(api_idx)
        if "wasapi" not in api_info["name"].lower():
            continue
        for i in range(p.get_device_count()):
            info = p.get_device_info_by_index(i)
            if info["hostApi"] != api_idx:
                continue
            if info["maxInputChannels"] == 0 or info["maxOutputChannels"] == 0:
                continue  # need both directions for loopback
            name = info["name"].lower()
            # WASAPI loopback works on output devices; we capture what they play
            # Prefer devices with "speakers" or "output" in name
            if "input" in name or "microphone" in name or "микрофон" in name:
                continue
            ch = min(info["maxInputChannels"], 2)
            rate = int(info["defaultSampleRate"])
            if _test_device(p, i, ch, rate, use_loopback=True):
                return (i, True, info["name"])

    # Priority 2: WDM-KS stereo mix / wave mix
    for i in range(p.get_device_count()):
        info = p.get_device_info_by_index(i)
        name = info["name"].lower()
        host_api = p.get_host_api_info_by_index(info["hostApi"])
        host_name = host_api["name"].lower()
        if info["maxInputChannels"] < 2:
            continue
        if not ("stereo" in name or "mix" in name or "микшер" in name
                or "loopback" in name or "wave" in name):
            continue
        if "microphone" in name or "микрофон" in name:
            continue
        ch = min(info["maxInputChannels"], 2)
        rate = int(info["defaultSampleRate"])
        if _test_device(p, i, ch, rate, use_loopback=False):
            return (i, False, info["name"])

    # Priority 3: MME/DirectSound stereo mix
    for i in range(p.get_device_count()):
        info = p.get_device_info_by_index(i)
        name = info["name"].lower()
        if info["maxInputChannels"] < 2:
            continue
        if not ("stereo mix" in name or "стерео микшер" in name or "loopback" in name):
            continue
        ch = min(info["maxInputChannels"], 2)
        rate = int(info["defaultSampleRate"])
        if _test_device(p, i, ch, rate, use_loopback=False):
            return (i, False, info["name"])

    # Priority 4: Any WASAPI output device (try loopback)
    for api_idx in range(p.get_host_api_count()):
        api_info = p.get_host_api_info_by_index(api_idx)
        if "wasapi" not in api_info["name"].lower():
            continue
        for i in range(p.get_device_count()):
            info = p.get_device_info_by_index(i)
            if info["hostApi"] != api_idx:
                continue
            if info["maxInputChannels"] == 0 or info["maxOutputChannels"] == 0:
                continue
            ch = min(info["maxInputChannels"], 2)
            rate = int(info["defaultSampleRate"])
            if _test_device(p, i, ch, rate, use_loopback=True):
                return (i, True, info["name"])

    # Priority 5: fallback – first non-microphone input device with 2+ channels
    for i in range(p.get_device_count()):
        info = p.get_device_info_by_index(i)
        if info["maxInputChannels"] < 2:
            continue
        name = info["name"].lower()
        if "microphone" in name or "микрофон" in name:
            continue
        ch = min(info["maxInputChannels"], 2)
        rate = int(info["defaultSampleRate"])
        if _test_device(p, i, ch, rate, use_loopback=False):
            return (i, False, info["name"])

    # Priority 6: absolutely any input device with 1+ channel
    for i in range(p.get_device_count()):
        info = p.get_device_info_by_index(i)
        if info["maxInputChannels"] < 1:
            continue
        ch = min(info["maxInputChannels"], 2)
        rate = int(info["defaultSampleRate"])
        if _test_device(p, i, ch, rate, use_loopback=False):
            return (i, False, info["name"])

    return (None, False, "")


def list_audio_devices():
    """Debug helper: list all audio devices."""
    p = pyaudio.PyAudio()
    print("=" * 60)
    print("Available audio devices:")
    print("=" * 60)
    for i in range(p.get_device_count()):
        info = p.get_device_info_by_index(i)
        host_api = p.get_host_api_info_by_index(info["hostApi"])
        print(f"  [{i}] {info['name']}")
        print(f"      Host API: {host_api['name']}")
        print(f"      In: {info['maxInputChannels']}  Out: {info['maxOutputChannels']}")
        print(f"      Rate: {info['defaultSampleRate']}")
        print()
    p.terminate()


def main():
    parser = argparse.ArgumentParser(description="Sound bite detector for WoW fishing")
    parser.add_argument("--host", default="127.0.0.1", help="HTTP server host")
    parser.add_argument("--port", type=int, default=47777, help="HTTP server port")
    parser.add_argument("--threshold", type=float, default=THRESHOLD,
                        help=f"RMS threshold (0-1), default {THRESHOLD}")
    parser.add_argument("--window-ms", type=int, default=WINDOW_MS,
                        help=f"RMS window in ms, default {WINDOW_MS}")
    parser.add_argument("--cooldown-ms", type=int, default=COOLDOWN_MS,
                        help=f"Cooldown between detections in ms, default {COOLDOWN_MS}")
    parser.add_argument("--list-devices", action="store_true",
                        help="List audio devices and exit")
    parser.add_argument("--device", type=int, default=None,
                        help="Audio input device index")
    parser.add_argument("--rate", type=int, default=RATE,
                        help=f"Sample rate, default {RATE}")
    args = parser.parse_args()

    if args.list_devices:
        list_audio_devices()
        return

    # -- Setup PyAudio --------------------------------------------------
    p = pyaudio.PyAudio()

    # Find loopback device
    use_loopback = False
    if args.device is not None:
        device_index = args.device
        use_loopback = False
    else:
        device_index, use_loopback, desc = find_loopback_device(p)
        if device_index is None:
            print("[SOUND] ERROR: No working audio capture device found!")
            print("[SOUND] You need to enable 'Stereo Mix' in Windows Sound settings,")
            print("[SOUND] or install a virtual audio cable.")
            print("[SOUND]")
            print("[SOUND] Run with --list-devices to see available devices:")
            list_audio_devices()
            print("[SOUND]")
            print("[SOUND] Then try:")
            print("[SOUND]   python sound_detector.py --device <index>")
            sys.exit(1)

    device_info = p.get_device_info_by_index(device_index)
    device_channels = min(device_info["maxInputChannels"], 2)  # максимум стерео
    device_rate = int(device_info["defaultSampleRate"])

    print(f"[SOUND] Using device [{device_index}]: {device_info['name']}")
    print(f"[SOUND] Host API: {p.get_host_api_info_by_index(device_info['hostApi'])['name']}")
    print(f"[SOUND] Channels: {device_channels}, Sample rate: {device_rate} Hz")
    print(f"[SOUND] Loopback mode: {use_loopback}")

    # -- Setup detector -------------------------------------------------
    detector = BiteDetector(
        threshold=args.threshold,
        window_ms=args.window_ms,
        cooldown_ms=args.cooldown_ms,
        rate=args.rate,
    )

    # -- Audio capture thread -------------------------------------------
    audio_event = threading.Event()

    def audio_callback(in_data, frame_count, time_info, status):
        if in_data:
            detector.feed(in_data)
        return (None, pyaudio.paContinue)

    stream_kwargs = dict(
        format=FORMAT,
        channels=device_channels,
        rate=device_rate,
        input=True,
        input_device_index=device_index,
        frames_per_buffer=CHUNK,
        stream_callback=audio_callback,
    )
    if use_loopback:
        stream_kwargs["as_loopback"] = True
    stream = p.open(**stream_kwargs)
    stream.start_stream()
    print(f"[SOUND] Audio capture started (threshold={args.threshold}, "
          f"window={args.window_ms}ms, cooldown={args.cooldown_ms}ms)")

    # -- HTTP server -----------------------------------------------------
    BiteHTTPHandler.detector = detector
    BiteHTTPHandler.start_time = time.time()

    server = HTTPServer((args.host, args.port), BiteHTTPHandler)
    print(f"[SOUND] HTTP server on http://{args.host}:{args.port}")
    print(f"[SOUND] Endpoints: /bite  /health  /stats  /reset")
    print(f"[SOUND] Ready! Waiting for splash sounds...")

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n[SOUND] Shutting down...")
    finally:
        stream.stop_stream()
        stream.close()
        p.terminate()
        server.shutdown()
        print("[SOUND] Done.")


if __name__ == "__main__":
    main()