@echo off
cd /d "%~dp0..\"
"out\v1.0.0\Server\OrbitServer.exe" --admin-local --open
if errorlevel 1 pause
