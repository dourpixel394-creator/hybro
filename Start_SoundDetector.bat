@echo off
cd /d "%~dp0SpellFire\Primer\Scripts\py"

echo ============================================
echo   Sound Bite Detector for WoW 3.3.5a
echo ============================================
echo.
echo Make sure Python and dependencies are installed:
echo   pip install -r requirements_sound.txt
echo.
echo To list available audio devices:
echo   python sound_detector.py --list-devices
echo.

REM Run with default settings (localhost:47777, threshold=0.15)
python sound_detector.py %*

pause