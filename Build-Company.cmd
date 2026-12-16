@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-company-local.ps1" %*
set "build_result=%errorlevel%"
if "%~1"=="" pause
exit /b %build_result%
