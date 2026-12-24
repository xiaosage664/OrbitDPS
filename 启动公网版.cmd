@echo off
setlocal
set /p ORBIT_VERSION=<"%~dp0VERSION"
call "%~dp0out\v%ORBIT_VERSION%\Public.cmd"
