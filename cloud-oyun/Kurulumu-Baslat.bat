@echo off
setlocal
fltmc >nul 2>&1
if not "%errorlevel%"=="0" (
    powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Kur.ps1"
echo.
if errorlevel 1 (
    echo Kurulum tamamlanamadi. Yukaridaki hata mesajini kontrol et.
) else (
    echo Kurulum betigi tamamlandi.
)
pause
