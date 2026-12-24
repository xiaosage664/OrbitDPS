@echo off
setlocal
cd /d "%~dp0"
title Orbit - Admin Demo v1.0.0
"Server\OrbitServer.exe" --admin-demo --port 0 --open
if errorlevel 1 pause
