@echo off
setlocal enabledelayedexpansion
set "HERE=%~dp0"
set "LOG=%HERE%TelefonLab-OS-Test.log"
set "SHOT=%HERE%TelefonLab-OS-Ekran.png"

echo TelefonLab OS testi > "%LOG%"
echo Tarih: %DATE% %TIME%>>"%LOG%"

set "ADB="
if exist "%LOCALAPPDATA%\TelefonLab\android-sdk\platform-tools\adb.exe" set "ADB=%LOCALAPPDATA%\TelefonLab\android-sdk\platform-tools\adb.exe"
if not defined ADB if exist "%USERPROFILE%\AppData\Local\TelefonLab\android-sdk\platform-tools\adb.exe" set "ADB=%USERPROFILE%\AppData\Local\TelefonLab\android-sdk\platform-tools\adb.exe"
if not defined ADB for %%I in (adb.exe) do if exist "%%~$PATH:I" set "ADB=%%~$PATH:I"
if not defined ADB (
  echo HATA: adb.exe bulunamadi. TelefonLab.exe'yi acip "Telefonu Kur" dedikten sonra bu dosyayi tekrar calistir.>>"%LOG%"
  goto :end
)
echo ADB: %ADB%>>"%LOG%"

set "APK=%HERE%TelefonLabOS.apk"
if not exist "%APK%" (
  echo HATA: TelefonLabOS.apk bulunamadi. Bu dosyayi BAT ile ayni klasore koy.>>"%LOG%"
  goto :end
)

set "SERIAL="
for /f "skip=1 tokens=1,2" %%A in ('"%ADB%" devices') do (
  if "%%B"=="device" if not defined SERIAL set "SERIAL=%%A"
)
if not defined SERIAL (
  echo HATA: Calisan emulator/cihaz yok. Once TelefonLab'da "Telefonu Baslat" de, acilisi bekle.>>"%LOG%"
  "%ADB%" devices>>"%LOG%" 2>&1
  goto :end
)
echo Cihaz: %SERIAL%>>"%LOG%"

echo.>>"%LOG%"
echo ===== SURUM =====>>"%LOG%"
"%ADB%" -s %SERIAL% shell getprop ro.build.version.release >>"%LOG%" 2>&1
"%ADB%" -s %SERIAL% shell getprop ro.build.version.sdk >>"%LOG%" 2>&1

echo.>>"%LOG%"
echo ===== ESKI PAKET =====>>"%LOG%"
"%ADB%" -s %SERIAL% shell dumpsys package com.telefonlab.os >>"%LOG%" 2>&1
"%ADB%" -s %SERIAL% uninstall com.telefonlab.os >>"%LOG%" 2>&1

echo.>>"%LOG%"
echo ===== KURULUM =====>>"%LOG%"
"%ADB%" -s %SERIAL% install -r "%APK%" >>"%LOG%" 2>&1

echo.>>"%LOG%"
echo ===== ANA EKRAN ATAMASI =====>>"%LOG%"
"%ADB%" -s %SERIAL% shell cmd role add-role-holder --user 0 android.app.role.HOME com.telefonlab.os >>"%LOG%" 2>&1
"%ADB%" -s %SERIAL% shell cmd package set-home-activity com.telefonlab.os/.MainActivity >>"%LOG%" 2>&1
"%ADB%" -s %SERIAL% shell cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.HOME >>"%LOG%" 2>&1

echo.>>"%LOG%"
echo ===== BASLATMA =====>>"%LOG%"
"%ADB%" -s %SERIAL% logcat -c >>"%LOG%" 2>&1
"%ADB%" -s %SERIAL% shell am start -W -n com.telefonlab.os/.MainActivity >>"%LOG%" 2>&1
timeout /t 6 >nul

echo.>>"%LOG%"
echo ===== CALISIYOR MU =====>>"%LOG%"
"%ADB%" -s %SERIAL% shell pidof com.telefonlab.os >>"%LOG%" 2>&1
"%ADB%" -s %SERIAL% shell dumpsys activity activities | findstr /i "ResumedActivity telef" >>"%LOG%" 2>&1

echo.>>"%LOG%"
echo ===== CRASH KAYDI =====>>"%LOG%"
"%ADB%" -s %SERIAL% shell logcat -d -b crash -t 400 >>"%LOG%" 2>&1

echo.>>"%LOG%"
echo ===== UYGULAMA LOGU =====>>"%LOG%"
"%ADB%" -s %SERIAL% shell logcat -d -t 400 TelefonLabOS:V AndroidRuntime:E *:S >>"%LOG%" 2>&1

"%ADB%" -s %SERIAL% exec-out screencap -p > "%SHOT%" 2>nul

echo.>>"%LOG%"
echo ===== BITTI =====>>"%LOG%"
echo.
echo Test bitti.
echo   Gunluk : %LOG%
echo   Ekran : %SHOT%
echo Bu iki dosyayi sohbete yukle; hatayi buradan okuyup duzeltebilirim.

:end
echo.
pause
