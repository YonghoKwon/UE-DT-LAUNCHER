@setlocal EnableExtensions EnableDelayedExpansion
@set "CMDCMDLINE="
@set "ERRORLEVEL="
@set "UEDT_PACK_INVOCATION=!CMDCMDLINE!"
@echo off
setlocal DisableDelayedExpansion
set "UEDT_PACK_ROOT=%~dp0"
set "UEDT_PACK_CMD=%~f0"
set "UEDT_PACK_SOURCE=%~1"
set "UEDT_PACK_EXTRA=%~2"
rem Capture the original line before expanding any batch arguments. Only a direct /c of this file owns its shell.
set "UEDT_PACK_STEP1=$ErrorActionPreference='Stop'; $root=$env:UEDT_PACK_ROOT; $source=$env:UEDT_PACK_SOURCE; $q=[char]34; $oneShot=$false; function Finish([int]$code) { if ($oneShot) { exit (40+$code) }; exit $code }; trap { Write-Host $_.Exception.Message; Finish 1 };"
set "UEDT_PACK_MODE=$match=[regex]::Match($env:UEDT_PACK_INVOCATION, '(?i)^\s*(?:\x22[^\x22]+\x22|\S+)(?:\s+/(?![ck](?:\s|$))[\w:]+)*\s+/c\s+(?<command>.+)$'); $command=$match.Groups['command'].Value.TrimEnd(); $wrapped=$command.StartsWith([string]$q+$q); $complete=!$wrapped -or $command.EndsWith([string]$q); if ($wrapped) { $command=$command.Substring(1); if ($complete) { $command=$command.Substring(0,$command.Length-1) } }; $invoked=[regex]::Match($command, '^(?:\x22(?<file>[^\x22]+)\x22|(?<file>[^\s\x22<>|]+))(?=\s|[<>]|$)'); if ($invoked.Success) { $oneShot=[IO.Path]::GetFullPath($invoked.Groups['file'].Value) -ieq $env:UEDT_PACK_CMD };"
set "UEDT_PACK_INPUT=if ($oneShot) { $argsText=$command.Substring($invoked.Length).TrimStart(); $argument=[regex]::Match($argsText,'^(?:\x22(?<file>[^\x22]+)\x22|(?<file>[^\s\x22<>|]+))(?<rest>.*)$'); $redirections='^(?:\s*[12]?>>?\s*(?:&[12]|\x22[^\x22]+\x22|[^\s\x22<>|&]+))*\s*$'; if (!$complete -or !$argument.Success -or $argument.Groups['rest'].Value -notmatch $redirections -or !(Test-Path -LiteralPath $argument.Groups['file'].Value)) { Write-Host 'Drop one existing ZIP or folder, or run pack from PowerShell.'; Finish 2 }; $source=$argument.Groups['file'].Value } elseif (!$source -or $env:UEDT_PACK_EXTRA) { Write-Host 'Drop one ZIP or folder onto this file.'; Finish 2 };"
set "UEDT_PACK_STEP2=$base=Join-Path $root 'UeDtLauncher.exe'; $profile='general'; if (!(Test-Path -LiteralPath $base -PathType Leaf)) { $base=Join-Path $root 'UeDtLauncher.Developer.exe'; $profile='developer' }; if (!(Test-Path -LiteralPath $base -PathType Leaf)) { Write-Host 'Launcher EXE is missing.'; Finish 2 };"
set "UEDT_PACK_STEP3=$config=Join-Path $root 'launcher.config.json'; if ($profile -eq 'general' -and !(Test-Path -LiteralPath $config)) { $scope=[IO.Path]::GetFullPath($root).TrimEnd([char]92).ToUpperInvariant(); if ($scope.EndsWith(':')) { $scope+=[char]92 }; $sha=[Security.Cryptography.SHA256]::Create(); try { $id=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($scope+[char]10+$profile))).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose() }; $candidate=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('UE-DT Launcher\profiles\'+$id+'\launcher.config.json'); if ((Test-Path -LiteralPath ($candidate+'.first-launch-complete.json')) -or (Test-Path -LiteralPath ($candidate+'.first-launch-pending.json'))) { $config=$candidate } };"
set "UEDT_PACK_STEP4=$query=New-Object Diagnostics.ProcessStartInfo($base,('--active-launcher-path --config '+$q+$config+$q)); $query.UseShellExecute=$false; $query.RedirectStandardOutput=$true; $query.RedirectStandardError=$true; $query.StandardOutputEncoding=[Text.Encoding]::UTF8; $query.StandardErrorEncoding=[Text.Encoding]::UTF8; $query.EnvironmentVariables['UE_DT_OUTPUT_ENCODING']='utf-8'; $process=[Diagnostics.Process]::Start($query); try { $errorTask=$process.StandardError.ReadToEndAsync(); $active=$process.StandardOutput.ReadToEnd().Trim(); $process.WaitForExit(); $status=$process.ExitCode; $detail=$errorTask.GetAwaiter().GetResult().Trim(); if ($status -eq 0 -and $active -and (Test-Path -LiteralPath $active -PathType Leaf)) { $base=$active } elseif (!($status -eq 8 -and $detail -eq 'launcher-slot-absent')) { $state=Join-Path $root ('launcher-update-state\'+$profile+'.json'); if ($status -ne 1 -or (Test-Path -LiteralPath $state) -or !$detail.Contains('--active-launcher-path [--config <')) { if ($detail) { Write-Host $detail }; Write-Host 'The active launcher could not be verified. Open the launcher to check the update status.'; Finish 1 } } } finally { $process.Dispose() };"
set "UEDT_PACK_STEP5=$quoted=$q+($source -replace '(\\+)$','$1$1')+$q; $packArgs='pack '+$quoted; if (Test-Path -LiteralPath $config -PathType Leaf) { $packArgs+=' --config '+$q+$config+$q }; $pack=Start-Process -FilePath $base -ArgumentList $packArgs -NoNewWindow -Wait -PassThru; Finish $pack.ExitCode"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "%UEDT_PACK_STEP1% %UEDT_PACK_MODE% %UEDT_PACK_INPUT% %UEDT_PACK_STEP2% %UEDT_PACK_STEP3% %UEDT_PACK_STEP4% %UEDT_PACK_STEP5%"
set "UEDT_PACK_RC=%ERRORLEVEL%"
if %UEDT_PACK_RC% GEQ 40 if %UEDT_PACK_RC% LEQ 42 goto one_shot
pause
exit /b %UEDT_PACK_RC%
:one_shot
rem A direct /c may have queued commands from an unquoted argument.
set /a UEDT_PACK_RC-=40 >nul
pause
exit %UEDT_PACK_RC%
