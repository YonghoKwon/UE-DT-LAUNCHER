# 회사 업데이트 가이드 · 1.1.3 반영

> **이 PC/서버에 맞게 바꿀 값**
>
> | 항목 | 입력 |
> |---|---|
> | 기준 → 목표 | `1.1.2` → `1.1.3` |
> | Release | [`company-pilot-20261203-1.1.3`](https://github.com/YonghoKwon/UE-DT-LAUNCHER/releases/tag/company-pilot-20261203-1.1.3) · 소스 `404fdbe9f129f1a5372fbca7ca689aafc961aa2b` |
> | 승인된 서버 번들 SHA-256 | `c17becef0558b18f82a9f86df742eb77b142e4858e2653f0358cb68dc0c26d79`. Release의 `ue-dt-server-rhel84.tar.gz.sha256`과 대조합니다. |
> | 서버 / 운영 계정 | `<배포 서버>` / `<비root 운영 계정>` |
> | FTP 업로드 | 운영자 홈의 `~/uedt-upload` |
> | 이전 서버 설정 | `~/uedt-bundle/release-1.1.2/ue-dt-server-rhel84/company-dt-setup.conf` |
> | Windows PC1 / PC2 | PC1 `%LOCALAPPDATA%\UE-DT-Launcher\Windows` / PC2 `<공유 드라이브의 런처 폴더>`. 실제 등록 사용자로 실행하고 기존 바로가기를 사용합니다. |
> | Linux | `<Linux 등록 계정>` / `/dt/uedt/launcher/UeDtLauncher` / `/dt/uedt/<Linux 호스트>/launcher.config.json` |

## 1. 받을 파일과 FTP 전송

배포 담당자가 승인된 Release에서 여섯 파일을 받아 서버의 `~/uedt-upload`에 동일한 이름으로 바이너리 모드로 전송합니다.

| 파일 | 용도 |
|---|---|
| `ue-dt-server-rhel84.tar.gz` | 서버와 한 줄 반영 도구 |
| `ue-dt-server-rhel84.tar.gz.sha256` | 서버 번들 전송 검증 |
| `ue-dt-launcher-1.1.3-windows-x64.zip` | Windows 런처 자동 갱신 |
| `ue-dt-launcher-1.1.3-windows-x64.release.json` | Windows 접수 메타데이터 |
| `ue-dt-launcher-1.1.3-linux-x64.zip` | Linux 런처 자동 갱신 |
| `ue-dt-launcher-1.1.3-linux-x64.release.json` | Linux 접수 메타데이터 |

**정상** · 여섯 파일 전송 완료. **실패 시** · FTP 전송 이력과 대상 경로를 확인합니다.

## 2. 서버 반영 전 상태 확인

운영자 PC 터미널에서 아래 한 줄로 접속하고 터미널에서 인증합니다. 이후 서버 블록은 같은 SSH Bash에서 비root 운영 계정으로 실행합니다.

```bash
ssh '<비root 운영 계정>@<배포 서버>'
```

**정상** · 운영 계정의 Bash가 열립니다. **실패 시** · 대상 서버, 계정과 SSH 인증을 확인합니다.

`SHA`가 승인 기록과 일치하는지 확인하고 붙여 넣습니다. 1.1.2에서는 승인 해시를 검증한 새 번들의 `overview`로 현재 저장소를 읽습니다. 1.1.3 활성화 후에는 같은 `$SHA`와 함수를 사용해 반영 후 상태를 조회합니다.

```bash
V='1.1.3'
SHA='c17becef0558b18f82a9f86df742eb77b142e4858e2653f0358cb68dc0c26d79'
overview_report() (
    set -o pipefail
    umask 077
    log=$(mktemp "$HOME/uedt-overview.XXXXXXXX.log") || { printf '❌ overview · 로그 생성 실패\n'; exit 1; }
    active=/dt/publish/dt-current
    server="$active/server-linux-x64/UeDtLauncher.DistributionServer"
    overview_read() {
        readlink -f -- "$active" && systemctl --user is-active ue-dt-distribution.service || return 1
        "$server" --help >"$scratch/help" || return 1
        if ! grep -q '^overview ' "$scratch/help"; then
            bundle=ue-dt-server-rhel84.tar.gz
            [[ ${SHA,,} =~ ^[0-9a-f]{64}$ && -f $HOME/uedt-upload/$bundle && ! -L $HOME/uedt-upload/$bundle ]] || return 1
            cp --no-dereference -- "$HOME/uedt-upload/$bundle" "$scratch/$bundle" &&
                [[ ! -L $scratch/$bundle ]] &&
                (cd -- "$scratch" && printf '%s  %s\n' "${SHA,,}" "$bundle" | sha256sum --strict -c -) &&
                tar -xzf "$scratch/$bundle" -C "$scratch" ue-dt-server-rhel84/server-linux-x64 || return 1
            server="$scratch/ue-dt-server-rhel84/server-linux-x64/UeDtLauncher.DistributionServer"
        fi
        "$server" overview --config /dt/config/server.json --format text
    }
    scratch=$(mktemp -d "$HOME/.uedt-overview.XXXXXXXX") || { printf '❌ overview · 임시 폴더 생성 실패 · %s\n' "$log"; exit 1; }
    trap 'rm -rf -- "$scratch"' EXIT
    if overview_read >"$log" 2>&1; then printf '✅ overview · 서비스 active · %s\n' "$log"; else printf '❌ overview · %s\n' "$log"; exit 1; fi
)
overview_report
```

**정상** · `✅ overview · 서비스 active`. 로그에서 활성 경로, 디스크, 프로젝트와 권장판, 키, 등록 PC, 접수·게시를 확인합니다. **실패 시** · 서비스와 파일 전송, 승인 해시, 로그의 오류를 확인합니다.

## 서버 한 줄 반영

다운타임을 알리고 운영 계정의 같은 Bash에서 아래 한 줄만 실행합니다. 미리보기에 서버 전환, Windows·Linux 런처 접수·승격, 등록 PC의 런처 권한이 표시됩니다. 대상이 맞으면 `y`를 입력합니다. 이어서 서명 키 백업 암호를 두 번, 같은 암호로 백업 검증을 한 번 입력합니다. 도구가 운영자 소유의 업로드 폴더와 여섯 파일에서 그룹·기타 쓰기 권한을 제거합니다.

```bash
( SHA=${SHA,,}; umask 077; work=$(mktemp -d /tmp/uedt-site.XXXXXXXX) || exit 1; name=ue-dt-server-rhel84.tar.gz; log="$work/bootstrap.log"; if ( cd -- "$HOME/uedt-upload" && [[ -f $name && ! -L $name && $SHA =~ ^[0-9a-f]{64}$ ]] && cp --no-dereference -- "$name" "$work/$name" && [[ -f $work/$name && ! -L $work/$name ]] && cd -- "$work" && printf '%s  %s\n' "$SHA" "$name" | sha256sum --strict -c - && tar -xOzf "$name" ue-dt-server-rhel84/update-site.py > update-site.py && test -s update-site.py ) >"$log" 2>&1; then trap 'rm -f -- "$work/$name" "$work/update-site.py" "$log"; rmdir -- "$work"' EXIT; PYTHONIOENCODING=utf-8 python3 "$work/update-site.py" apply --version "$V" --sha256 "$SHA" --archive "$work/$name"; else rm -f -- "$work/$name" "$work/update-site.py"; printf '❌ 반영 도구 준비 · 업로드 파일과 승인 해시를 확인하세요. · %s\n' "$log" >&2; exit 1; fi )
```

**정상** · `✅ 반영 결과`, 양 OS 권장판 `1.1.3`, 등록 PC의 런처 권한이 나옵니다. **실패 시** · 표시된 단계 로그를 확인하고 원인을 정리한 뒤 같은 한 줄로 재개합니다. 갱신이 남아 있으면 이번 실행에서 백업을 검증합니다. `~/uedt-update-logs/release-1.1.3`, `~/uedt-bundle/release-1.1.3`, 암호화 키 백업을 보존합니다.

직전 설정 후보가 없거나 여러 개면 실제 직전 설정을 확인하고 마지막 `--archive "$work/$name"` 뒤에 `--previous-config '/절대/경로/company-dt-setup.conf'`를 추가합니다. 지정한 파일도 활성 게시본과 같은 번들의 매니페스트 및 실제 설치 설정에 맞아야 합니다.

## 4. 서버 반영 후 상태 확인

```bash
overview_report
```

**정상** · `✅ overview · 서비스 active`. 두 로그를 대조해 활성 서버 경로가 바뀌고 `ue-dt-launcher`의 Windows·Linux 권장판이 `1.1.3`, 대상 PC의 런처 권한이 유지되는지 확인합니다. **실패 시** · `overview` 로그와 반영 단계 로그를 확인합니다. 서비스 원복이 승인되면 [서버 원복](#서버-원복)을 실행합니다.

## 5. Windows PC 런처

PC1과 PC2에서 기존 런처의 실제 사용자로 일반 Windows PowerShell을 엽니다. 아래 블록은 현재 사용자와 공용 바탕 화면 및 시작 메뉴에서 일반 런처 바로가기를 찾습니다. 등록 설정이 여러 개이면 `$Shortcut`에 실제 바로가기의 절대 경로를 넣고 다시 실행합니다. 같은 PowerShell을 유지합니다.

```powershell
$V = '1.1.3'
$Shortcut = ''
function New-LauncherCheckLog($Name) {
    Join-Path $CheckLogDir ($Name + '-' + [guid]::NewGuid().ToString('N') + '.log')
}
$Launcher = $Config = $LinkPath = $null
try {
    $Desktop, $Public, $Start, $CommonStart = 'DesktopDirectory','CommonDesktopDirectory','StartMenu','CommonStartMenu' | ForEach-Object { [Environment]::GetFolderPath($_) }
    $Shell = New-Object -ComObject WScript.Shell
    $Links = if ($Shortcut) { Get-Item -LiteralPath $Shortcut -ErrorAction Stop } else { Get-ChildItem -LiteralPath @($Desktop,$Public,$Start,$CommonStart) -Filter '*.lnk' -File -Recurse -ErrorAction SilentlyContinue }
    $MatchesFound = @($Links | ForEach-Object {
        $Link = $Shell.CreateShortcut($_.FullName)
        $Arg = [regex]::Match($Link.Arguments, '(?:^|\s)--config(?:\s+|=)(?:"([^"]+)"|(\S+))')
        $Path = if ($Arg.Groups[1].Success) { $Arg.Groups[1].Value } else { $Arg.Groups[2].Value }
        if ($Link.TargetPath -and (Split-Path -Leaf $Link.TargetPath) -eq 'UeDtLauncher.exe' -and $Path -match '^(?:[A-Za-z]:[\\/]|\\\\)' -and (Test-Path -LiteralPath $Link.TargetPath -PathType Leaf) -and (Test-Path -LiteralPath $Path -PathType Leaf)) {
            [pscustomobject]@{ Exe = $Link.TargetPath; Config = $Path; Shortcut = $_.FullName }
        }
    } | Sort-Object Exe,Config -Unique)
    if ($MatchesFound.Count -ne 1) { throw "런처 후보 $($MatchesFound.Count)개. 실제 바로가기 경로를 지정하세요." }
    $Launcher, $Config, $LinkPath = $MatchesFound[0].Exe, $MatchesFound[0].Config, $MatchesFound[0].Shortcut
    $CheckLogDir = Join-Path (Split-Path -Parent $Launcher) 'company-update-logs'
    [IO.Directory]::CreateDirectory($CheckLogDir) | Out-Null
    "✅ $Launcher · --config=$Config"
} catch { $Launcher = $Config = $LinkPath = $null; "❌ $($_.Exception.Message)" }
```

**정상** · `✅`와 일반 EXE·설정 경로. **실패 시** · 탐색기에서 실제 바로가기를 찾아 **경로로 복사**하고 `$Shortcut`을 채웁니다. 로그 폴더에 오류가 나면 일반 계정의 런처 폴더 쓰기 권한을 확인합니다.

### PC2 빈 설정 경로 정리

1.1.2 기본 EXE를 직접 배치했던 PC2에서만 적용합니다. **완전 종료**한 뒤 실행합니다. 현재 설정의 선택 키·CA 경로 네 곳에서 빈 문자열이나 공백만 지웁니다. 파일을 다시 읽어 JSON과 변경 대상 목록을 검증하고 같은 폴더에 원본 바이트 백업을 남깁니다.

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $TempConfig = $null
    try {
        if (Get-Process -Name 'UeDtLauncher','UeDtLauncher.Developer' -ErrorAction SilentlyContinue) { throw '런처를 완전 종료하세요.' }
        if (!$Config -or !(Test-Path -LiteralPath $Config -PathType Leaf)) { throw '5단계에서 바로가기와 설정을 확인하세요.' }
        if ((Get-Item -LiteralPath $Config).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '실제 설정 파일 경로를 확인하세요.' }
        $BeforeHash = (Get-FileHash -LiteralPath $Config -Algorithm SHA256).Hash
        $Parsed = Get-Content -Raw -LiteralPath $Config -Encoding utf8 | ConvertFrom-Json
        if ($Parsed -isnot [pscustomobject]) { throw '설정이 JSON 객체인지 확인하세요.' }
        $Removed = @()
        foreach ($Pair in @(@($Parsed,'catalogPublicKeyPath'), @($Parsed,'manifestPublicKeyPath'), @($Parsed.security,'customCaCertificatePath'), @($Parsed.selfUpdate,'manifestPublicKeyPath'))) {
            if ($null -eq $Pair[0]) { continue }
            $Property = $Pair[0].PSObject.Properties[$Pair[1]]
            if ($null -ne $Property -and $Property.Value -is [string] -and [string]::IsNullOrWhiteSpace($Property.Value)) {
                $Removed += $Property.Name
                $Pair[0].PSObject.Properties.Remove($Property.Name)
            }
        }
        if (!$Removed.Count) { '✅ 정리할 빈 선택 경로 없음'; return }
        $Tag = [guid]::NewGuid().ToString('N')
        $BackupConfig = "$Config.before-1.1.3-$Tag.bak"
        $TempConfig = Join-Path (Split-Path -Parent $Config) "cu-$Tag.tmp"
        $Json = ConvertTo-Json -InputObject $Parsed -Depth 100 -WarningAction Stop
        [IO.File]::WriteAllText($TempConfig, $Json, [Text.UTF8Encoding]::new($false))
        $Verified = Get-Content -Raw -LiteralPath $TempConfig -Encoding utf8 | ConvertFrom-Json
        if ((ConvertTo-Json -InputObject $Verified -Depth 100 -WarningAction Stop) -cne $Json) { throw '새 설정의 JSON 검증에 실패했습니다.' }
        if ((Get-FileHash -LiteralPath $Config -Algorithm SHA256).Hash -ne $BeforeHash) { throw '작업 중 설정이 바뀌었습니다.' }
        [IO.File]::Replace($TempConfig, $Config, $BackupConfig)
        if ((Get-FileHash -LiteralPath $BackupConfig -Algorithm SHA256).Hash -ne $BeforeHash) { throw "백업 해시를 확인하세요. $BackupConfig" }
        "✅ 빈 경로 $($Removed.Count)개 정리 · 백업 $BackupConfig"
    } catch { "❌ $($_.Exception.Message)" }
    finally { if ($TempConfig -and (Test-Path -LiteralPath $TempConfig)) { Remove-Item -LiteralPath $TempConfig -ErrorAction SilentlyContinue } }
}
```

**정상** · `✅ 빈 경로 …개 정리` 또는 `✅ 정리할 빈 선택 경로 없음`. **실패 시** · 런처 종료, 설정 경로와 권한을 확인합니다. 백업이 생성됐으면 보존하고 운영 담당자에게 전달합니다.

### 자동 업데이트

기존 바로가기를 열고 트레이의 **새 버전 확인**을 선택합니다. 아래 상태 블록에서 `pending=1.1.3`이면 **완전 종료**한 뒤 같은 바로가기를 다시 엽니다. 이 블록을 한 번 더 실행해 `active=1.1.3`을 확인합니다. 기본 EXE는 기존 버전으로 남을 수 있습니다.

```powershell
try {
    if (!$Launcher) { throw '5단계에서 실제 바로가기를 확인하세요.' }
    $StatePath = Join-Path (Split-Path -Parent $Launcher) 'launcher-update-state\general.json'
    $State = if (Test-Path -LiteralPath $StatePath) { Get-Content -Raw -LiteralPath $StatePath -Encoding utf8 | ConvertFrom-Json -ErrorAction Stop }
    if ($State.active.version -eq $V -and !$State.pending) { "✅ active=$V" }
    elseif ($State.pending.version -eq $V) { "✅ pending=$V · 완전 종료 후 다시 시작" }
    else { "❌ active=$($State.active.version) · pending=$($State.pending.version) · $StatePath" }
} catch { "❌ $($_.Exception.Message)" }
```

**정상** · `✅ active=1.1.3`. **실패 시** · 다운로드가 끝났는지 확인하고, [Windows 상세 진단](#windows-상세-진단) 로그와 반영 후 권장판·PC 권한을 대조합니다. 자동 갱신이 계속 실패하면 [직접 교체](#자동-업데이트-실패-시-직접-교체)를 사용합니다.

## 6. Linux 런처

Linux PC의 **설정 파일을 소유한 등록 계정**으로 로그인합니다. 다른 계정은 기존 등록 키를 읽을 수 없습니다. 현재 실행기나 시작 스크립트에서 `--config`를 확인합니다. 경로를 모르면 아래 검색 명령을 사용합니다. `/dt`가 별도 디스크이므로 `/`를 시작점으로 한 `find -xdev` 대신 `/dt/uedt`를 직접 지정합니다.

```bash
umask 077; linux_log=$(mktemp "$HOME/uedt-linux-paths.XXXXXXXX.log") && if find /dt/uedt -xdev -type f \( -name UeDtLauncher -o -name launcher.config.json \) -user "$(id -un)" -print >"$linux_log" 2>&1 && test -s "$linux_log"; then printf '✅ 경로 후보 · %s\n' "$linux_log"; else printf '❌ 경로 후보 확인 · %s\n' "$linux_log"; fi
```

**정상**은 로그의 설정 경로와 런처 경로입니다. 런처가 공용 설치본이면 실행기를 확인합니다. 둘 이상의 설정이 나오면 시작 스크립트의 `--config`와 대조합니다. 아래에서 계정과 경로, 버전을 채웁니다. `run --no-launch`는 DT 앱 설치·갱신을 진행할 수 있고 앱 시작은 생략합니다. 첫 호출이 런처 슬롯을 준비하고 다음 호출이 활성화합니다.

```bash
V='1.1.3'
linux_user='<Linux 등록 계정>'
launcher='/dt/uedt/launcher/UeDtLauncher'
client_conf='/dt/uedt/<Linux 호스트>/launcher.config.json'
update_state="$(dirname -- "$launcher")/launcher-update-state/general.json"
linux_update() {
    local slot_hash candidate
    [[ $(id -un) == "$linux_user" && -O $client_conf && -r $client_conf && -x $launcher ]] || { printf '등록 계정, 설정 소유자 또는 실행 경로를 확인하세요.\n'; return 1; }
    "$launcher" run --no-launch --config "$client_conf" &&
    "$launcher" run --no-launch --config "$client_conf" &&
    slot_hash=$(python3 -c 'import json,re,sys; s=json.load(open(sys.argv[1])); a=s.get("active") or {}; h=a.get("manifestHash") or ""; assert a.get("version") == sys.argv[2] and not s.get("pending") and re.fullmatch("[0-9a-f]{64}", h), s; print(h)' "$update_state" "$V") &&
    candidate="$(dirname -- "$launcher")/launcher-versions/$V-$slot_hash/UeDtLauncher" &&
    "$candidate" --build-info &&
    "$candidate" doctor --online --config "$client_conf" --format text
}
umask 077
if linux_log=$(mktemp "$HOME/uedt-linux-update.XXXXXXXX.log"); then
    if linux_update >"$linux_log" 2>&1; then printf '✅ active=%s · doctor · %s\n' "$V" "$linux_log"; else printf '❌ Linux 런처 · %s\n' "$linux_log"; fi
else printf '❌ 사용자 홈에 로그를 생성할 수 없습니다.\n'; fi
```

**정상**은 `✅ active=<V>`입니다. 기본 EXE의 빌드 정보는 직전 버전일 수 있습니다. `pending`이 남거나 등록키 오류가 발생하면 로그인 계정, 설정 파일 소유자, 등록 권한, 로그의 지원 ID 순으로 확인합니다. [Linux 설치와 실행](../clients/linux.md#설치와-실행)

## 7. 현장 확인 · 여건에 따라 생략 가능

- [ ] Windows 한 대에서 **설치 위치 → 단순 폴더 선택**을 사용해 승인된 시험 폴더에서 한 번 확인합니다. 기존 위치와 시험 결과를 남깁니다.
- [ ] Windows 한 대에서 트레이에 `1.1.3`이 표시되는지, **새 버전 확인**에서 최신 결과가 나오는지 확인합니다.

생략한 항목은 `미실행`으로 기록합니다. 서버 반영 시각과 승인 해시, 양 OS 권장판, PC별 적용 방식과 버전, 실패 지원 ID, 원복 여부를 인계합니다. 암호·등록키·토큰은 기록에서 제외합니다. [운영 인수](operational-acceptance.md)

## 서버 원복

서버 원복 승인을 받은 운영자가 처음과 같은 Bash에서 아래 한 줄을 실행합니다. 새 SSH 세션이면 2단계의 `V`와 `SHA`를 먼저 설정합니다.

```bash
PYTHONIOENCODING=utf-8 python3 "$HOME/uedt-bundle/release-$V/ue-dt-server-rhel84/update-site.py" rollback --version "$V" --sha256 "$SHA"
```

**정상** · `✅ 서버 원복과 확인`. 직전 게시본·서비스를 확인합니다. 양 OS 권장판과 PC 권한은 유지됩니다. **실패 시** · 표시된 로그의 활성 경로와 진행 기록을 확인합니다. 원복을 시작한 상태로 같은 한 줄 반영을 다시 실행하면 도구가 중단하므로, 재갱신은 아래 수동 절차로 진행합니다.

## 부록 · 수동 재갱신

원복 뒤 같은 1.1.3을 다시 적용할 승인을 받은 서버 운영자가 사용합니다. 직전 원복의 진행 기록을 보존하고 새 키 백업을 만듭니다. 아래 세 블록은 같은 Bash에 한 블록씩 붙이며 암호가 필요한 줄은 단독 실행합니다.

```bash
V='1.1.3'
umask 077
stage="$HOME/uedt-bundle/release-$V/ue-dt-server-rhel84"
state="$HOME/uedt-update-logs/release-$V/state.json"
setup="$stage/dt-setup.sh"
conf="$stage/company-dt-setup.conf"
prepare_reapply() {
    [[ $(id -u) != 0 && -O $state && -O $conf && -x $setup ]] || return 1
    previous=$(python3 -c 'import json,sys; s=json.load(open(sys.argv[1])); assert s.get("rolled_back") is True and s["version"]==sys.argv[2]; print(s["previous"])' "$state" "$V") &&
    candidate=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["candidate"])' "$state") &&
    [[ $(readlink -f -- /dt/publish/dt-current) == "$previous" ]] &&
    (cd -- "$stage" && sha256sum --strict -c SHA256SUMS --quiet) && "$setup" check --config "$conf" &&
    backup_dir=$(mktemp -d "$HOME/uedt-key-backup/release-$V.XXXXXXXX")
}
reapply_log=$(mktemp "$HOME/uedt-reapply.XXXXXXXX.log") && if prepare_reapply >"$reapply_log" 2>&1; then printf '✅ 재갱신 준비 · %s\n' "$reapply_log"; else printf '❌ 재갱신 준비 · %s\n' "$reapply_log"; fi
```

**정상** · `✅ 재갱신 준비`. **실패 시** · 원복 상태와 번들 검증 로그를 확인합니다.

```bash
if [[ -n ${backup_dir:-} ]] && "$setup" key-backup --output "$backup_dir/signing.pem" --config "$conf" --korean-prompts; then printf '✅ 새 키 백업 · %s\n' "$backup_dir"; else printf '❌ 키 백업 · 재갱신을 중단하세요.\n'; fi
```

**정상** · 암호를 두 번 입력하고 `✅ 새 키 백업`. **실패 시** · 암호가 같은지와 백업 폴더를 확인합니다.

```bash
( set -o pipefail; keys=("${backup_dir:?준비와 백업을 먼저 하세요}"/signing-*.pem); if [[ ${#keys[@]} == 1 && -f ${keys[0]} && $(readlink -f -- /dt/publish/dt-current) == "$previous" ]] && "$setup" key-verify --backup "${keys[0]}" --config "$conf" --korean-prompts --site-previous "$previous" --site-candidate "$candidate" && ( "$setup" update --config "$conf" --site-previous "$previous" --site-candidate "$candidate" && "$setup" verify --config "$conf" && systemctl --user is-active ue-dt-distribution.service && [[ $(readlink -f -- /dt/publish/dt-current) == "$candidate" ]] ) >>"$reapply_log" 2>&1; then printf '✅ 서버 재갱신 · %s\n' "$reapply_log"; else printf '❌ 서버 재갱신 · %s\n' "$reapply_log"; exit 1; fi )
```

**정상** · 같은 암호로 새 백업을 검증한 뒤 `✅ 서버 재갱신`. 4단계 `overview`로 다시 확인합니다. **실패 시** · 백업 검증 출력과 재갱신 로그를 확인합니다. 재시도할 때도 키를 검증합니다.

초기 반영을 수동으로 해야 할 때는 같은 버전의 검증된 번들·설정을 준비하고 키 백업과 검증, 서버 갱신·확인, 양 OS 접수·승격, PC 권한 확인 순으로 수행합니다. [기존 수동 반영 절차 전문](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/404fdbe9f129f1a5372fbca7ca689aafc961aa2b/docs/operations/company-update-guide.md#수동-반영-기록--111--112) · [서버 운영](server.md) · [배포 게시와 승격](release.md#검증-후-승격)

## Windows 상세 진단

1.1.3에서 트레이의 새 버전 확인이 끝난 뒤 같은 PowerShell에서 아래 명령을 사용합니다. `$Config`는 실제 바로가기의 `--config` 경로입니다. 자동 적용의 통과 조건은 목표 빌드, `active` 슬롯의 1.1.3 및 최근 확인 결과 `up-to-date`입니다. 직접 교체했으면 아래 직접 교체 단계에서 검증한 EXE 해시를 이어서 사용할 수 있도록 같은 PowerShell로 돌아와 이 명령을 실행합니다. 기본 EXE의 목표 빌드와 해시, 온라인 점검을 확인합니다. 활성·대기 슬롯 없이 과거 자동 업데이트 실패만 남아 있어도 온라인 점검이 `healthy`이고 최근 확인이 `up-to-date`면 ✅이며, 실패 이력은 참고로 표시합니다. 이력이 없는 직접 교체는 `no-record`와 `not-checked/no-local-record`도 허용합니다. 서버 권장판은 4단계 overview 로그에서 확인합니다.

```powershell
$StatePath = Join-Path (Split-Path -Parent $Launcher) 'launcher-update-state\general.json'
$State = if (Test-Path -LiteralPath $StatePath) { Get-Content -Raw -LiteralPath $StatePath -Encoding utf8 | ConvertFrom-Json -ErrorAction Stop }
$DoctorLog = New-LauncherCheckLog 'doctor'
try {
    $DoctorExe = $Launcher
    if ($State.active.version -eq $V -and $State.active.manifestHash -match '^[0-9a-f]{64}$') {
        $DoctorExe = Join-Path (Split-Path -Parent $Launcher) "launcher-versions\$V-$($State.active.manifestHash)\UeDtLauncher.exe"
    }
    if (!(Test-Path -LiteralPath $DoctorExe -PathType Leaf)) { throw '실행 중인 런처의 경로를 확인하세요.' }
    $buildJson = & $DoctorExe --build-info 2>> $DoctorLog | Out-String
    $buildExit = $LASTEXITCODE
    $localJson = & $DoctorExe --powershell doctor --summary --config $Config --format json 2>> $DoctorLog | Out-String
    $localExit = $LASTEXITCODE
    $onlineJson = & $DoctorExe --powershell doctor --online --config $Config --format json 2>> $DoctorLog | Out-String
    $onlineExit = $LASTEXITCODE
    "build exit=$buildExit`n$buildJson`nsummary exit=$localExit`n$localJson`nonline exit=$onlineExit`n$onlineJson" |
        Add-Content -LiteralPath $DoctorLog -Encoding utf8
    if ($buildExit -ne 0 -or $localExit -ne 0 -or $onlineExit -ne 0) { throw '빌드 정보 또는 doctor 종료 코드를 확인하세요.' }
    $Build = ConvertFrom-Json -InputObject $buildJson
    $Local = ConvertFrom-Json -InputObject $localJson
    $Online = ConvertFrom-Json -InputObject $onlineJson
    $Online.checks | ForEach-Object { "[$($_.state)] $($_.name) $($_.message)" } |
        Add-Content -LiteralPath $DoctorLog -Encoding utf8
    if (($Build.version -split '\+')[0] -ne $V -or $Build.edition -ne 'General' -or $Build.platform -ne 'windows-x64') {
        throw "목표 일반 x64 빌드 불일치 · $($Build.version)"
    }
    $update = $Local.update
    $check = $Online.launcherUpdate
    $detail = "상태=$($update.status) · 활성=$($update.activeVersion) · 최근 확인=$($check.result)/$($check.reason)"
    $slotOk = $DoctorExe -ne $Launcher -and $update.status -eq 'active' -and $update.activeVersion -eq $V -and !$update.pendingVersion -and $check.result -eq 'up-to-date'
    $pastFailureOnly = $update.status -eq 'failed' -and $update.failedVersion -and !$update.activeVersion -and !$update.pendingVersion
    $directOk = $false
    if ($DoctorExe -eq $Launcher -and !$update.activeVersion -and !$update.pendingVersion) {
        $baseHash = (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash
        "기본 EXE SHA-256=$baseHash`n직접 교체에서 검증한 SHA-256=$VerifiedDirectHash" |
            Add-Content -LiteralPath $DoctorLog -Encoding utf8
        if ($VerifiedDirectHash -match '^[0-9a-f]{64}$' -and $baseHash -eq $VerifiedDirectHash) {
            $directOk = ($pastFailureOnly -and $check.result -eq 'up-to-date') -or
                ($update.status -eq 'no-record' -and
                    ($check.result -eq 'up-to-date' -or ($check.result -eq 'not-checked' -and $check.reason -eq 'no-local-record')))
        } else {
            throw '기본 EXE 해시를 확인하세요. 직접 교체 단계와 같은 PowerShell을 사용하세요.'
        }
    }
    if ($Online.healthy -ne $true -or !($slotOk -or $directOk)) { throw $detail }
    if ($directOk -and $pastFailureOnly) {
        "✅ doctor · 기본 EXE $V 및 해시 일치 · 온라인 점검 정상 · $DoctorLog"
        "참고 · 과거 자동 업데이트 실패 버전 $($update.failedVersion) · $DoctorLog"
    } else {
        "✅ doctor · $detail · $DoctorLog"
    }
} catch {
    $_ | Out-String | Add-Content -LiteralPath $DoctorLog -Encoding utf8
    "❌ $($_.Exception.Message) · $DoctorLog"
}
```

## 자동 업데이트 실패 시 직접 교체

Windows 사용자가 **완전 종료**한 뒤, 승인된 같은 Release의 일반용 `launcher-win-x64.zip`과 `.sha256`을 받습니다. PC2처럼 E:만 쓸 수 있으면 ZIP과 `.sha256`을 접근 가능한 E: 경로에 받고, 아래 작업 폴더와 임시 디렉터리는 기존 EXE의 폴더 안에 둡니다. 입력을 바꾼 뒤 같은 PowerShell에서 실행합니다. Windows PowerShell 5.1 이상을 사용합니다. [구형 PowerShell 절차](../clients/windows.md#구형-powershell에서-zip-확인과-교체)

기본 EXE에 직접 `--build-info`를 호출하면 활성 슬롯으로 연결될 수 있습니다. 아래 명령은 교체 대상 파일을 별도 이름으로 복사해 그 사본에서 `--build-info`를 읽고 기본 EXE 자체 버전으로 백업 이름을 정합니다. **설정 → 정보**와 슬롯 상태의 버전은 자동 업데이트 결과 확인에 사용합니다.

```powershell
$V = '1.1.3'
$Zip = '<launcher-win-x64.zip 절대 경로>'
$ErrorActionPreference = 'Stop'
function Read-LauncherBuild($Exe, $Name) {
    $Out = Join-Path $Work "$Name.json"
    $Err = Join-Path $Work "$Name.err.log"
    $Process = Start-Process -FilePath $Exe -ArgumentList '--build-info' -Wait -PassThru -RedirectStandardOutput $Out -RedirectStandardError $Err
    if ($Process.ExitCode -ne 0) { throw "$Name --build-info 실패. $Err" }
    Get-Content -Raw -LiteralPath $Out | ConvertFrom-Json
}
function Assert-LauncherClosed {
    if (Get-Process -Name 'UeDtLauncher','UeDtLauncher.Developer' -ErrorAction SilentlyContinue) { throw '런처가 실행 중입니다. 트레이에서 완전 종료하세요.' }
}
$Work = $Backup = $ExpectedRestoreHash = $ExpectedFailedHash = $VerifiedDirectHash = $null
$ReplaceLog = New-LauncherCheckLog 'replace'
try {
    Assert-LauncherClosed
    if ($V -notmatch '^\d+\.\d+\.\d+$') { throw '대상 버전을 확인하세요.' }
    if (!(Test-Path -LiteralPath $Launcher -PathType Leaf) -or (Split-Path -Leaf $Launcher) -ne 'UeDtLauncher.exe') { throw '일반 런처의 EXE 경로를 확인하세요.' }
    $Work = Join-Path (Split-Path -Parent $Launcher) ('cu-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $Work | Out-Null
    $Expected = ((Get-Content -Raw -LiteralPath "$Zip.sha256").Trim() -split '\s+')[0]
    $Actual = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash
    "expected=$Expected`nactual=$Actual" | Set-Content -LiteralPath (Join-Path $Work 'zip-hash.log')
    "work=$Work`nexpected=$Expected`nactual=$Actual" | Set-Content -LiteralPath $ReplaceLog -Encoding utf8
    if ($Expected -notmatch '^[0-9a-fA-F]{64}$' -or $Expected -ne $Actual) { throw '교체용 ZIP 해시가 일치하지 않습니다.' }
    $Unpacked = Join-Path $Work 'unpacked'
    $OldTemp, $OldTmp, $OldBundle = $env:TEMP, $env:TMP, $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
    try {
        $env:TEMP = $env:TMP = $Work
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $Work 'b'
        $Probe = Join-Path $Work 'probe.exe'
        [IO.File]::Copy($Launcher, $Probe, $false)
        $OriginalHash = (Get-FileHash -LiteralPath $Probe -Algorithm SHA256).Hash
        $Installed = Read-LauncherBuild $Probe 'bootstrap'
        $Previous = ($Installed.version -split '\+')[0]
        if ($Previous -notmatch '^\d+\.\d+\.\d+$' -or $Installed.edition -ne 'General' -or $Installed.platform -ne 'windows-x64') { throw "기본 EXE 빌드 확인 필요. 현재=$($Installed.version) $($Installed.edition) $($Installed.platform)" }
        Expand-Archive -LiteralPath $Zip -DestinationPath $Unpacked
        $Candidate = Join-Path $Unpacked 'UeDtLauncher.exe'
        $Build = Read-LauncherBuild $Candidate 'candidate'
        if (($Build.version -split '\+')[0] -ne $V -or $Build.edition -ne 'General' -or $Build.platform -ne 'windows-x64') { throw '후보의 버전, 일반 에디션 또는 Windows x64가 일치하지 않습니다.' }
        $CandidateHash = (Get-FileHash -LiteralPath $Candidate -Algorithm SHA256).Hash
        Assert-LauncherClosed
        if ((Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash -ne $OriginalHash) { throw '점검 이후 기본 EXE가 변경됐습니다. 경로를 다시 확인하세요.' }
        if ($CandidateHash -eq $OriginalHash) {
            "✅ $V 이미 최신 · $ReplaceLog"
        } else {
            $BackupPath = "$Launcher.$Previous.bak"
            if (Test-Path -LiteralPath $BackupPath) { throw "기존 백업을 보존하세요. $BackupPath" }
            [IO.File]::Replace($Candidate, $Launcher, $BackupPath)
            $Backup = $BackupPath
            $ExpectedRestoreHash = $OriginalHash
            $ExpectedFailedHash = $CandidateHash
            if ((Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash -ne $CandidateHash) { throw '교체 후 EXE 해시 확인에 실패했습니다.' }
            "백업=$Backup`n복원 예상 SHA-256=$ExpectedRestoreHash`n교체본 예상 SHA-256=$ExpectedFailedHash" |
                Add-Content -LiteralPath $ReplaceLog -Encoding utf8
            "✅ $V EXE 교체 · 백업 $Backup · $ReplaceLog"
        }
        $VerifiedDirectHash = $CandidateHash
    } finally {
        $env:TEMP = $OldTemp
        $env:TMP = $OldTmp
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $OldBundle
    }
} catch {
    $_ | Out-String | Add-Content -LiteralPath $ReplaceLog -Encoding utf8
    "❌ $($_.Exception.Message) · $ReplaceLog"
}
```

**정상**은 `✅ EXE 교체`와 `UeDtLauncher.exe.<이전버전>.bak`, 또는 기본 EXE와 후보의 해시가 같을 때의 `✅ 이미 최신`입니다. 이미 최신이면 기본 EXE를 그대로 두고 백업도 만들지 않습니다. 기존 바로가기로 다시 실행하고 **설정 → 정보**에서 버전을 확인합니다. 이미 실행 중이라고 나오면 트레이로 돌아가 종료합니다. 해시·쓰기 권한 오류는 ZIP과 실제 사용자 경로를 확인합니다. 교체한 EXE의 시작이나 연결이 실패하고 복구가 승인되면 완전히 종료한 후 아래를 같은 PowerShell에서 실행합니다. 이전 파일을 복구하고 교체했던 파일도 보존합니다.

```powershell
$RestoreLog = New-LauncherCheckLog 'restore'
try {
    Assert-LauncherClosed
    if (!$Backup -or !(Test-Path -LiteralPath $Backup -PathType Leaf)) { throw '이전 EXE 백업을 찾을 수 없습니다.' }
    $BeforeBackup = (Get-FileHash -LiteralPath $Backup -Algorithm SHA256).Hash
    $BeforeCurrent = (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash
    "before backup=$BeforeBackup`nbefore current=$BeforeCurrent" | Set-Content -LiteralPath $RestoreLog -Encoding utf8
    if ($BeforeBackup -ne $ExpectedRestoreHash -or $BeforeCurrent -ne $ExpectedFailedHash) { throw '복원 전 백업 또는 현재 EXE 해시 불일치' }
    $Failed = $Launcher + '.failed-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    [IO.File]::Replace($Backup, $Launcher, $Failed)
    $AfterCurrent = (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash
    $AfterSaved = (Get-FileHash -LiteralPath $Failed -Algorithm SHA256).Hash
    "after restored=$AfterCurrent`nafter saved=$AfterSaved`n복원=$Launcher`n교체본 보존=$Failed" |
        Add-Content -LiteralPath $RestoreLog -Encoding utf8
    if ($AfterCurrent -ne $BeforeBackup -or $AfterSaved -ne $BeforeCurrent) { throw '복원 후 두 EXE의 해시를 확인하세요.' }
    "✅ 이전 EXE 복원 · $RestoreLog"
} catch {
    $_ | Out-String | Add-Content -LiteralPath $RestoreLog -Encoding utf8
    "❌ $($_.Exception.Message) · $RestoreLog"
}
```

복원 후 같은 바로가기로 시작해 **설정 → 정보**와 **연결 진단**을 확인합니다. 자동 업데이트 슬롯은 이 EXE 복원과 별개입니다. 이전 버전으로 돌아가지 않거나 다시 목표 버전이 준비되면 배포 운영자가 4단계의 권장판과 진단 로그를 확인합니다.
