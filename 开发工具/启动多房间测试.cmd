@echo off
cd /d "%~dp0..\"
"out\v0.9.6\Server\OrbitServer.exe" --open
if errorlevel 1 pause
