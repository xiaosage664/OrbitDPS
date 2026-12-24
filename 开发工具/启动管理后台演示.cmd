@echo off
setlocal
set /p ORBIT_VERSION=<"%~dp0..\VERSION"
call "%~dp0..\out\v%ORBIT_VERSION%\AdminDemo.cmd"
