@echo off
cd /d "%~dp0..\"
"out\v0.9.8\Tools\Checks.exe" multi "out\v0.9.8\Server\OrbitServer.exe" 120 "out\v0.9.8\Client\Orbit.dll"
pause
