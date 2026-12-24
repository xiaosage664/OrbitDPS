@echo off
cd /d "%~dp0"
"out\v0.9.5\Server\OrbitServer.exe" --open
if errorlevel 1 pause
