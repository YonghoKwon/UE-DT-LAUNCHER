[CmdletBinding()]
param([Parameter(Mandatory)][string]$Guide)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$entry = Get-Item -LiteralPath $Guide
if ($entry -isnot [IO.FileInfo] -or $entry.Length -gt 1048576 -or
    $entry.Name -cnotmatch '\AUPDATE-GUIDE-(?<v>\d+\.\d+\.\d+)\.md\z') {
    throw '공개 UPDATE-GUIDE 파일을 지정하세요.'
}
$version = $Matches.v
$doc = [IO.File]::ReadAllText($entry.FullName, $utf8).Replace("`r`n", "`n")
$heading = [regex]::Match($doc, '\A# DT 런처 (\d+\.\d+\.\d+) 반영 가이드\n')
if (!$heading.Success -or $heading.Groups[1].Value -cne $version) {
    throw '가이드 제목의 버전과 파일 이름의 버전이 다릅니다.'
}
$block = [regex]::Match($doc, '(?s)<!-- company-values:begin -->\n(.*?)\n<!-- company-values:end -->')
if (!$block.Success -or $doc -notmatch '(?m)^# DT 런처' -or $doc.Contains('**회사 내부용, 외부에 올리지 마세요**')) {
    throw '회사 값 표가 있는 원본 공개 가이드를 지정하세요.'
}

