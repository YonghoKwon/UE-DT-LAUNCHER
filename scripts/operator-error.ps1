param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog, [object]$InputData)

$sensitive = '(?i)\b(?:[\w.-]*(?:password|passwd|passphrase|passcode|token|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호)\b["'']?[ \t]*[:=].*$'
$secretOption = '(?i)(?:--[\w-]*(?:password|passwd|passphrase|passcode|token|authorization|private-key|signing-key)\b|(?<!\S)-pass(?:in|out)\b).*$'
$privateJson = '(?i)["''](?:private[-_]?key(?:pem)?|signing[-_]?key)["'']\s*:'
$pemStart = '(?i)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----'
$pemEnd = '(?i)-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----'
$utf8 = [Text.UTF8Encoding]::new($false)

function Get-UedtRedacted {
    begin { $private = $false; $continuation = $false; $opaque = $false; $maskNext = $false }
    process {
        $line = [string]$_ -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
        $line = [regex]::Replace($line, '\\u00([2-7][a-fA-F0-9])', {
            param($escape)
            [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
        })
        if ($opaque) {
            # The rest of an incomplete structured private-key value is opaque.
        } elseif ($private) {
            if ($line -match $pemEnd) { $private = $false }
        } elseif ($line -match $pemStart) {
            '<redacted-private-key>'
            $private = $line -notmatch $pemEnd
        } elseif ($maskNext -or ($continuation -and $line -match '^\s')) {
            $maskNext = $false
            # A folded header can occupy more than one continuation line.
        } elseif ($line -match $privateJson) {
            '<redacted-private-key>'
            $opaque = $true
        } else {
            $continuation = $line -match $sensitive -or $line -match $secretOption
            $maskNext = $continuation -and ($line -match '[:=]\s*$' -or $line -match '(?i)-pass(?:in|out)\s*$')
            $line = $line -replace $sensitive, '<redacted>' -replace $secretOption, '<redacted>'
            $line = $line -replace '(?i)\bbearer[ \t]+\S+', 'Bearer <redacted>'
            $line = $line -replace '(?i)((?:https?|wss?|ftp)://)[^/@\s]+@', '$1<redacted>@'
            $line = ($line -replace '\p{C}', ' ').Trim()
            if ($line) { $line }
        }
    }
}

function Limit-UedtLine([string]$Line) {
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

if ($Stage -eq 'mask') {
    ([string]$InputData -split '\r?\n') | Get-UedtRedacted
    return
}
if ($Stage -eq 'capture') {
    $info = [Diagnostics.ProcessStartInfo]::new($InputData.Executable, $InputData.Arguments)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $utf8
    $info.StandardErrorEncoding = $utf8
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $stdoutText = $stdoutTask.GetAwaiter().GetResult()
        $stderrText = $stderrTask.GetAwaiter().GetResult()
        [IO.File]::WriteAllLines($InputData.Stdout, [string[]]@($stdoutText -split '\r?\n' | Get-UedtRedacted), $utf8)
        [IO.File]::WriteAllLines($InputData.Stderr, [string[]]@($stderrText -split '\r?\n' | Get-UedtRedacted), $utf8)
        [pscustomobject]@{ ExitCode = $process.ExitCode; Output = $stdoutText }
    } finally { $process.Dispose() }
    return
}

$source = if ($DetailLog) { $DetailLog } else { $Log }
$details = @()
$evidence = @()
if ($source -and $source -ne '-') {
    $details = @(Get-Content -LiteralPath $source -Encoding UTF8 -ErrorAction SilentlyContinue |
        Get-UedtRedacted | Where-Object { $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
}
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $evidence = @(('{0}: {1}' -f $exception.GetType().Name, $exception.Message) -split '\r?\n' | Get-UedtRedacted)
    if ($Failure.InvocationInfo.ScriptLineNumber -gt 0) {
        $scriptName = [IO.Path]::GetFileName($Failure.InvocationInfo.ScriptName)
        if (!$scriptName) { $scriptName = '붙여넣기 블록' }
        $details += '{0}:{1}' -f $scriptName, $Failure.InvocationInfo.ScriptLineNumber
    }
    $details += $evidence
}
if ($Reason) {
    $cause = $Reason -split '\r?\n' | Get-UedtRedacted | Select-Object -First 1
} elseif ($evidence) {
    $cause = $evidence[0]
} else {
    $cause = $details | Select-Object -Last 1
}
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause
$details = @($details | Where-Object { $_ -cne $cause } | Select-Object -Last 10 |
    ForEach-Object { Limit-UedtLine $_ })

if (!$Log -or $Log -eq '-' -or ![IO.File]::Exists($Log)) {
    $Log = $null
    try {
        $path = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            $acl = [Security.AccessControl.FileSecurity]::new()
            $acl.SetAccessRuleProtection($true, $false)
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
            $stream = [IO.FileStream]::new($path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
            try {
                $bytes = $utf8.GetBytes((@($Stage, $cause) + $details -join "`r`n") + "`r`n")
                $stream.Write($bytes, 0, $bytes.Length)
            } finally { $stream.Dispose() }
            $Log = $path
        } finally { $identity.Dispose() }
    } catch {
        # A failed diagnostic write must not replace the original exit code.
    }
}
if ($Log) { $Log = $Log -replace '\p{C}', ' ' } else { $Log = '기록할 수 없습니다.' }

$lines = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + $details + @("로그: $Log", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine(($lines -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
