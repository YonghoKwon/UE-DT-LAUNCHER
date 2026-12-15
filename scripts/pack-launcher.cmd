@echo off
setlocal DisableDelayedExpansion
if "%~1"=="" goto usage
if not "%~2"=="" goto usage
set "UEDT_PACK_ROOT=%~dp0"
set "UEDT_PACK_SOURCE=%~1"
set "UEDT_PACK_STEP1=$ErrorActionPreference='Stop'; $root=$env:UEDT_PACK_ROOT; $source=$env:UEDT_PACK_SOURCE; $q=[char]34;"
set "UEDT_PACK_STEP2=$base=Join-Path $root 'UeDtLauncher.exe'; $profile='general'; if (!(Test-Path -LiteralPath $base -PathType Leaf)) { $base=Join-Path $root 'UeDtLauncher.Developer.exe'; $profile='developer' }; if (!(Test-Path -LiteralPath $base -PathType Leaf)) { Write-Host 'Launcher EXE is missing.'; exit 2 };"
set "UEDT_PACK_STEP3=$config=Join-Path $root 'launcher.config.json'; if ($profile -eq 'general' -and !(Test-Path -LiteralPath $config)) { $scope=[IO.Path]::GetFullPath($root).TrimEnd([char]92).ToUpperInvariant(); if ($scope.EndsWith(':')) { $scope+=[char]92 }; $sha=[Security.Cryptography.SHA256]::Create(); try { $id=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($scope+[char]10+$profile))).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose() }; $candidate=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('UE-DT Launcher\profiles\'+$id+'\launcher.config.json'); if ((Test-Path -LiteralPath ($candidate+'.first-launch-complete.json')) -or (Test-Path -LiteralPath ($candidate+'.first-launch-pending.json'))) { $config=$candidate } };"
set "UEDT_PACK_STEP4=$query=New-Object Diagnostics.ProcessStartInfo($base,('--active-launcher-path --config '+$q+$config+$q)); $query.UseShellExecute=$false; $query.RedirectStandardOutput=$true; $query.RedirectStandardError=$true; $query.StandardOutputEncoding=[Text.Encoding]::UTF8; $process=[Diagnostics.Process]::Start($query); try { $ignored=$process.StandardError.ReadToEndAsync(); $active=$process.StandardOutput.ReadToEnd().Trim(); $process.WaitForExit(); if ($process.ExitCode -eq 0 -and (Test-Path -LiteralPath $active -PathType Leaf)) { $base=$active } } finally { $process.Dispose() };"
set "UEDT_PACK_STEP5=$quoted=$q+($source -replace '(\\+)$','$1$1')+$q; $packArgs='pack '+$quoted; if (Test-Path -LiteralPath $config -PathType Leaf) { $packArgs+=' --config '+$q+$config+$q }; $pack=Start-Process -FilePath $base -ArgumentList $packArgs -NoNewWindow -Wait -PassThru; exit $pack.ExitCode"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "%UEDT_PACK_STEP1% %UEDT_PACK_STEP2% %UEDT_PACK_STEP3% %UEDT_PACK_STEP4% %UEDT_PACK_STEP5%"
set "UEDT_PACK_RC=%ERRORLEVEL%"
goto finish
:usage
echo Drop one ZIP or folder onto this file.
set "UEDT_PACK_RC=2"
:finish
pause
exit /b %UEDT_PACK_RC%
