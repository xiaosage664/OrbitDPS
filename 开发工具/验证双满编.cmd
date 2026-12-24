@echo off
cd /d "%~dp0..\"
"out\v0.9.6\Tools\Checks.exe" multi "out\v0.9.6\Server\OrbitServer.exe" 120 "out\v0.9.6\Client\Orbit.dll"
pause
