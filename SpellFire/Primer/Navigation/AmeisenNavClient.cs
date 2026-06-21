using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Navigation
{
	/// <summary>
	/// Lightweight client for AmeisenNavigation TCP server.
	/// Protocol based on AnTCP: [int32 payloadSize][byte msgType][payload].
	/// </summary>
	internal sealed class AmeisenNavClient : IDisposable
	{
		private const byte MessageTypePath = 0;
		private readonly string host;
		private readonly int port;
		private readonly string serverExePath;
		private readonly bool autoStartServer;
		private readonly Action<string> log;
		private readonly object sync = new object();

		private TcpClient tcpClient;
		private NetworkStream stream;

		public AmeisenNavClient(string host, int port, string serverExePath, bool autoStartServer, Action<string> log)
		{
			this.host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
			this.port = port <= 0 ? 47110 : port;
			this.serverExePath = serverExePath ?? string.Empty;
			this.autoStartServer = autoStartServer;
			this.log = log ?? (_ => { });
		}

		public bool EnsureConnected()
		{
			lock (sync)
			{
				if (tcpClient != null && tcpClient.Connected && stream != null)
				{
					return true;
				}

				DisconnectUnsafe();
				if (autoStartServer)
				{
					TryStartServerProcess();
				}

				try
				{
					tcpClient = new TcpClient();
					tcpClient.NoDelay = true;
					tcpClient.ReceiveTimeout = 2000;
					tcpClient.SendTimeout = 2000;
					tcpClient.Connect(host, port);
					stream = tcpClient.GetStream();
					log($"nav: connected {host}:{port}");
					return true;
				}
				catch (Exception ex)
				{
					log($"nav: connect failed {host}:{port}, {ex.Message}");
					DisconnectUnsafe();
					return false;
				}
			}
		}

		public List<Vector3> GetPath(int mapId, Vector3 start, Vector3 end)
		{
			lock (sync)
			{
				if (!EnsureConnected())
				{
					return null;
				}

				try
				{
					byte[] payload = BuildPathRequestPayload(mapId, start, end);
					byte[] response = SendAndReadResponse(MessageTypePath, payload);
					if (response == null || response.Length < 1)
					{
						return null;
					}

					// Response: [msgType][Vector3 ...]
					int dataOffset = 1;
					int dataLen = response.Length - dataOffset;
					if (dataLen <= 0 || dataLen % (sizeof(float) * 3) != 0)
					{
						return null;
					}

					var points = new List<Vector3>();
					for (int i = dataOffset; i < response.Length; i += 12)
					{
						float x = BitConverter.ToSingle(response, i);
						float y = BitConverter.ToSingle(response, i + 4);
						float z = BitConverter.ToSingle(response, i + 8);
						points.Add(new Vector3(x, y, z));
					}

					// Server returns single zero vector on failure.
					if (points.Count == 1 && points[0].Distance(Vector3.Zero) < 0.001f)
					{
						return null;
					}

					return points;
				}
				catch (Exception ex)
				{
					log($"nav: get path failed, {ex.Message}");
					DisconnectUnsafe();
					return null;
				}
			}
		}

		private byte[] BuildPathRequestPayload(int mapId, Vector3 start, Vector3 end)
		{
			// PathRequestData: int mapId, int flags, Vector3 start, Vector3 end
			// Use no smoothing/flags by default (flags = 0).
			byte[] payload = new byte[32];
			Buffer.BlockCopy(BitConverter.GetBytes(mapId), 0, payload, 0, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(0), 0, payload, 4, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(start.x), 0, payload, 8, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(start.y), 0, payload, 12, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(start.z), 0, payload, 16, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(end.x), 0, payload, 20, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(end.y), 0, payload, 24, 4);
			Buffer.BlockCopy(BitConverter.GetBytes(end.z), 0, payload, 28, 4);
			return payload;
		}

		private byte[] SendAndReadResponse(byte messageType, byte[] payload)
		{
			int payloadSize = 1 + payload.Length;
			byte[] header = BitConverter.GetBytes(payloadSize);
			stream.Write(header, 0, 4);
			stream.WriteByte(messageType);
			stream.Write(payload, 0, payload.Length);
			stream.Flush();

			byte[] responseHeader = ReadExact(4);
			if (responseHeader == null)
			{
				return null;
			}

			int responseSize = BitConverter.ToInt32(responseHeader, 0);
			if (responseSize <= 0 || responseSize > 1024 * 1024)
			{
				throw new IOException($"Invalid nav response size: {responseSize}");
			}

			return ReadExact(responseSize);
		}

		private byte[] ReadExact(int count)
		{
			byte[] buffer = new byte[count];
			int read = 0;
			while (read < count)
			{
				int part = stream.Read(buffer, read, count - read);
				if (part <= 0)
				{
					return null;
				}
				read += part;
			}
			return buffer;
		}

		private void TryStartServerProcess()
		{
			try
			{
				if (string.IsNullOrWhiteSpace(serverExePath) || !File.Exists(serverExePath))
				{
					if (autoStartServer)
					{
						log(string.IsNullOrWhiteSpace(serverExePath)
							? "nav: auto-start: navServerExePath пуст в config (global.navServerExePath)"
							: $"nav: auto-start: файл не найден: {serverExePath}");
					}
					return;
				}

				string processName = Path.GetFileNameWithoutExtension(serverExePath);
				if (Process.GetProcessesByName(processName).Any())
				{
					return;
				}

				var psi = new ProcessStartInfo
				{
					FileName = serverExePath,
					WorkingDirectory = Path.GetDirectoryName(serverExePath),
					// Видимое окно/консоль — иначе сервер «есть в Task Manager», но пользователь «не видит нав».
					UseShellExecute = true,
					CreateNoWindow = false,
				};
				Process.Start(psi);
				log($"nav: started server process {serverExePath}");
				// Даём слушателю TCP подняться до первого Connect из EnsureConnected.
				Thread.Sleep(1200);
			}
			catch (Exception ex)
			{
				log($"nav: failed to start server process, {ex.Message}");
			}
		}

		private void DisconnectUnsafe()
		{
			try { stream?.Dispose(); } catch { }
			try { tcpClient?.Close(); } catch { }
			stream = null;
			tcpClient = null;
		}

		public void Dispose()
		{
			lock (sync)
			{
				DisconnectUnsafe();
			}
		}
	}
}
