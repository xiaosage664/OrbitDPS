@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tunnel.ps1" -Action Forget
pause
