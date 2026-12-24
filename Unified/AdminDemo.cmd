@echo off
setlocal
cd /d "%~dp0"
title Orbit - Admin Demo v0.9.7
"Server\OrbitServer.exe" --admin-demo --port 0 --open
if errorlevel 1 pause
