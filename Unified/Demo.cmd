@echo off
setlocal
cd /d "%~dp0"
if not exist "Server\OrbitServer.exe" goto missing
if not exist "Client\Orbit.exe" goto missing
curl.exe --noproxy "*" -fsS --max-time 2 http://127.0.0.1:18769/healthz 2>nul | findstr /L /C:"1.0.0" /C:"0.9.7" >nul
set "needsServer=%errorlevel%"
start "" "Client\Orbit.exe" --demo left
start "" "Client\Orbit.exe" --demo right
if "%needsServer%"=="0" exit /b 0
title Orbit - Local room server
"Server\OrbitServer.exe" --admin-local
if errorlevel 1 pause
exit /b
:missing
echo Please extract the complete Orbit package.
pause
exit /b 1
