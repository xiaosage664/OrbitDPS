@echo off
cd /d "%~dp0..\"
"out\v1.0.0\Tools\Checks.exe" multi "out\v1.0.0\Server\OrbitServer.exe" 120 "out\v1.0.0\Client\Orbit.dll"
pause
