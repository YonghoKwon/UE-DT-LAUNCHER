param(
    [Parameter(Mandatory)][ValidateSet('Verify', 'Draft', 'Publish', 'Latest')][string]$Stage,
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Tag,
    [string]$PreviousServerVersion,
    [Parameter(Mandatory)][string]$ApprovedCommit,
    [Parameter(Mandatory)][string]$ApprovedCandidateSha256,
    [Parameter(Mandatory)][string]$ReleaseTitle,
    [Parameter(Mandatory)][string]$ReleaseNotes,
    [Parameter(Mandatory)][string]$Download
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($PSVersionTable.PSVersion -lt [version]'7.4') { throw 'PowerShell 7.4 이상에서 실행하세요.' }
if ([string]::IsNullOrWhiteSpace($ReleaseTitle) -or [string]::IsNullOrWhiteSpace($ReleaseNotes)) {
    throw 'ReleaseTitle과 ReleaseNotes에 승인된 제목과 본문 파일 경로를 입력하세요.'
}
if ($Repository -cnotmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'GitHub 저장소를 소유자/저장소 형식으로 입력하세요.' }
if ($ApprovedCommit -cnotmatch '^[a-f0-9]{40}$') { throw '승인된 전체 SHA를 확인하세요.' }
if ($ApprovedCandidateSha256 -cnotmatch '^[a-f0-9]{64}$') { throw '승인된 candidate.json SHA-256을 확인하세요.' }
if (Test-Path -LiteralPath $Download) { throw "아직 없는 다운로드 폴더를 지정하세요. $Download" }

$markerPrefix = 'Approved candidate.json SHA-256:'
$marker = "$markerPrefix $ApprovedCandidateSha256"
$notesFile = Get-Item -LiteralPath $ReleaseNotes -ErrorAction SilentlyContinue
if ($notesFile -isnot [IO.FileInfo]) { throw "승인된 Release 본문 파일을 찾을 수 없습니다. $ReleaseNotes" }
try {
    $notes = [Text.UTF8Encoding]::new($false, $true).GetString([IO.File]::ReadAllBytes($notesFile.FullName)).TrimStart([char]0xFEFF)
} catch {
    throw "Release 본문을 읽을 수 없습니다. UTF-8 Markdown 파일을 확인하세요. $ReleaseNotes"
}
if ([string]::IsNullOrWhiteSpace($notes)) { throw "Release 본문 파일이 비었습니다. $ReleaseNotes" }
if ($notesFile.Name -like 'COMPANY-UPDATE-*' -or $notes.Contains('회사 내부용, 외부에 올리지 마세요')) {
    throw '회사용 가이드는 Release 본문으로 게시할 수 없습니다.'
}
$companyTable = [regex]::Match($notes, '(?s)<!-- company-values:begin -->\s*(.*?)\s*<!-- company-values:end -->')
if ($companyTable.Success) {
    $rows = @($companyTable.Groups[1].Value -split '\r?\n' | Select-Object -Skip 2)
    if ($rows | Where-Object { $_ -match '^\|[^|]+\|[^|]+\|[^|]+\|[ \t]*[^|\s][^|]*\|[ \t]*$' }) {
        throw '회사 값이 있는 가이드는 Release 본문으로 게시할 수 없습니다.'
    }
}

function Get-CandidateLines([string]$body) {
    $body -split '\r?\n' | Where-Object { $_ -like "$markerPrefix*" }
}

if (Get-CandidateLines $notes) { throw "Release 본문 파일에서 후보 식별 줄을 빼세요. $ReleaseNotes" }
if ([version]$Version -ge [version]'1.2.3') {
    $converterUrl = "https://github.com/$Repository/blob/$ApprovedCommit/tools/Convert-CompanyRollout.ps1"
    if (!$notes.Contains($converterUrl)) {
        $notes = $notes.TrimEnd("`r", "`n") + "`n`n[회사 값 변환 파일 (Windows PowerShell)]($converterUrl)"
    }
}
$approvedBody = $notes.TrimEnd("`r", "`n") + "`n`n$marker`n"

function Invoke-GitHub {
    $output = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub 명령이 실패했습니다. 위 오류와 Release 상태를 확인하세요. 종료 코드 $LASTEXITCODE" }
    $output
}

function Get-Release {
    $matchesForTag = @(Invoke-GitHub api --hostname github.com "repos/$Repository/releases?per_page=100" --paginate --jq '.[] | @json' |
        ForEach-Object { ConvertFrom-Json -InputObject $_ } |
        Where-Object { $_.tag_name -ceq $Tag })
    if ($matchesForTag.Count -gt 1) { throw "태그 $Tag 의 Release가 여럿입니다. 소유자에게 확인하세요." }
    $matchesForTag
}

function Wait-Release([int]$TimeoutSeconds = 30, [string]$Context = '목록 조회') {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $delay = 2.0
    while ($true) {
        $found = Get-Release
        if ($found) { return $found }
        $remaining = $TimeoutSeconds - $timer.Elapsed.TotalSeconds
        if ($remaining -le 0) {
            throw "태그 $Tag 의 Release가 ${TimeoutSeconds}초 동안 GitHub 목록에 나타나지 않았습니다($Context). GitHub Releases 페이지에서 태그·초안 생성 여부와 네트워크·GitHub 상태를 확인한 뒤 다시 실행하세요."
        }
        $waitSeconds = [Math]::Min($delay, $remaining)
        Start-Sleep -Milliseconds ([int][Math]::Ceiling($waitSeconds * 1000))
        $delay = [Math]::Min($delay * 2.0, 8.0)
    }
}

function Wait-Assets($releaseId, [int]$ExpectedCount, [int]$TimeoutSeconds = 30) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $delay = 2.0
    while ($true) {
        $assets = @(Get-Assets $releaseId)
        if ($assets.Count -eq $ExpectedCount) { return ,$assets }
        if ($assets.Count -gt $ExpectedCount) {
            throw "태그 $Tag 의 자산 수가 예상과 다릅니다($($assets.Count)/$ExpectedCount). 소유자에게 확인하세요."
        }
        $remaining = $TimeoutSeconds - $timer.Elapsed.TotalSeconds
        if ($remaining -le 0) {
            throw "태그 $Tag 의 업로드 자산이 ${TimeoutSeconds}초 동안 GitHub 목록에 모두 나타나지 않았습니다($($assets.Count)/$ExpectedCount). GitHub Releases 자산 목록에서 업로드 완료 여부와 네트워크·GitHub 상태를 확인한 뒤 초안 단계를 다시 실행하세요."
        }
        $waitSeconds = [Math]::Min($delay, $remaining)
        Start-Sleep -Milliseconds ([int][Math]::Ceiling($waitSeconds * 1000))
        $delay = [Math]::Min($delay * 2.0, 8.0)
    }
}

