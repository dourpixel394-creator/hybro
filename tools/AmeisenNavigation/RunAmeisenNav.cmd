@echo off
:: Всегда стартуем из папки, где лежат config.cfg и mmaps (иначе Ameisen грузит "\config.cfg" с диска C:).
cd /d "%~dp0"
title Ameisen Nav 1.8.x
echo [RunAmeisenNav] CD=%CD%
if not exist "mmaps\" (
    echo [ERROR] Папка mmaps не найдена рядом с этим скриптом.
    pause
    exit /b 1
)
if not exist "config.cfg" (
    echo [ERROR] config.cfg not in this folder.
    pause
    exit /b 1
)
AmeisenNavigationServer.exe
echo.
echo Server process ended. Press a key to close...
pause >nul
