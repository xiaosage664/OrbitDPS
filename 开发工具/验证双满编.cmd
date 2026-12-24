@echo off
setlocal
set /p ORBIT_VERSION=<"%~dp0..\VERSION"
cd /d "%~dp0..\"
"out\v%ORBIT_VERSION%\Tools\Checks.exe" multi "out\v%ORBIT_VERSION%\Server\OrbitServer.exe" 120 "out\v%ORBIT_VERSION%\Client\Orbit.dll"
pause
