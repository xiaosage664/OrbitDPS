@echo off
cd /d "%~dp0"
"out\v0.9.4\Server\OrbitServer.exe" --open
if errorlevel 1 pause
