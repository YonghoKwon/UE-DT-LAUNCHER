@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-company-local.ps1" -CheckOnly %*
set "build_result=%errorlevel%"
if "%~1"=="" pause
exit /b %build_result%
