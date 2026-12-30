@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Make-LiteSkin.ps1" -From T-Style -To T-StyleLite
pause
