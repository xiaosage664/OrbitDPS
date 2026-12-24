@echo off
chcp 65001 >nul
"%~dp0out\v0.8.0\Tools\Checks.exe" tunnel-check dps.example.com
pause
