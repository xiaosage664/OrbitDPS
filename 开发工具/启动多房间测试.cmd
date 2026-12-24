@echo off
cd /d "%~dp0..\"
"out\v0.9.8\Server\OrbitServer.exe" --admin-local --open
if errorlevel 1 pause
