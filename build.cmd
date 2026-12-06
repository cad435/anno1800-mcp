@echo off
rem Double-click to build Anno 1800 MCP (app + optional proxy DLL). Output: out\
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
echo.
pause
