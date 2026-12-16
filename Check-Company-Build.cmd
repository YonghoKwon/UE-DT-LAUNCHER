@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-company-local.ps1" -CheckOnly %*
set "build_result=%errorlevel%"
if "%~1"=="" pause >nul
exit /b %build_result%
