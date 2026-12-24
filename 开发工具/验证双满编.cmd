@echo off
cd /d "%~dp0..\"
"out\v0.9.7\Tools\Checks.exe" multi "out\v0.9.7\Server\OrbitServer.exe" 120 "out\v0.9.7\Client\Orbit.dll"
pause
