@echo off
chcp 65001 >nul
title WoW Fishing Sound Detector

cd /d "%~dp0Primer\Scripts\py"

echo ============================================
echo  WoW Fishing - Sound Bite Detector
echo ============================================
echo.
echo This window listens to your PC audio
echo and detects fishing splash sounds.
echo.
echo Keep this window OPEN while fishing!
echo.
echo Starting detector...
echo.

python sound_detector.py %*

if errorlevel 1 (
    echo.
    echo ============================================
    echo  ERROR: Python not found or detector failed!
    echo ============================================
    echo.
    echo Make sure Python is installed:
    echo   1. Open CMD as admin
    echo   2. Run: pip install pyaudio numpy
    echo.
    echo If detector says "No working device":
    echo   Run: python sound_detector.py --list-devices
    echo   Then: python sound_detector.py --device N
    echo   (replace N with device number from list)
    echo.
    pause
)