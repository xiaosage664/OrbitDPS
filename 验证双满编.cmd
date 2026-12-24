@echo off
cd /d "%~dp0"
"out\v0.9.4\Tools\Checks.exe" multi "out\v0.9.4\Server\OrbitServer.exe" 120 "out\v0.8.0\Member\OrbitMember.dll"
pause
