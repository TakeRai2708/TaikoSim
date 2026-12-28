@echo off
chcp 65001 >nul
set TAKE_NO_OPEN=1
echo スキンの足りないファイルを調べています（1分くらい）
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Make-PhoneZip.ps1" -Pick fix
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Make-PhoneZip.ps1" -Light
if errorlevel 1 (pause & exit /b 1)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Send-Phone.ps1"
pause