$store = Join-Path ([Environment]::GetEnvironmentVariable('LOCALAPPDATA')) 'UE-DT-Launcher\CompanyRollout'
$savedPath = Join-Path $store 'site-values.json'
$result = Join-Path $store "COMPANY-UPDATE-$version.md"
$saved = @{}
if (Test-Path -LiteralPath $savedPath) {
    $savedItem = Get-Item -LiteralPath $savedPath
    if ($savedItem -isnot [IO.FileInfo] -or $savedItem.Length -gt 65536 -or
        ($savedItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw '저장된 회사 값 파일을 확인하세요.'
    }
    $data = [IO.File]::ReadAllText($savedPath, $utf8) | ConvertFrom-Json
    foreach ($property in $data.PSObject.Properties) { $saved[$property.Name] = $property.Value }
}

$segment = '[A-Za-z0-9가-힣_().-]+(?: [A-Za-z0-9가-힣_().-]+)*'
$hostLabel = '[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?'
$rules = [ordered]@{
    '서버 계정' = '[a-z_][a-z0-9_.-]{0,63}'
    'Linux 계정' = '[a-z_][a-z0-9_.-]{0,63}'
    'Linux 런처 폴더' = "(?:/$segment)+"
    'Linux 설정 파일' = "(?:/$segment)+\.json"
    'Linux 새 PC 이름' = '[A-Za-z0-9][A-Za-z0-9_.-]{0,59}'
    '서버 주소' = "$hostLabel(?:\.$hostLabel)*"
    '서버 포트' = '80'
    '서명 키 이름' = '[A-Za-z0-9][A-Za-z0-9_.-]{0,63}'
    '공용 PC 계정' = "$segment\\$segment"
    '공용 PC 폴더' = "[A-Za-z]:\\$segment(?:\\$segment)*"
}
$sharedOnly = $block.Groups[1].Value.Split("`n").Count -eq 6
if ($sharedOnly) {
    foreach ($name in @('Linux 계정', 'Linux 런처 폴더', 'Linux 설정 파일', 'Linux 새 PC 이름',
                        '공용 PC 계정', '공용 PC 폴더')) { $rules.Remove($name) }
}
$newLinux = !$sharedOnly -and $doc.Contains('rollout-linux-install.py --new')
if ($newLinux) {
    $rules.Add('Linux 새 PC 계정', $rules['Linux 계정'])
    $rules.Add('Linux 새 설치 상위 폴더', $rules['Linux 런처 폴더'])
}
$values = [ordered]@{}
$reused = @()
$replacements = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$lines = $block.Groups[1].Value.Split("`n")
$blankLines = [string[]]$lines.Clone()
$header = '| 이름 | 설명 | 기본값 또는 예시 | 회사 값 |'
if ($lines.Count -ne 2 + $rules.Count -or $lines[0] -cne $header -or $lines[1] -cne '|---|---|---|---|') {
    throw '회사 값 표의 행과 열을 확인하세요.'
}
for ($index = 2; $index -lt $lines.Count; $index++) {
    $row = [regex]::Match($lines[$index], '^\| ([^|]+) \| ([^|]+) \| ([^|]+) \| (.*?) ?\|$')
    if (!$row.Success) {
        $label = $lines[$index].Split('|')[1]
        throw "회사 값 표의 칸을 확인하세요 · $label"
    }
    $name = $row.Groups[1].Value
    $description = $row.Groups[2].Value
    $example = $row.Groups[3].Value
    if ($name -cne @($rules.Keys)[$index - 2]) { throw "회사 값 표의 이름을 확인하세요 · $name" }
    $value = $row.Groups[4].Value.Trim()
    if (!$value -and $saved[$name]) {
        $value = $saved[$name]
        $reused += $name
    }
    $optional = $name -in 'Linux 새 PC 계정', 'Linux 새 설치 상위 폴더'
    if (!$value -and $optional) { $value = '' }
    if ((!$optional -or $value) -and ($value -isnot [string] -or $value.Length -gt 253 -or $value -cnotmatch "\A(?:$($rules[$name]))\z")) {
        throw "회사 값 칸을 확인하세요 · $name"
    }
    if ($name -ceq 'Linux 새 PC 이름' -and ($value.EndsWith('.') -or $value -in @(
        'demo-linux-pc', 'example-linux-pc', 'your-linux-pc', 'your-pc-name', 'pc-name'))) {
        throw "회사 값 칸을 확인하세요 · $name"
    }
    if ($name -ceq '서버 주소' -and $value -match '^[0-9.]+$') {
        $octets = @($value.Split('.'))
        if ($octets.Count -ne 4 -or @($octets | Where-Object {
            $_ -notmatch '\A(?:0|[1-9][0-9]{0,2})\z' -or [int]$_ -gt 255
        }).Count) { throw "회사 값 칸을 확인하세요 · $name" }
    }
    $parts = @($value -split '[/\\]')
    if ($name -in 'Linux 런처 폴더', 'Linux 설정 파일', '공용 PC 폴더', '공용 PC 계정', 'Linux 새 설치 상위 폴더') {
        if ($parts -contains '.' -or $parts -contains '..') { throw "회사 값 칸을 확인하세요 · $name" }
    }
    if ($name -ceq '공용 PC 폴더' -and @($parts | Select-Object -Skip 1 | Where-Object {
        $_.EndsWith('.') -or $_ -match '\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?\z'
    }).Count) { throw "회사 값 칸을 확인하세요 · $name" }
    $values[$name] = $value
    if (!$optional -and $name -cnotin '서버 주소', '서버 포트') { $replacements.Add($example, $value) }
    $lines[$index] = "| $name | $description | $example | $value |"
    $blankLines[$index] = "| $name | $description | $example |  |"
}
$replacements.Add('http://updates.example.test:80', ('http://{0}:{1}' -f $values['서버 주소'], $values['서버 포트']))
$parts = @($doc.Substring(0, $block.Index), $doc.Substring($block.Index + $block.Length))
$fingerprint = [regex]::Match($parts[1], '(?m)^<!-- public-guide-sha256: ([0-9a-f]{64}) -->\n?\z')
if (!$fingerprint.Success) { throw '공개 가이드의 원본 확인 줄이 없습니다.' }
$original = $parts[0] + "<!-- company-values:begin -->`n" + ($blankLines -join "`n") +
    "`n<!-- company-values:end -->" + $parts[1].Substring(0, $fingerprint.Index)
$sha256 = [Security.Cryptography.SHA256]::Create()
try {
    $actual = [BitConverter]::ToString($sha256.ComputeHash($utf8.GetBytes($original))).Replace('-', '').ToLowerInvariant()
} finally { $sha256.Dispose() }
if ($actual -cne $fingerprint.Groups[1].Value) {
    throw '회사 값 칸 이외의 가이드 내용이 달라졌습니다. 승인된 원본에서 다시 시작하세요.'
}
if ($newLinux) {
    $launcher = $values['Linux 런처 폴더']
    $parentEnd = $launcher.LastIndexOf('/')
    $root = $values['Linux 새 설치 상위 폴더']
    if (!$root) { $root = if ($parentEnd -eq 0) { $launcher } else { $launcher.Substring(0, $parentEnd) } }
    $account = if ($values['Linux 새 PC 계정']) { $values['Linux 새 PC 계정'] } else { $values['Linux 계정'] }
    $replacements.Add('demo-new-linux-user', $account)
    $replacements.Add('~/uedt-launchers', $root)
    $replacements.Add('~demo-new-linux-user/uedt-launchers', "'$root'")
    $replacements.Add('"$HOME/uedt-launchers"', "'$root'")
}
$pattern = ($replacements.Keys | Sort-Object Length -Descending | ForEach-Object { [regex]::Escape($_) }) -join '|'
$before = [regex]::Replace($parts[0], $pattern, { param($match) $replacements[$match.Value] })
$after = [regex]::Replace($parts[1], $pattern, { param($match) $replacements[$match.Value] })
$firstBreak = $before.IndexOf("`n")
$before = $before.Substring(0, $firstBreak) + "`n`n> **회사 내부용, 외부에 올리지 마세요**`n" +
    $before.Substring($firstBreak + 1).TrimStart("`n")
$resultBody = $before + "<!-- company-values:begin -->`n" + ($lines -join "`n") + "`n<!-- company-values:end -->" + $after
$hashes = @([regex]::Matches($doc, '(?m)^\| [A-Za-z0-9._-]+ \| [1-9][0-9]* \| ([a-f0-9]{64}) \|$') |
    ForEach-Object { $_.Groups[1].Value })
if (!$hashes.Count) { throw '공개 가이드의 자산 표를 확인하세요.' }
foreach ($code in [regex]::Matches($resultBody, '(?ms)^ {0,3}\x60{3}(?:bash|powershell)\n(.*?)^ {0,3}\x60{3}$')) {
    foreach ($line in $code.Groups[1].Value.TrimEnd("`n").Split("`n")) {
        if ($line.Length -gt 100 -and !@($hashes | Where-Object { $line.Contains($_) }).Count) {
            $fields = @($values.Keys | Where-Object { $values[$_] -and $line.Contains($values[$_]) })
            if ($newLinux -and $line.StartsWith('r=') -and $line -ceq "r='$root'") {
                $fields += if ($values['Linux 새 설치 상위 폴더']) { 'Linux 새 설치 상위 폴더' } else { 'Linux 런처 폴더' }
            }
            $fields = ($fields | Select-Object -Unique) -join ', '
            throw "명령이 100자를 넘습니다. 아래 회사 값 칸의 경로 또는 이름을 확인하세요 · $fields"
        }
    }
}

$hasMixedValues = $reused.Count -gt 0 -and @($values.Keys | Where-Object { $values[$_] -and $_ -notin $reused }).Count -gt 0
if ($hasMixedValues) {
    Write-Host '직접 넣은 회사 값과 다시 쓸 값을 확인하세요.'
    foreach ($name in $values.Keys) {
        $source = if ($name -in $reused) { '저장값 재사용' } elseif ($values[$name]) { '새 입력' } else { '기본값 적용' }
        Write-Host ("{0} ({1}) · {2}" -f $name, $source, $values[$name])
    }
}
if ((Test-Path -LiteralPath $result) -or $hasMixedValues) {
    if ((Read-Host '표시된 값으로 회사용 가이드를 저장하려면 y를 입력하세요') -cne 'y') {
        Write-Host '취소했습니다.'
        return
    }
}
[void][IO.Directory]::CreateDirectory($store)
function Save-CompanyFile([string]$Destination, [string]$Content) {
    $temp = Join-Path $store ('.' + [guid]::NewGuid().ToString('N') + '.tmp')
    $backup = "$temp.previous"
    try {
        [IO.File]::WriteAllText($temp, $Content, $utf8)
        if ([IO.File]::Exists($Destination)) {
            $existing = Get-Item -LiteralPath $Destination
            if ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '링크 위치에 저장할 수 없습니다.' }
            [IO.File]::Replace($temp, $Destination, $backup)
        } else {
            [IO.File]::Move($temp, $Destination)
        }
    } finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
        if ([IO.File]::Exists($backup)) { [IO.File]::Delete($backup) }
    }
}
Save-CompanyFile $result $resultBody
foreach ($name in $values.Keys) { $saved[$name] = $values[$name] }
Save-CompanyFile $savedPath (($saved | ConvertTo-Json -Depth 64) + "`n")
Write-Host "다음 버전용 값 저장 위치 · $savedPath"
Write-Host "회사용 가이드 · $result"
