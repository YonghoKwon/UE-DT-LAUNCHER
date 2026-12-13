@echo off
setlocal DisableDelayedExpansion
set "UEDT_DIR=%~dp0"
set "UEDT_WORK=%TEMP%"
if not defined UEDT_WORK set "UEDT_WORK=%SystemRoot%\Temp"
cd /d "%UEDT_WORK%" 2>nul
if exist "%UEDT_DIR%UeDtLauncher.exe" goto run_general
if exist "%UEDT_DIR%UeDtLauncher.Developer.exe" goto run_dev
echo [UE-DT Launcher] Launcher executable was not found in this folder:
echo   "%UEDT_DIR%"
echo Run uninstall-launcher.cmd from the launcher install folder, or open Settings - Uninstall in the launcher.
echo.
pause
exit /b 1
:run_general
start "" /D "%UEDT_WORK%" "%UEDT_DIR%UeDtLauncher.exe" --uninstall-ui
exit /b 0
:run_dev
start "" /D "%UEDT_WORK%" "%UEDT_DIR%UeDtLauncher.Developer.exe" --uninstall-ui
exit /b 0