function Get-RemoteTag {
    $refs = Invoke-GitHub api --hostname github.com "repos/$Repository/git/matching-refs/tags/$Tag" | ConvertFrom-Json
    $refs | Where-Object { $_.ref -ceq "refs/tags/$Tag" }
}

function Assert-TrackedRelease($release, $draft, $releaseId) {
    $candidateLines = @(Get-CandidateLines $release.body)
    if (!$release -or $release.id -ne $releaseId -or $release.draft -ne $draft -or
        !$release.prerelease -or $candidateLines.Count -ne 1 -or $candidateLines[0] -cne $marker) {
        throw "태그 $Tag 의 Release 상태 또는 후보 기록이 다릅니다. 소유자에게 확인하세요."
    }
    if ([version]$Version -ge [version]'1.2.3' -and
        ($release.body -replace '\r\n', "`n").TrimEnd("`n") -cne
        ($approvedBody -replace '\r\n', "`n").TrimEnd("`n")) {
        throw "태그 $Tag 의 Release 본문 또는 변환 도구 링크가 승인 본문과 다릅니다."
    }
    $remoteTag = Get-RemoteTag
    if ($remoteTag.object.type -cne 'commit' -or $remoteTag.object.sha -cne $ApprovedCommit) {
        throw "태그 $Tag 가 승인된 커밋을 가리키지 않습니다. 소유자에게 확인하세요."
    }
}

function Get-Assets($releaseId) {
    $assets = @(Invoke-GitHub api --hostname github.com "repos/$Repository/releases/$releaseId/assets?per_page=100" --paginate --jq '.[] | @json' |
        ForEach-Object { ConvertFrom-Json -InputObject $_ })
    if (@($assets | Where-Object { $_.name -cnotin $names }).Count -or
        @($assets.name | Sort-Object -CaseSensitive -Unique).Count -ne $assets.Count) {
        throw "태그 $Tag 의 자산에 허용 목록 밖의 이름 또는 중복이 있습니다. 소유자에게 확인하세요."
    }
    foreach ($asset in $assets) {
        $expected = $record.public.($asset.name)
        if (($asset.size -isnot [long] -and $asset.size -isnot [int]) -or $asset.size -ne $expected.size) {
            throw "자산 '$($asset.name)' 크기가 승인 후보와 다릅니다. 소유자에게 확인하세요."
        }
        if ($null -ne $asset.digest -and $asset.digest -ine "sha256:$($expected.sha256)") {
            throw "자산 '$($asset.name)' SHA-256이 승인 후보와 다릅니다. 소유자에게 확인하세요."
        }
    }
    if (@($assets | Where-Object state -CNE 'uploaded').Count) {
        throw "태그 $Tag 에 업로드가 끝나지 않은 자산이 있습니다. 소유자에게 확인하세요."
    }
    $assets
}

