param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog)

$utf8 = [Text.UTF8Encoding]::new($false)
$word = '(?:"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^\s''"\\])+'
$option = '(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(' + $word + ')'
$fields = '[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호'
$field = '(?im)(?=\b(?:' + $fields + ')\b["'']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))'
$tokenParser = [regex]::new('\G' + $word)
$authorization = '(?im)\bauthorization\b["'']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)'
$pem = '(?is)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----.*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\z)'

function Normalize-UedtText([string]$Text) {
    $Text = $Text -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    [regex]::Replace($Text, '\\u00([2-7][a-fA-F0-9])', {
        param($escape)
        [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
    })
}

function Get-UedtSecretSpellings([string]$Text) {
    $Text = Normalize-UedtText $Text
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Text, $option)) { $tokens.Add($match.Groups[2].Value) }
    foreach ($match in [regex]::Matches($Text, $field)) {
        $tail = $match.Groups[1].Value.Trim()
        if ($tail) { $tail }
        $value = $tokenParser.Match($tail)
        if ($value.Success) { $tokens.Add($value.Value) }
    }
    foreach ($token in $tokens) {
        if ($token.StartsWith('"') -and $token.EndsWith('"')) { $token.Substring(1, $token.Length - 2) }
        if ($token -cmatch '^''(?:[^'']|'''')*''$') {
            $raw = $token.Substring(1, $token.Length - 2).Replace("''", "'")
        } else {
            $fragments = [regex]::Matches($token, '"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^''"\\]+')
            $raw = -join $(foreach ($fragment in $fragments) {
                $word = $fragment.Value
                if ($word.StartsWith("'") -or $word.StartsWith('"')) {
                    $word.Substring(1, $word.Length - 2)
                } elseif ($word.StartsWith('\')) {
                    $word.Substring(1)
                } else { $word }
            })
        }
        if ($raw) {
            $posixQuote = "'" + [char]34 + "'" + [char]34 + "'"
            $token
            $raw
            "'" + $raw.Replace("'", "''") + "'"
            "'" + $raw.Replace("'", $posixQuote) + "'"
        }
    }
    foreach ($match in [regex]::Matches($Text, $authorization)) {
        foreach ($entry in ($match.Groups[1].Value -split '\r?\n')) {
            $value = $entry.Trim()
            if (!$value) { continue }
            $value
            $value -replace '^(?:basic|bearer)\s+', ''
            if ($value -match '^("(?:\\.|[^"\\])*"|''[^'']*'')') { $Matches[1].Substring(1, $Matches[1].Length - 2) }
        }
    }
    foreach ($pattern in '(?i)\bbearer[ \t]+(\S+)', '(?i)(?:https?|wss?|ftp)://([^/@\s]+)@') {
        foreach ($match in [regex]::Matches($Text, $pattern)) { $match.Groups[1].Value }
    }
    foreach ($match in [regex]::Matches($Text, $pem)) { $match.Value }
}

function Protect-UedtText([string]$Text, [string]$SecretPattern) {
    $Text = Normalize-UedtText $Text
    if ($SecretPattern) { [regex]::Replace($Text, $SecretPattern, '<redacted>') } else { $Text }
}

function Read-UedtLog([string]$Path) {
    if (!$Path -or $Path -eq '-') { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (!$item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::ReadAllText($item.FullName, $utf8)
        }
    } catch {}
}

function Write-UedtPrivateLog([string]$Path, [string]$Text) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $acl = [Security.AccessControl.FileSecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
        $stream = [IO.FileStream]::new($Path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
        try {
            $bytes = $utf8.GetBytes($Text)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $identity.Dispose() }
}

function Limit-UedtLine([string]$Line) {
    $Line = ($Line -replace '\p{C}', ' ').Trim()
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

$original = Read-UedtLog $Log
$details = if ($DetailLog) { Read-UedtLog $DetailLog } else { $original }
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $exceptionText = '{0}: {1}' -f $exception.GetType().Name, $exception.Message
    if (!$Reason) { $Reason = $exceptionText }
    $details = $details + "`n" + $exceptionText
}
$seed = @($original, $details, $Reason) -join "`n"
$pattern = (Get-UedtSecretSpellings $seed | Where-Object { $_ } | Sort-Object Length -Descending |
    ForEach-Object { [regex]::Escape($_) }) -join '|'
$lines = @((Protect-UedtText $details $pattern) -split '\r?\n' | ForEach-Object { Limit-UedtLine $_ } |
    Where-Object { $_ -and $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
$cause = if ($Reason) { (Protect-UedtText $Reason $pattern) -split '\r?\n' | Select-Object -First 1 } else { $lines | Select-Object -Last 1 }
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause

$share = '전달용 로그를 기록할 수 없습니다.'
try {
    if ($null -eq $original) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $original = (@($cause) + $lines -join [Environment]::NewLine)
        Write-UedtPrivateLog $Log $original
    }
    $path = [IO.Path]::GetFullPath($Log) + '.share.log'
    Write-UedtPrivateLog $path (Protect-UedtText $original $pattern)
    $share = $path -replace '\p{C}', ' '
} catch {}

$block = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + @($lines | Where-Object { $_ -cne $cause }) +
    @("로그: $share", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine([Environment]::NewLine + ($block -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
