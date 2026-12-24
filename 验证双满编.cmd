@echo off
cd /d "%~dp0"
"out\v0.9.5\Tools\Checks.exe" multi "out\v0.9.5\Server\OrbitServer.exe" 120 "out\v0.8.0\Member\OrbitMember.dll"
pause
