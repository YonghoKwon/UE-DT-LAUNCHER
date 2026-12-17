@echo off
setlocal
if "%~1"=="" (
    "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-company-local.ps1" -Interactive
) else (
    "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-company-local.ps1" %*
)
set "build_result=%errorlevel%"
if "%~1"=="" pause >nul
exit /b %build_result%
