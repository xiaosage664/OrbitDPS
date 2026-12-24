@echo off
setlocal
set /p ORBIT_VERSION=<"%~dp0..\VERSION"
cd /d "%~dp0..\"
"out\v%ORBIT_VERSION%\Server\OrbitServer.exe" --admin-local --open
if errorlevel 1 pause
