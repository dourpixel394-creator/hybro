@echo off
setlocal EnableExtensions
title SpellFire: Nav + Primer
cd /d "%~dp0"

:: Корень репозитория = папка, где лежит этот .bat
set "REPO=%~dp0"
if "%REPO:~-1%"=="\" set "REPO=%REPO:~0,-1%"

:: Primer: только Release (папка Release_New2 снята)
set "RUN_DIR=%REPO%\SpellFire\Primer\bin\Release"
set "PRIMER_EXE=%RUN_DIR%\Primer.exe"
set "NAV_DIR=%REPO%\tools\AmeisenNavigation"
set "NAV_EXE=%NAV_DIR%\AmeisenNavigationServer.exe"

if not exist "%PRIMER_EXE%" (
    echo [ERROR] Primer.exe not found: %PRIMER_EXE%
    echo         Собери Primer: SpellFire\Primer\Primer.csproj, Configuration=Release
    pause
    exit /b 1
)

if exist "%REPO%\config.json" (
    copy /Y "%REPO%\config.json" "%RUN_DIR%\config.json" >nul
)

if not exist "%NAV_EXE%" (
    echo [WARN] AmeisenNavigationServer not found: %NAV_EXE%
    echo         Запускаю только Primer.
) else (
    echo Старт AmeisenNavigation, если ещё не запущен...
    powershell -NoProfile -Command "if (Get-Process -Name 'AmeisenNavigationServer' -ErrorAction SilentlyContinue) { exit 0 } else { exit 1 }"
    if errorlevel 1 (
        rem RunAmeisenNav.cmd: CD == папка с config.cfg/mmaps (не "\config.cfg" в корне диска)
        start "Ameisen Nav" /D "%NAV_DIR%" "%NAV_DIR%\RunAmeisenNav.cmd"
        timeout /t 2 /nobreak >nul
    ) else (
        echo AmeisenNavigationServer already running - opening info window.
        start "Ameisen Nav" cmd /k "echo Process already in memory. Close this window. & echo."
    )
)

echo Старт Primer...
start "Primer" /D "%RUN_DIR%" "%PRIMER_EXE%"
exit /b 0