$root = Split-Path -Parent $PSScriptRoot
$verifier = Join-Path $root 'tools/company-release-candidate.py'
$renderer = Join-Path $root 'tools/render-company-rollout.py'
$public = Join-Path $Candidate 'public'
$names = @(python $verifier verify $Candidate $ApprovedCandidateSha256)
if ($LASTEXITCODE -ne 0 -or !$names) { throw "인수 후보를 확인하세요. $Candidate" }
$record = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $Candidate 'candidate.json') | ConvertFrom-Json
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $commit -cne $ApprovedCommit -or
    $record.sourceCommit -cne $ApprovedCommit -or $record.version -cne $Version) {
    throw '게시용 checkout, 후보 기록, 인수 기록의 전체 SHA와 버전을 확인하세요.'
}
$previousArgs = @()
if ([version]$Version -lt [version]'1.2.3') {
    if ($PreviousServerVersion) { $previousArgs = @('--previous-server-version', $PreviousServerVersion) }
} elseif ($PreviousServerVersion) {
    throw '1.2.3 이상은 직전 서버 버전을 입력하지 않습니다.'
}
$listed = @(python $renderer $public $Version $ApprovedCommit --tag $Tag @previousArgs --public-output $public --list-release-assets)
if ($LASTEXITCODE -ne 0 -or !$listed -or (Compare-Object $names $listed -CaseSensitive)) {
    throw "공개 자산이 허용 목록과 다르거나 가이드의 값이 다릅니다. $public"
}
if ($Stage -eq 'Verify') {
    "OK Verify $Tag $ApprovedCandidateSha256"
    return
}

$target = "github.com/$Repository"
$createdDraft = $false
$uploadedAssets = $false
$release = Get-Release
if ($Stage -eq 'Draft' -and !$release) {
    if (Get-RemoteTag) { throw "태그 $Tag 가 이미 있습니다. 업로드를 멈췄습니다. 소유자에게 확인하세요." }
    $draftNotes = New-TemporaryFile
    try {
        [IO.File]::WriteAllText($draftNotes.FullName, $approvedBody)
        Invoke-GitHub api --hostname github.com --method POST "repos/$Repository/git/refs" -f "ref=refs/tags/$Tag" -f "sha=$ApprovedCommit" | Out-Null
        Invoke-GitHub release create $Tag --repo $target --draft --prerelease --verify-tag --title $ReleaseTitle --notes-file $draftNotes.FullName | Out-Null
        $createdDraft = $true
    } finally {
        Remove-Item -LiteralPath $draftNotes.FullName
    }
    $release = Wait-Release -TimeoutSeconds 30 -Context '초안 생성 직후'
}
if (!$release) { throw "태그 $Tag 의 Release가 없습니다. 초안 단계부터 확인하세요." }

$releaseId = $release.id
$draft = $Stage -ne 'Latest'
Assert-TrackedRelease $release $draft $releaseId
$existing = @(Get-Assets $releaseId)
if ($Stage -eq 'Draft') {
    # 재시도할 때는 기존 파일을 내려받아 확인한 뒤 누락된 파일만 올립니다.
    if ($existing) {
        $partial = "$Download.partial-$([Guid]::NewGuid().ToString('N'))"
        Invoke-GitHub release download $Tag --repo $target --pattern '*' --dir $partial
        foreach ($name in $existing.name) {
            $file = Join-Path $partial $name
            if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $record.public.$name.sha256) {
                throw "초안 자산 SHA-256이 다릅니다. $file"
            }
        }
    }
    $missing = @($names | Where-Object { $_ -cnotin $existing.name } | ForEach-Object { Join-Path $public $_ })
    if ($missing) {
        Assert-TrackedRelease (Get-Release) $true $releaseId
        Invoke-GitHub release upload $Tag @missing --repo $target
        $uploadedAssets = $true
    }
}

$ready = if ($uploadedAssets) { @(Wait-Assets $releaseId $names.Count 30) } else { @(Get-Assets $releaseId) }
if ($ready.Count -ne $names.Count) { throw "태그 $Tag 의 자산이 빠졌습니다. 초안 단계부터 확인하세요." }
Invoke-GitHub release download $Tag --repo $target --pattern '*' --dir $Download
python $verifier verify $Candidate $ApprovedCandidateSha256 --downloaded $Download | Out-Null
if ($LASTEXITCODE -ne 0) { throw "내려받은 자산이 인수 기록과 다릅니다. $Download" }
$verifiedRelease = if ($createdDraft -or $uploadedAssets) { Wait-Release -TimeoutSeconds 30 -Context '업로드 직후' } else { Get-Release }
Assert-TrackedRelease $verifiedRelease $draft $releaseId
if (Compare-Object $ready @(Get-Assets $releaseId) -Property id, name, size, digest -CaseSensitive) {
    throw "확인 중 태그 $Tag 의 자산이 바뀌었습니다. 소유자에게 확인하세요."
}

if ($Stage -eq 'Publish') {
    Invoke-GitHub release edit $Tag --repo $target --tag $Tag --verify-tag --draft=false --prerelease --latest=false
} elseif ($Stage -eq 'Latest') {
    Invoke-GitHub release edit $Tag --repo $target --tag $Tag --verify-tag --prerelease=false --latest
}
"OK $Stage $Tag $ApprovedCandidateSha256"
