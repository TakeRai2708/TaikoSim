@echo off
chcp 65001 >nul
set TAKE_NO_OPEN=1
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Make-PhoneZip.ps1" -Pick fix
if errorlevel 1 goto end
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Send-Phone.ps1" -Pick fix
:end
pause
