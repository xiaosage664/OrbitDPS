@echo off
setlocal
cd /d "%~dp0"
title Orbit - Local server
curl.exe --noproxy "*" -fsS --max-time 2 http://127.0.0.1:18769/healthz 2>nul | findstr /L /C:"1.0.0" /C:"0.9.7" >nul
if not errorlevel 1 (
 echo Orbit Server is already running.
 timeout /t 3 >nul
 exit /b 0
)
"Server\OrbitServer.exe" --admin-local
if errorlevel 1 pause
