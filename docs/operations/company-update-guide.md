# 회사 업데이트 가이드

## 서버 한 줄 반영

운영자는 승인된 Release에서 `ue-dt-server-rhel84.tar.gz`와 그 `.sha256`, `ue-dt-launcher-<V>-windows-x64`와 `ue-dt-launcher-<V>-linux-x64`의 `.zip`·`.release.json`을 내려받습니다. 같은 이름의 여섯 파일을 `~/uedt-upload`에 바이너리 모드로 올립니다.

1.1.3부터 서버 번들에 반영 도구가 포함됩니다. 아래 `V`와 `SHA`에는 목표 버전과 승인된 Release에서 별도로 확인한 **서버 번들** SHA-256을 넣으세요. 다운타임을 알린 뒤 서버에 비root 운영 계정으로 SSH 접속하여 Bash에서 한 줄을 실행합니다.

```bash
( V='1.1.3'; SHA='<승인된 서버 번들 SHA-256>'; SHA=${SHA,,}; umask 077; work=$(mktemp -d /tmp/uedt-site.XXXXXXXX) || exit 1; name=ue-dt-server-rhel84.tar.gz; log="$work/bootstrap.log"; if ( cd -- "$HOME/uedt-upload" && [[ -f $name && ! -L $name && $SHA =~ ^[0-9a-f]{64}$ ]] && cp --no-dereference -- "$name" "$work/$name" && [[ -f $work/$name && ! -L $work/$name ]] && cd -- "$work" && printf '%s  %s\n' "$SHA" "$name" | sha256sum --strict -c - && tar -xOzf "$name" ue-dt-server-rhel84/update-site.py > update-site.py && test -s update-site.py ) >"$log" 2>&1; then trap 'rm -f -- "$work/$name" "$work/update-site.py" "$log"; rmdir -- "$work"' EXIT; PYTHONIOENCODING=utf-8 python3 "$work/update-site.py" apply --version "$V" --sha256 "$SHA" --archive "$work/$name"; else rm -f -- "$work/$name" "$work/update-site.py"; printf '❌ 반영 도구 준비 · 업로드 파일과 승인 해시를 확인하세요. · %s\n' "$log" >&2; exit 1; fi )
```

초기 점검은 업로드 파일과 서버 상태를 읽고, 운영 계정 홈의 비공개 임시 폴더에서 번들을 검사합니다. 임시 폴더는 명령이 끝날 때 정리됩니다. 활성 게시본과 매니페스트 해시가 일치하는 이전 작업 폴더에서 `company-dt-setup.conf`를 선택합니다. 후보가 없거나 여러 개라면 실패 로그를 확인하세요. 직전 반영의 설정을 확인한 뒤 위 명령의 마지막 `--archive "$work/$name"` 뒤에 `--previous-config '/절대/경로/company-dt-setup.conf'`를 붙일 수 있습니다. 지정한 설정도 같은 폴더의 `SHA256SUMS`와 실제 설치 설정을 대조합니다.

번들과 설치 사전 점검이 끝나면 서버의 현재·목표 버전, 활성 경로, 번들 SHA-256, 양 OS 런처와 등록 PC 권한 미리보기가 표시됩니다. 이 범위를 확인하고 **y**를 한 번 입력하세요. 승인 후 운영자 소유인 업로드 폴더와 파일의 그룹·기타 쓰기 권한을 제거하고 변경을 기록합니다. 이어서 영구 반영 폴더와 진행 기록을 만들고 서명 키 백업 암호를 두 번, 검증에 같은 암호를 한 번 받습니다. 암호는 SSH 터미널에 직접 입력합니다. 승인은 두 런처 게시·승격과 미리보기에 나온 누락 권한 추가에 함께 적용됩니다.

| 단계 | 서버에서 수행하는 작업 | 실패 시 확인할 내용 |
|---|---|---|
| 1~3 | 운영 계정·로그 폴더 확인, 업로드 검사 및 권한 정리, 활성 서비스와 직전 설정 검색 | 계정과 파일 소유자, FTP 전송, `active`, 직전 설정 후보 |
| 4~5 | Release와 `.sha256` 대조, 개인 작업 폴더에 번들 풀기, 내부 해시·설정·`check`, 서명 키 백업과 검증 | 승인 해시, 설정 사본 및 `operatorUser`, 백업 암호와 검증 기록 |
| 6~7 | `update`·`verify`·활성 경로 확인, 두 OS 런처 게시 후 각각 승격 | 활성 경로, 기존 접수/게시 상태, 승격 revision |
| 8~9 | 미리 본 등록 PC 권한 일괄 추가, 권장판과 권한 요약 | 추가 대상 변경, 만료·폐기·권한 정책이 없는 PC, 두 런처 권장판 |

`✅`는 해당 단계가 완료됐다는 뜻입니다. `❌`이면 표시한 로그에서 원인을 확인한 뒤 같은 명령으로 재개하세요. `~/uedt-update-logs/release-<버전>/state.json`에 체크포인트가 저장됩니다. 반영 중이라면 남은 범위를 미리 보여 주고 `y`를 받습니다. 서버 갱신이 남아 있으면 이번 실행에서 백업의 소유권·권한·해시를 비교하고 암호를 한 번 더 받아 키를 검증합니다. 같은 메타데이터로 게시가 끝난 런처는 다시 접수하지 않습니다. 완료된 반영을 조회할 때는 현재 활성 게시본·권장판·PC 권한을 다시 확인하고 기록과 다르면 중단합니다. `~/uedt-bundle/release-<버전>`과 백업·로그를 보존하세요.

서버 원복이 승인되면 같은 서버 계정에서 결과에 표시된 한 줄을 실행합니다. 경로·버전·해시를 이번 반영 값으로 채우면 아래 명령으로도 실행할 수 있습니다.

```bash
PYTHONIOENCODING=utf-8 python3 "$HOME/uedt-bundle/release-1.1.3/ue-dt-server-rhel84/update-site.py" rollback --version '1.1.3' --sha256 '<승인된 서버 번들 SHA-256>'
```

`✅ 서버 원복과 확인`은 이전 게시본과의 경로 일치, 서버 `verify`와 사용자 서비스 `active`를 뜻합니다. 원복 실패 시 표시된 로그에서 진행 기록과 활성 경로를 확인하세요. 양 OS 권장판과 등록 PC 권한은 서버 원복 이후에도 유지됩니다. [서버 갱신과 원복](#4-3-갱신과-원복)

서버 성공 뒤 등록 PC의 Windows·Linux 런처는 아래 6~8단계에서 확인합니다. 해당 명령의 목표 버전을 이번 Release 버전으로 바꿔 실행하세요.

## 수동 반영 기록 · 1.1.1 → 1.1.2

> **이 서버/PC에 맞게 바꿀 값**
>
> | 값 | 입력할 내용과 확인 위치 |
> |---|---|
> | `V`, `bundle_sha` | `1.1.2`와 승인된 Release의 서버 번들 SHA-256. 현재 런처 버전은 설정 → 정보에서 기록합니다. |
> | Release | `company-pilot-20261203-1.1.2`, 후보 `7087aba73c17f80d1d2df4cba2cb27c9961bdb01` |
> | 서버 주소 / 운영 계정 | `<서버 주소>` / `<운영계정>` (비root). SSH 비밀번호와 2차 인증을 준비합니다. |
> | FTP 수신 폴더 | `/home/<운영계정>/uedt-upload` (회차 공통) |
> | `old_conf` | 직전 서버 설정. 예시 `$HOME/uedt-bundle/release-1.1.1/ue-dt-server-rhel84/company-dt-setup.conf`. 아래 3단계에서 후보를 찾습니다. |
> | Windows PC1 / PC2 | 각 PC의 실제 실행 계정, `<바로가기 경로>`, `<런처 EXE 경로>`, `<설정 파일 경로>`, 쓰기 가능한 점검 로그 폴더, 서버 등록 ID. 아래 6단계 첫 명령에서 `TargetPath`와 `--config`를 조회합니다. |
> | Linux | `<Linux 등록 계정>`, `/dt/uedt/launcher/UeDtLauncher`, `/dt/uedt/<Linux 호스트>/launcher.config.json`, 서버 등록 ID. 아래 7단계에서 경로와 설정 파일 소유자를 조회합니다. |
> | 보관·전달 | `<다운로드 폴더>`, 승인된 Release 태그와 후보 SHA, 작업 시간, PC별 변경 전 버전, 점검 담당자 |
>
> [서버 설정 검색](#3-서버-현재-상태-확인) · [Windows 바로가기 조회](#경로-찾기) · [Linux 경로와 소유자 검색](#7-linux-런처)

이미 설치된 회사 서버와 등록된 PC의 일반 런처를 갱신하는 절차입니다. 승인된 작업 시간에 서버 운영자가 1~5단계를, 각 PC의 실제 사용자가 6~7단계를 실행하고 8단계에서 함께 확인합니다. 신규 환경은 [서버 설치](server.md), [PC 등록](../enrollment.md#portable-등록), [Windows](../clients/windows.md), [Linux](../clients/linux.md) 절차를 따릅니다.

```mermaid
flowchart TD
    A[운영자 · 승인된 Release에서 6개 다운로드 및 FTP] --> B[자동 · 서버 상태, 번들 해시와 설정 검사]
    B --> C[운영자 · 서명 키 암호 입력 및 검증]
    C --> D[자동 · 서버 갱신, verify와 active 검사]
    D --> E[운영자 · Windows와 Linux 접수 각각 승인]
    E --> F[자동 · OS별 revision 조회, 승격과 권장판 검사]
    F --> G[자동 · 등록 PC 권한 조회]
    G -->|권한 누락| H[운영자 · 일괄 추가 미리보기와 y 승인]
    G -->|권한 있음| I[사용자 · Windows 트레이 조작 및 버전 확인]
    H --> I
    H --> J[사용자 · Linux run 두 번과 활성 슬롯 확인]
    G -->|권한 있음| J
    I --> K[사용자 · 현장 점검과 결과 기록]
    J --> K
```

| 순서 | 실행 위치 | 명령 또는 조작 | 통과 기준 |
|---|---|---|---|
| 1 | 운영자 PC / GitHub·FTP | Release에서 6개 내려받아 공통 수신 폴더에 그대로 전송 | FTP 전송 완료 6개 |
| 2~3 | 운영 서버 / SSH Bash | 런처 쌍 복사, 로그인·설정·활성 게시본·서비스 확인 | 복사 성공, 올바른 운영 계정과 직전 설정, `active` |
| 4 | 운영 서버 / SSH Bash | 번들과 `check` → 키 백업과 검증 → `update`와 `verify` | 키 증명, 서비스 `active`, 이전과 다른 활성 게시본 |
| 5 | 운영 서버 / SSH Bash | 두 OS 수동 접수 → `promote` → 등록 PC 권한 확인 | 두 권장판이 새 버전, 각 PC에 런처 트랙 권한 |
| 6~7 | 등록 PC / 실제 사용 계정 | Windows 트레이·필요 시 EXE 교체, Linux `run --no-launch` 두 번 | Windows 설정 → 정보 또는 확인 명령, Linux `active.version` |
| 8 | 등록 PC / 현장 | DPI·창 전환·트레이·앱 시작·메모리·PC2 일반 계정 | 관찰과 실패·미실행을 기록 |

## 1. Release 다운로드와 FTP 전송

운영자 PC에서 태그 `company-pilot-20261203-1.1.2`와 후보 SHA `7087aba73c17f80d1d2df4cba2cb27c9961bdb01`을 대조한 뒤 아래 자산을 받습니다. [UE-DT Launcher 1.1.2 Release](https://github.com/YonghoKwon/UE-DT-LAUNCHER/releases/tag/company-pilot-20261203-1.1.2)

| 용도 | GitHub Release 자산 | 이번 서버 FTP |
|---|---|---|
| 배포 서버 갱신 | `ue-dt-server-rhel84.tar.gz` | 1개 |
| 서버 번들 전송 확인 | `ue-dt-server-rhel84.tar.gz.sha256` | 1개 |
| Windows 런처 자체 업데이트 ZIP | `ue-dt-launcher-1.1.2-windows-x64.zip` | 1개 |
| Windows 런처 메타데이터 | `ue-dt-launcher-1.1.2-windows-x64.release.json` | 1개 |
| Linux 런처 자체 업데이트 ZIP | `ue-dt-launcher-1.1.2-linux-x64.zip` | 1개 |
| Linux 런처 메타데이터 | `ue-dt-launcher-1.1.2-linux-x64.release.json` | 1개 |
| 신규 설치·직접 교체 | `launcher-win-x64.zip`, `launcher-win-x64-developer.zip`, `launcher-linux-x64.zip`와 각각의 `.sha256` | 필요할 때 해당 PC용만 받음 |
| 전체 무결성·빌드 정보·공급망 기록 | `SHA256SUMS.txt`, `BUILD-INFO.json`, `ue-dt-launcher-<V>.spdx.json` | 감사 또는 전체 자산 검증에 사용 |

FTP 클라이언트의 **바이너리** 모드로 여섯 파일 모두 `/home/<운영계정>/uedt-upload`에 원래 이름으로 올립니다. 회차별 하위 폴더를 만들지 않고 고정 폴더를 사용합니다. PC에서 여섯 파일의 해시 확인은 생략할 수 있습니다. 서버에서 번들 `.sha256`과 OS별 `release.json`의 ZIP 해시를 검증합니다.

**정상**은 여섯 전송 모두 완료입니다. 전송이 중단됐거나 같은 이름의 번들이 이미 있으면 FTP의 전송 이력과 대상 버전을 확인하고 승인된 같은 Release에서 전송을 완료한 뒤 SSH 단계로 이동합니다.

## 2. 서버 로그인과 런처 접수 폴더 준비

운영자 PC 터미널에서 아래 명령만 실행하고 SSH 비밀번호와 2차 인증을 입력합니다. 이후 서버 명령은 같은 SSH Bash에서 운영 계정으로 실행합니다. `dt-setup.sh`는 `sudo` 없이 실행하며 서비스 정지가 필요할 때는 설치 도구의 처리 또는 현장에서 승인한 정지 스크립트를 사용합니다. `kill` 사용은 금지합니다.

```bash
ssh '<운영계정>@<서버 주소>'
```

아래 운영 계정과 승인 해시를 채우고 붙여넣습니다. `step`은 작업마다 개인 로그를 만들고 화면에 한 줄을 표시합니다. `❌`이면 다음 단계로 진행하기 전에 로그를 확인합니다. 암호·승인을 받는 명령은 별도 한 줄로 실행합니다.

```bash
V='1.1.2'
operator='<운영계정>'
bundle_sha='<승인된 서버 번들 SHA-256>'
upload="$HOME/uedt-upload"
inbox='/dt/store/ftp-inbox'
stage="$HOME/uedt-bundle/release-$V"
setup="$stage/ue-dt-server-rhel84/dt-setup.sh"
setup_conf="$stage/ue-dt-server-rhel84/company-dt-setup.conf"
current='/dt/publish/dt-current'
unit='ue-dt-distribution.service'
server="$current/server-linux-x64/UeDtLauncher.DistributionServer"
server_conf='/dt/config/server.json'
logs="$HOME/uedt-update-logs/release-$V"
backup_dir= key_proof=
umask 077
step() (
    label=$1; shift
    log=$(mktemp "$logs/$label.XXXXXXXX.log") || { printf '❌ %s 로그 생성 실패\n' "$label"; return 1; }
    if "$@" >"$log" 2>&1; then printf '✅ %s · %s\n' "$label" "$log"
    else printf '❌ %s · %s\n' "$label" "$log"; return 1; fi
)
interactive_step() (
    set -o pipefail
    label=$1; shift
    log=$(mktemp "$logs/$label.XXXXXXXX.log") || { printf '❌ %s 로그 생성 실패\n' "$label"; return 1; }
    if "$@" 2>&1 | tee "$log"; then printf '✅ %s · %s\n' "$label" "$log"
    else printf '❌ %s · %s\n' "$label" "$log"; return 1; fi
)
if [[ $V =~ ^[0-9]+\.[0-9]+\.[0-9]+$ && $(id -u) != 0 && $(id -un) == "$operator" ]] && install -d -m 0700 -- "$logs" 2>/dev/null; then printf '✅ %s · %s\n' "$operator" "$logs"; else printf '❌ 버전, 비root 운영 계정 또는 로그 폴더를 확인하세요.\n'; fi
```

다음 블록은 두 OS의 ZIP과 메타데이터를 모두 확인하고 각각 접수 폴더로 복사합니다. ZIP의 이름을 유지하고 외부 메타데이터만 목적지에서 `release.json`으로 저장합니다.

```bash
copy_launcher_pairs() {
    local os base
    for os in windows-x64 linux-x64; do
        base="ue-dt-launcher-$V-$os"
        [[ -s "$upload/$base.zip" && -s "$upload/$base.release.json" && ! -e "$inbox/$base" && ! -L "$inbox/$base" ]] || { printf '전송본 누락 또는 기존 접수 폴더: %s\n' "$base"; return 1; }
    done
    for os in windows-x64 linux-x64; do
        base="ue-dt-launcher-$V-$os"
        mkdir -- "$inbox/$base" && cp -- "$upload/$base.zip" "$inbox/$base/$base.zip" && cp -- "$upload/$base.release.json" "$inbox/$base/release.json" || return 1
    done
}
step copy-launchers copy_launcher_pairs
```

**정상**은 `✅ copy-launchers`입니다. 파일 누락은 FTP 완료 기록과 파일명을 확인합니다. 목적지 폴더가 이미 있거나 복사가 중단됐으면 운영자가 어느 파일까지 도착했는지와 기존 접수 상태를 확인한 뒤 재개합니다. 접수 상태를 확인하기 전에는 기존 폴더를 덮어쓰지 않습니다.

## 3. 서버 현재 상태 확인

운영 서버의 같은 Bash에서 계정·UID, 설정 후보, 활성 symlink, 사용자 서비스를 한 번에 확인합니다. 가장 최근에 수정된 설정의 경로가 첫 후보로 표시됩니다. `dt-setup.conf`를 `/dt`에도 따로 보관하는 경우 첫 줄의 검색 경로 배열에 승인된 보관 폴더를 추가합니다.

```bash
conf_roots=("$HOME")
server_before() (
    set -o pipefail
    [[ $(id -un) == "$operator" && $(id -u) != 0 ]] || return 1
    id && readlink -- "$current" && systemctl --user is-active "$unit" || return 1
    find "${conf_roots[@]}" -xdev -type f \( -name dt-setup.conf -o -name company-dt-setup.conf \) -printf '%T@ %p\n' | sort -nr >"$logs/config-candidates.txt" || return 1
    cat -- "$logs/config-candidates.txt" && test -s "$logs/config-candidates.txt"
)
if step preflight server_before >"$logs/preflight-status.txt"; then conf=$(sed -n '1s/^[^ ]* //p' "$logs/config-candidates.txt"); printf '✅ %s · %s · active · 설정 후보 %s · %s\n' "$operator" "$(readlink -- "$current")" "$conf" "$logs/config-candidates.txt"; else cat "$logs/preflight-status.txt"; fi
```

**정상**은 `✅` 한 줄의 계정·활성 경로·설정 후보입니다. 후보가 여럿이면 로그의 최신 수정 시각을 직전 반영 기록과 대조합니다. 이전 실패 작업의 사본이 더 최근이면 마지막 성공 반영에 사용한 설정을 지정합니다. 설정을 찾지 못하거나 서비스가 비활성이면 기존 서버 구성을 확인한 뒤 계속합니다. [유지보수](maintenance.md)

## 4. 서버 갱신

### 4-1. 번들 검증과 설정 사본

운영 서버 Bash에서 `old_conf`에 3단계에서 확인한 절대 경로를 지정합니다. 홈·업로드 폴더와 두 전송 파일의 소유권 및 쓰기 권한을 확인합니다. 운영 계정 전용 버전 폴더의 번들 사본을 검증하고 그 사본을 풀어 내부 `SHA256SUMS`까지 확인합니다. 설정에 `operatorUser`가 없으면 새 사본에 운영 계정을 넣습니다. 같은 계정이 이미 있으면 설정 내용을 그대로 복사하고 `check`를 실행합니다.

```bash
old_conf="$HOME/uedt-bundle/release-1.1.1/ue-dt-server-rhel84/company-dt-setup.conf"
check_operator_path() {
    local path=$1 kind=$2 mode
    [[ ! -L $path && -O $path ]] &&
        { [[ $kind == directory && -d $path ]] || [[ $kind == file && -f $path ]]; } ||
        { printf '운영 계정 소유의 실제 %s 경로를 확인하세요 · %s\n' "$kind" "$path"; return 1; }
    mode=$(stat -c '%a' -- "$path") || return 1
    (( (8#$mode & 8#022) == 0 )) ||
        { printf '그룹·다른 계정의 쓰기 권한을 확인하세요 · %s\n' "$path"; return 1; }
}
prepare_bundle() {
    local name=ue-dt-server-rhel84.tar.gz archive sidecar snapshot received
    [[ -r $old_conf && $old_conf == /* ]] || { printf '직전 설정 파일을 확인하세요.\n'; return 1; }
    [[ $bundle_sha =~ ^[[:xdigit:]]{64}$ ]] || { printf '승인된 번들 해시를 확인하세요.\n'; return 1; }
    archive="$upload/$name"; sidecar="$archive.sha256"; snapshot="$stage/$name"
    check_operator_path "$HOME" directory &&
        check_operator_path "$upload" directory &&
        check_operator_path "$archive" file &&
        check_operator_path "$sidecar" file &&
        mkdir -p -- "$HOME/uedt-bundle" &&
        check_operator_path "$HOME/uedt-bundle" directory &&
        mkdir -m 0700 -- "$stage" &&
        cp --no-dereference -- "$archive" "$snapshot" &&
        check_operator_path "$snapshot" file &&
        cp --no-dereference -- "$sidecar" "$snapshot.sha256" &&
        check_operator_path "$snapshot.sha256" file || return 1
    received=$(cat -- "$snapshot.sha256") || return 1
    [[ ${received,,} == "${bundle_sha,,}  $name" ]] ||
        { printf '전송한 체크섬 파일과 승인 해시가 다릅니다.\n'; return 1; }
    (cd -- "$stage" && printf '%s  %s\n' "${bundle_sha,,}" "$name" | sha256sum --strict -c -) &&
    tar --no-same-owner -xzf "$snapshot" -C "$stage" &&
    (cd -- "$(dirname -- "$setup")" && sha256sum --strict --quiet -c SHA256SUMS) &&
    python3 - "$old_conf" "$setup_conf" "$operator" <<'PY' || return 1
import json
import sys
from pathlib import Path

source, destination, operator = sys.argv[1:]
original = Path(source).read_bytes()
config = json.loads(original)
if "operatorUser" not in config:
    config["operatorUser"] = operator
    original = json.dumps(config, indent=2).encode("utf-8")
elif config["operatorUser"] != operator:
    sys.exit("설정의 operatorUser와 현재 운영 계정이 다릅니다.")
with open(destination, "xb") as copy:
    copy.write(original)
PY
    "$setup" check --config "$setup_conf"
}
step prepare-bundle prepare_bundle
```

**정상**은 `✅ prepare-bundle`과 로그의 `PASS Bundle`, `/dt` 접근, 부팅 검사입니다. 이미 `~/uedt-bundle/release-<V>`가 있으면 실패합니다. 원인을 확인하고 반영 기록과 기존 폴더를 보존한 뒤 승인된 재시도 계획에 따라 진행합니다. `operatorUser` 오류라면 로그인과 새 설정 사본만 대조합니다.

### 4-2. 이전 경로 기록과 서명 키 백업

운영 서버 Bash에서 이전 활성 symlink를 `previous-release.txt`에 저장합니다. 암호화 백업은 `~/uedt-key-backup` 아래의 새 폴더에 생성합니다. 준비 명령은 암호를 묻지 않습니다.

```bash
backup_root="$HOME/uedt-key-backup"; backup_dir= key_proof=; prepare_backup() { systemctl --user is-active "$unit" && (set -o noclobber; readlink -- "$current" >"$stage/previous-release.txt") && install -d -m 0700 -- "$backup_root" && mktemp -d "$backup_root/release-$V.XXXXXXXX" >"$stage/key-backup-dir.txt"; }; if step prepare-backup prepare_backup; then backup_dir=$(cat -- "$stage/key-backup-dir.txt"); fi
```

**각 블록은 한 줄만 실행하고 암호 입력이 끝날 때까지 기다립니다.** 여러 줄을 한꺼번에 붙이면 다음 명령 줄이 암호 입력으로 들어갈 수 있습니다. 첫 명령의 백업 암호는 두 번, 다음 명령의 검증 암호는 한 번 입력합니다. 암호는 승인된 비밀 보관 경로에 별도로 저장합니다.

```bash
key_proof=; [[ -d $backup_dir ]] && interactive_step key-backup "$setup" key-backup --output "$backup_dir/signing.pem" --config "$setup_conf"
```

```bash
key_proof=; verify_key() { local proof status=0; local keys=("$backup_dir"/signing-*.pem); [[ -d $backup_dir && ${#keys[@]} == 1 && -f ${keys[0]} ]] || return 1; proof=$(mktemp "$logs/signing-proof.XXXXXXXX.log") || return 1; (set -o pipefail; "$setup" key-verify --backup "${keys[0]}" --config "$setup_conf" 2>&1 | tee "$proof") || status=$?; [[ $status == 0 ]] && grep -q '^PASS signing key proof' "$proof" && sha256sum -- "${keys[0]}"; }; if interactive_step key-verify verify_key; then key_proof="$stage/$backup_dir"; fi
```

**정상**은 `✅ prepare-backup`, `✅ key-backup`, `✅ key-verify`와 검증 로그의 `PASS signing key proof`입니다. 백업 폴더 생성, 암호 재입력, 백업 파일명이나 공개키 검증이 실패하면 이 단계에서 멈춥니다. 이전 경로 기록을 덮어쓰지 않고 키 백업만 다시 시도할 때는 새 백업 폴더를 할당합니다. [서명 키 백업과 복구](maintenance.md)

### 4-3. 갱신과 원복

운영 서버 Bash에서 다운타임을 알린 뒤 실행합니다. 갱신 중 서비스가 잠깐 중단됩니다. 같은 Bash에서 이 작업의 키 검증을 성공시킨 뒤 갱신합니다. 갱신을 다시 시도하면 `key-verify`를 다시 실행합니다. 새 SSH 세션이면 2단계의 변수 먼저 설정하고 `backup_dir=$(cat -- "$stage/key-backup-dir.txt")`로 이번 백업을 지정한 뒤 검증부터 다시 실행합니다.

```bash
update_server() { local previous now; [[ -n $backup_dir && $key_proof == "$stage/$backup_dir" ]] || { printf '이 Bash에서 이번 백업의 key-verify를 완료하세요.\n'; return 1; }; previous=$(cat -- "$stage/previous-release.txt") && [[ -n $previous && $(readlink -- "$current") == "$previous" ]] && "$setup" check --config "$setup_conf" && "$setup" update --config "$setup_conf" && "$setup" verify --config "$setup_conf" && systemctl --user is-active "$unit" && now=$(readlink -- "$current") && [[ -n $now && $now != "$previous" ]] && printf 'before=%s\nafter=%s\n' "$previous" "$now"; }; apply_server_update() { local status=0; step update-server update_server || status=$?; key_proof=; return "$status"; }; apply_server_update
```

**정상**은 `✅ update-server`입니다. `verify` 로그에서 서명 challenge와 서비스 확인을 확인할 수 있습니다. 인증 정보 없이 조회한 Catalog의 HTTP `401`은 정상입니다. 실패하면 아래 읽기 전용 명령으로 실제 활성 경로를 확인합니다. 이전 경로가 활성이고 서비스가 정상이라면 원인을 조치합니다. 새 게시본이 선택된 상태에서 원복이 승인됐으면 다음 한 줄을 실행합니다. 경로를 읽을 수 없거나 호환성 검사에 막히면 지원 ID, 이전 경로와 로그를 운영 책임자에게 전달합니다. [서버 유지보수](maintenance.md)

```bash
server_status() { readlink -- "$current" && systemctl --user is-active "$unit"; }; step server-status server_status
```

```bash
rollback_server() { local previous; previous=$(cat -- "$stage/previous-release.txt") && [[ -n $previous && $(readlink -- "$current") != "$previous" ]] && "$setup" rollback --config "$setup_conf" && "$setup" verify --config "$setup_conf" && systemctl --user is-active "$unit" && [[ $(readlink -- "$current") == "$previous" ]] && printf 'restored=%s\n' "$previous"; }; step rollback-server rollback_server
```

`✅ rollback-server`는 이전 서버 실행본과의 일치 확인입니다. 런처 추천과 PC 활성 버전은 별도로 확인합니다. 원복 호환 기간에는 `project-info set`과 실제 릴리스 아카이브 적용을 보류합니다.

## 5. 양 OS 게시와 등록 PC 권한

### 5-1. Windows 접수 승인

운영 서버 Bash에서 한 줄만 실행합니다. 표시된 Windows x64·1.1.2·파일 수를 확인하고 `y`를 입력합니다. Enter는 게시 승인만 취소합니다. 검증을 통과한 접수 작업과 비공개 사본은 `pending`으로 남으며 원래 FTP 폴더는 정리됐을 수 있습니다.

```bash
intake() { /dt/tools/uedt-intake.sh "$1" --accept --no-promote; }; interactive_step intake-windows intake "$inbox/ue-dt-launcher-$V-windows-x64"
```

**정상**은 `게시 완료`입니다. 취소 후 승인하려면 로그에서 **FTP 업로드 ID**를 찾아 아래 한 줄에 넣고 `y`로 승인합니다. 원래 폴더를 지정한 같은 접수 명령으로도 이어갈 수 있습니다.

```bash
ftp_upload_id='<로그의 FTP 업로드 ID>'; interactive_step resume-intake "$server" release accept --ftp-upload-id "$ftp_upload_id" --no-promote --config "$server_conf"
```

보류하는 동안에는 pending을 보존합니다. 접수를 폐기하기로 승인받으면 콘솔 **2 작업 상세**에서 **작업 ID**를 확인한 뒤 **4 거절**을 사용합니다. failed/rejected 상태에서 정리가 승인된 자료는 콘솔 **7 저장 공간·정리**에서 계획을 확인합니다. 일시 오류로 실패한 작업은 **5 실패 재시도**를 사용합니다. [접수와 게시](release.md#기본-ftp-반입과-게시) · [실패 접수 정리](maintenance.md#실패-접수-정리)

### 5-2. Linux 접수 승인

Windows 승인과 결과 확인을 마친 뒤 Linux 한 줄을 실행합니다. Linux x64·1.1.2·파일 수를 확인하고 `y`를 입력합니다.

```bash
interactive_step intake-linux intake "$inbox/ue-dt-launcher-$V-linux-x64"
```

**정상**은 `게시 완료`입니다. Enter로 게시 승인을 취소한 경우와 실패한 경우는 5-1의 작업 ID 확인과 재시도 절차를 따릅니다. 두 OS가 모두 게시된 뒤 승격합니다.

### 5-3. 두 OS 승격

운영 서버 Bash에서 운영 승인이 유효할 때 실행합니다. 각 OS의 `promotion inspect`가 반환한 `revision`을 읽어 사용합니다. 승격 뒤 다시 조회해서 `recommendedRelease`가 두 OS 모두 목표 버전인지 확인합니다. 한 줄이며 입력을 묻지 않습니다.

```bash
promote_launchers() { local os revision before after; local -a track; for os in windows-x64 linux-x64; do track=(--project-id ue-dt-launcher --environment prod --channel stable --platform "$os"); before=$("$server" promotion inspect "${track[@]}" --config "$server_conf") && printf 'before %s\n%s\n' "$os" "$before" && revision=$(python3 -c 'import json,sys; print(json.load(sys.stdin)["revision"])' <<<"$before") && "$server" promote "${track[@]}" --version "$V" --expected-revision "$revision" --reason "승인된 회사 런처 배포 $V" --config "$server_conf" && after=$("$server" promotion inspect "${track[@]}" --config "$server_conf") && printf 'after %s\n%s\n' "$os" "$after" && python3 -c 'import json,sys; s=json.load(sys.stdin); assert s["recommendedRelease"] == sys.argv[1], s["recommendedRelease"]' "ue-dt-launcher/prod/stable/$V/$os" <<<"$after" || return 1; done; }; step promote-launchers promote_launchers
```

**정상**은 `✅ promote-launchers`입니다. OS별 승격은 각각 적용됩니다. 중간 실패 시 로그의 `before`·`after`에서 어느 OS까지 반영됐는지 확인합니다. revision 충돌이 나면 운영 승인 범위와 두 트랙의 현재 권장판을 확인하고 다음 적용을 결정합니다. 같은 버전의 재승격은 현재 revision에서 변경 없이 성공합니다. [검증 후 승격](release.md#검증-후-승격)

### 5-4. 등록 PC별 권한 확인

운영 서버 Bash에서 등록 ID를 모르면 `step list-registered "$server" client list --json --config "$server_conf"`를 실행합니다. 로그의 `clientId`와 `addresses`를 등록 기록과 대조합니다. 아래 등록 ID를 PC1, PC2, Linux 순으로 바꿉니다. PC별로 모든 행을 확인해 폐기되지 않은 등록에 유효한 키가 하나 이상 있으며 그 정책에 `ue-dt-launcher:prod:stable` 전체 버전 권한이 있는지 확인합니다.

```bash
pc_ids=('<PC1 등록 ID>' '<PC2 등록 ID>' '<Linux 등록 ID>')
check_pc_grants() (
    pc_log=$(mktemp "$logs/grants.XXXXXXXX.log") || { printf '❌ 등록 PC 로그 생성 실패\n'; return 1; }
    if "$server" client list --json --config "$server_conf" >"$pc_log" 2>"$pc_log.err"; then
        python3 - "$pc_log" "${pc_ids[@]}" 2>>"$pc_log.err" <<'PY'
import json
import sys
from collections import defaultdict

log, *client_ids = sys.argv[1:]
with open(log) as source:
    rows_by_client = defaultdict(list)
    for row in json.load(source):
        rows_by_client[row["clientId"]].append(row)

def has_launcher_track(row):
    return any((grant["projectId"], grant["environment"], grant["channel"]) ==
               ("ue-dt-launcher", "prod", "stable") and grant["versions"] == []
               for grant in row["grants"])

def permitted(rows):
    return not any(row["clientRevoked"] for row in rows) and any(
        row["keyId"] and not row["keyRevoked"] and not row["expired"] and has_launcher_track(row)
        for row in rows)

results = [permitted(rows_by_client[client_id]) for client_id in client_ids]
print(" · ".join(("✅" if ok else "❌") + " " + client_id
                 for client_id, ok in zip(client_ids, results)) + " · " + log)
sys.exit(not all(results))
PY
        status=$?
        [[ $status == 0 || ! -s $pc_log.err ]] && return "$status"
    fi
    printf '❌ 등록 PC 조회 · %s.err\n' "$pc_log"; return 1
)
check_pc_grants
```

**정상**은 세 ID 모두 `✅`인 한 줄입니다. 키가 없거나 유효한 키가 모두 폐기·만료된 PC, 폐기된 PC, 권한이 누락된 PC는 `❌`입니다. 로그에서 등록 ID와 모든 키 상태를 확인합니다. 유효한 등록에 트랙만 빠졌다면 5-5를 수행합니다.

### 5-5. 누락 권한 추가

5-4가 모두 `✅`이면 Windows 단계로 이동합니다. 1.1.2에서 신규 PC 등록에는 런처 트랙이 기본 포함됩니다. 기존 등록 중 누락된 PC에 적용하려면 운영 승인 범위를 미리보기와 대조합니다.

```bash
step preview-launcher-track "$server" client add-launcher-track --dry-run --config "$server_conf"
```

미리보기 로그에 추가 대상이 있고 목록이 승인 범위와 일치하면 다음 한 줄을 실행하고 `y`를 입력합니다. 이미 트랙이 있는 PC는 건너뛰며 기존 버전 제한을 유지합니다. 대상이 없으면 적용 명령을 건너뜁니다.

```bash
interactive_step add-launcher-track "$server" client add-launcher-track --config "$server_conf"
```

개별 PC만 승인됐거나 기존 버전 제한의 수정이 필요하면 콘솔 13에서 해당 PC의 정책을 확인합니다. [PC 등록과 권한 관리](../enrollment.md#기존-pc에-런처-트랙-추가)

| 권한 | 대상 |
|---|---|
| `ue-dt-launcher:prod:stable` | 런처 자체를 받는 권한 |
| `m7at10-dt:prod:stable` | 예시 DT 앱을 내려받아 실행하는 권한 |

**정상**은 5-4 재조회에서 세 등록 ID의 `✅`입니다. `❌`가 남으면 로그의 변경 대상과 자격 상태를 대조합니다.

## 6. Windows PC 런처

### 경로 찾기

PC1과 PC2 각각의 실제 사용자로 일반 Windows PowerShell을 엽니다. 탐색기에서 런처 바로가기를 찾고 **경로로 복사**를 사용해 아래 `$Shortcut`을 바꿉니다. `$CheckLogDir`에는 사용자가 쓸 수 있는 폴더의 절대 경로를 지정합니다. PC2에서 C:를 사용할 수 없으면 E:를 지정합니다. `TargetPath`와 `--config`를 읽어서 현재 파일이 존재하는지 확인합니다.

```powershell
$Shortcut = '<바로가기 .lnk 절대 경로>'
$CheckLogDir = '<쓰기 가능한 점검 로그 폴더>'
function New-LauncherCheckLog($Name) {
    [IO.Directory]::CreateDirectory($CheckLogDir) | Out-Null
    $Path = Join-Path $CheckLogDir ($Name + '-' + [guid]::NewGuid().ToString('N') + '.log')
    New-Item -ItemType File -Path $Path -ErrorAction Stop | Out-Null
    $Path
}
$ShortcutLog = $null
$Launcher = $Config = $null
try {
    $ErrorActionPreference = 'Stop'
    $ShortcutLog = New-LauncherCheckLog 'shortcut'
    "Shortcut=$Shortcut" | Set-Content -LiteralPath $ShortcutLog -Encoding UTF8
    if (!(Test-Path -LiteralPath $Shortcut -PathType Leaf)) { throw '바로가기 파일을 확인하세요.' }
    $Link = (New-Object -ComObject WScript.Shell).CreateShortcut($Shortcut)
    $Arg = [regex]::Match($Link.Arguments, '(?:^|\s)--config(?:\s+|=)(?:"([^"]+)"|(\S+))')
    $ConfigPath = if ($Arg.Groups[1].Success) { $Arg.Groups[1].Value } else { $Arg.Groups[2].Value }
    "TargetPath=$($Link.TargetPath)`nConfig=$ConfigPath" | Add-Content -LiteralPath $ShortcutLog -Encoding UTF8
    if (!$Link.TargetPath -or !$ConfigPath -or !(Test-Path -LiteralPath $Link.TargetPath -PathType Leaf) -or !(Test-Path -LiteralPath $ConfigPath -PathType Leaf)) { throw 'TargetPath 또는 --config 파일을 확인하세요.' }
    $Launcher = $Link.TargetPath
    $Config = $ConfigPath
    "✅ TargetPath=$Launcher · --config=$Config · $ShortcutLog"
} catch {
    if ($ShortcutLog) { $_ | Out-String | Add-Content -LiteralPath $ShortcutLog -Encoding UTF8 -ErrorAction SilentlyContinue }
    "❌ $($_.Exception.Message) · $ShortcutLog"
}
```

**정상**은 두 파일의 경로가 표시되는 `✅`입니다. 바로가기가 없거나 상대 경로를 사용하면 탐색기에서 런처 폴더의 `*config*.json`을 검색하고 등록 기록에 있는 실제 설정의 절대 경로를 지정합니다. [Windows 시작과 바로가기](../clients/windows.md#시작과-바로가기)

### 자동 업데이트

1. PC1과 PC2 각각의 등록 사용자로 기존 바로가기를 엽니다. 알림 영역의 **새 버전 확인**을 선택합니다. 1.1.1은 런처 다운로드 상태 줄이 없으므로 아래 슬롯 확인 명령으로 `pending=1.1.2`가 생기는지 확인합니다. 기본 EXE를 직접 교체했던 PC에서는 준비 전까지 슬롯 파일이 없을 수 있습니다.
2. `pending=1.1.2`면 트레이에서 **완전 종료**한 뒤 같은 바로가기를 엽니다.
3. **설정 → 정보**와 트레이의 버전 줄에서 1.1.2를 확인합니다. 트레이에서 다시 **새 버전 확인**을 선택하고 표시되는 결과를 기록합니다. 아래 명령의 `active=1.1.2`와 온라인 진단을 확인한 뒤 8단계로 이동합니다.

**실패 시** 이전 버전 그대로이면 5-4의 권한과 5-3의 권장판을 먼저 확인합니다. 런처 폴더의 `logs`와 `launcher-update-state\general.json`을 보존하고 시각·지원 ID를 기록합니다. 같은 PowerShell에서 목표 `$V`를 설정하고 아래 블록으로 활성 슬롯을 확인합니다. 경로를 직접 찾았다면 `$Launcher`에 그 절대 경로를 먼저 설정합니다. 자동 업데이트를 다시 실행하더라도 파일과 슬롯을 임의로 삭제하지 않습니다.

```powershell
$V = '1.1.2'
$SlotLog = $null
$State = $null
try {
    $ErrorActionPreference = 'Stop'
    $SlotLog = New-LauncherCheckLog 'slot'
    "Goal=$V`nLauncher=$Launcher" | Set-Content -LiteralPath $SlotLog -Encoding UTF8
    if ($V -notmatch '^\d+\.\d+\.\d+$') { throw '목표 버전을 지정하세요.' }
    $StatePath = Join-Path (Split-Path -Parent $Launcher) 'launcher-update-state\general.json'
    "StatePath=$StatePath" | Add-Content -LiteralPath $SlotLog -Encoding UTF8
    $RawState = Get-Content -Raw -LiteralPath $StatePath
    $RawState | Add-Content -LiteralPath $SlotLog -Encoding UTF8
    $State = $RawState | ConvertFrom-Json
    if ($State.active.version -eq $V -and !$State.pending) { "✅ active=$($State.active.version) · $SlotLog" }
    elseif ($State.pending.version -eq $V) { "✅ pending=$V · 완전 종료 후 다시 시작 · $SlotLog" }
    else { "❌ active=$($State.active.version) · pending=$($State.pending.version) · $SlotLog" }
} catch {
    if ($SlotLog) { $_ | Out-String | Add-Content -LiteralPath $SlotLog -Encoding UTF8 -ErrorAction SilentlyContinue }
    "❌ $($_.Exception.Message) · $SlotLog"
}
```

`active.version`은 자체 업데이트 슬롯 버전입니다. 기본 EXE 파일은 이전 버전으로 남을 수 있습니다. 1.1.1 반영 때 PC1과 PC2 모두 자동 업데이트가 완료되지 않아 기본 EXE를 직접 교체했습니다. 당시 실행 중인 1.1.0은 결과를 표시하지 않았고 원인은 미확정입니다.

1.1.2에서 트레이의 새 버전 확인이 끝난 뒤 같은 PowerShell에서 아래 명령을 사용합니다. `$Config`는 실제 바로가기의 `--config` 경로입니다. 자동 적용의 통과 조건은 목표 빌드, `active` 슬롯의 1.1.2 및 최근 확인 결과 `up-to-date`입니다. 직접 교체했으면 아래 직접 교체 단계에서 검증한 EXE 해시를 이어서 사용할 수 있도록 같은 PowerShell로 돌아와 이 명령을 실행합니다. 기본 EXE의 목표 빌드와 해시, 온라인 점검을 확인합니다. 활성·대기 슬롯 없이 과거 자동 업데이트 실패만 남아 있어도 온라인 점검이 `healthy`이고 최근 확인이 `up-to-date`면 ✅이며, 실패 이력은 참고로 표시합니다. 이력이 없는 직접 교체는 `no-record`와 `not-checked/no-local-record`도 허용합니다. 서버 권장판은 5-3의 승격 로그에서 확인합니다.

```powershell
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

### 자동 업데이트 실패 시 직접 교체

다른 드라이브에서 실행하는 Windows portable 런처가 `protected-path`를 보고하면 실제 바로가기의 설정으로 `doctor --summary --config <설정> --format json`을 실행합니다. 진단을 지원하는 버전에서는 `launcherUpdate.pathFailure`의 항목과 오류 코드를 확인합니다. 런처 1.1.2는 선택 경로 항목에 명시된 빈 문자열을 보호 경로로 처리할 수 있습니다. 배포 목록·Manifest 공개 키 경로 및 사용자 지정 CA 경로가 실제로 비어 있고 기존 신뢰 키 설정으로 온라인 진단을 통과하는 경우, 설정 원본을 백업하고 해당 빈 항목을 생략하거나 `null`로 저장한 뒤 다시 시작합니다. 값이 있는 신뢰 키·CA 파일이나 설치 경로는 유지합니다.

실행 계정이 사용자 설정 또는 자격 증명 저장소에 접근할 수 없으면 관리자에게 실제 실행 계정의 허용된 저장 위치와 재등록 방식을 확인합니다. 런처 폴더의 쓰기 권한과 배포 서버 인증을 각각 확인한 뒤 자동 업데이트를 다시 실행합니다.

Windows 사용자가 **완전 종료**한 뒤, 승인된 같은 Release의 일반용 `launcher-win-x64.zip`과 `.sha256`을 받습니다. PC2처럼 E:만 쓸 수 있으면 ZIP과 `.sha256`을 접근 가능한 E: 경로에 받고, 아래 작업 폴더와 임시 디렉터리는 기존 EXE의 폴더 안에 둡니다. 입력을 바꾼 뒤 같은 PowerShell에서 실행합니다. Windows PowerShell 5.1 이상을 사용합니다. [구형 PowerShell 절차](../clients/windows.md#구형-powershell에서-zip-확인과-교체)

기본 EXE에 직접 `--build-info`를 호출하면 활성 슬롯으로 연결될 수 있습니다. 아래 명령은 교체 대상 파일을 별도 이름으로 복사해 그 사본에서 `--build-info`를 읽고 기본 EXE 자체 버전으로 백업 이름을 정합니다. **설정 → 정보**와 슬롯 상태의 버전은 자동 업데이트 결과 확인에 사용합니다.

```powershell
$V = '1.1.2'
$Launcher = '<런처 EXE 경로>'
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

복원 후 같은 바로가기로 시작해 **설정 → 정보**와 **연결 진단**을 확인합니다. 자동 업데이트 슬롯은 이 EXE 복원과 별개입니다. 이전 버전으로 돌아가지 않거나 다시 목표 버전이 준비되면 배포 운영자가 9단계의 권장판과 진단 로그를 확인합니다.

## 7. Linux 런처

Linux PC의 **설정 파일을 소유한 등록 계정**으로 로그인합니다. 다른 계정은 기존 등록 키를 읽을 수 없습니다. 현재 실행기나 시작 스크립트에서 `--config`를 확인합니다. 경로를 모르면 아래 검색 명령을 사용합니다. `/dt`가 별도 디스크이므로 `/`를 시작점으로 한 `find -xdev` 대신 `/dt/uedt`를 직접 지정합니다.

```bash
umask 077; linux_log=$(mktemp "$HOME/uedt-linux-paths.XXXXXXXX.log") && if find /dt/uedt -xdev -type f \( -name UeDtLauncher -o -name launcher.config.json \) -user "$(id -un)" -print >"$linux_log" 2>&1 && test -s "$linux_log"; then printf '✅ 경로 후보 · %s\n' "$linux_log"; else printf '❌ 경로 후보 확인 · %s\n' "$linux_log"; fi
```

**정상**은 로그의 설정 경로와 런처 경로입니다. 런처가 공용 설치본이면 실행기를 확인합니다. 둘 이상의 설정이 나오면 시작 스크립트의 `--config`와 대조합니다. 아래에서 계정과 경로, 버전을 채웁니다. `run --no-launch`는 DT 앱 설치·갱신을 진행할 수 있고 앱 시작은 생략합니다. 첫 호출이 런처 슬롯을 준비하고 다음 호출이 활성화합니다.

```bash
V='1.1.2'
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

## 8. 현장 확인 목록과 결과 기록

등록 PC의 실제 사용자로 아래 항목을 확인합니다. PC별 적용 방식(자동·직접), 변경 전후 버전, 시각, OS와 PC 등록 ID, 이슈 또는 지원 ID를 작업 기록에 남깁니다. [운영 인수](operational-acceptance.md)

- [ ] 1. Windows 디스플레이 배율 150%와 200%에서 텍스트·버튼과 설치 위치 창을 확인했다.
- [ ] 2. Alt+Tab 및 작업 표시줄 아이콘으로 런처 창으로 돌아올 수 있다.
- [ ] 3. 1.1.2 트레이에서 버전 줄, **런처 열기**, **새 버전 확인** 결과와 **완전 종료**를 확인했다. 온라인 doctor 로그를 남겼다.
- [ ] 4. m7at10-dt 1.0.0 설치본에서 권장 1.1.0을 **업데이트**했다. 완료 후 DT 앱이 자동 실행되지 않았고 **실행**을 누른 뒤 시작했다.
- [ ] 5. 작업 관리자에서 창 상태와 트레이 상태의 메모리(MB)를 같은 열로 기록했다. 열 이름과 측정 시각을 남겼다.
- [ ] 6. PC2의 실제 사용자가 관리자 권한 승인 없이 바로가기로 런처를 열고 설정·연결·필요한 작업을 확인했다.
- [ ] 7. **설치 위치 → 단순 폴더 선택**에서 승인된 시험 폴더를 사용해 오류가 화면에 표시되는지 확인했다. 기존 설치·설정과 실패한 작업의 정리 결과를 기록했다. 해당 PC에 시험 폴더가 없으면 미실행으로 적었다.
- [ ] 8. PowerShell의 6단계 `doctor` 결과와 로그에서 한국어가 정상적으로 표시됐다.

| 항목 | 2026-12-03 회사 1.1.1 기록 | 이번 버전 결과 |
|---|---|---|
| 1. 배율 | OK | |
| 2. 창 전환 | OK | |
| 3. 트레이 | 버전 표시 없음 | |
| 4. 설치 후 앱 시작 | 다음 반영 때 확인 | |
| 5. 메모리 | PC2 창 약 200 MB 이상 · 트레이 약 188 MB | |
| 6. PC2 일반 권한 | 사용자 현장 확인(12-03). 관리자 권한 없이 런처 실행 정상 | |
| 7. 설치 위치 오류와 작업 정리 | 이번 반영에서 확인 | |
| 8. PowerShell 한글 | 이번 반영에서 확인 | |

## 9. 실패 지점별 확인과 복구

| 증상 | 확인 명령 또는 조작 | 조치와 남길 기록 |
|---|---|---|
| 번들·런처 복사 실패 | 2단계 `step copy-launchers copy_launcher_pairs`의 기존 로그, 4-1의 해시 결과 | 승인 자산·전송 완료와 대상 폴더를 대조합니다. 실패 로그와 기존 파일 위치를 보존합니다. |
| 설정·키 오류 | 3단계 계정·설정 확인, 4-2 백업 검증 | 올바른 설정 사본과 같은 계정에서 키를 다시 검증합니다. 공개키 지문만 기록합니다. |
| 서버 갱신 실패 | 4-3의 `active`와 symlink 조회 | 반영 여부를 먼저 확인하고 승인된 경우 서버를 원복합니다. 이전/현재 경로, 종료 단계, `verify` 결과를 남깁니다. |
| 접수 실패·권장판 불일치 | 운영 서버 Bash에서 `step inspect-windows "$server" promotion inspect --project-id ue-dt-launcher --environment prod --channel stable --platform windows-x64 --config "$server_conf"` (Linux는 OS와 로그 이름 변경) | 접수 로그와 작업 ID, 최신 revision·권장판을 확인합니다. 이전 권장판으로 되돌릴 때는 기록한 이전 릴리스 ID와 최신 revision으로 [승격 절차](release.md#검증-후-승격)를 따릅니다. |
| 권장판은 새 버전, PC는 이전 버전 | 5-4의 PC 권한 한 줄과 6·7단계의 슬롯 상태 | 등록 자격과 계정을 확인합니다. Windows는 승인된 직접 교체로 복구한 뒤 버전과 연결을 기록합니다. Linux는 설정 소유자와 앱/런처 로그의 지원 ID를 남깁니다. |
| 직접 교체 후 실행·연결 실패 | 6단계의 같은 바로가기 및 **연결 진단** | 승인된 PC 복구로 이전 EXE를 복원합니다. 서버 권장판·활성 슬롯·PC 복구 결과를 함께 대조합니다. |

작업 종료 시 승인 태그·SHA, 적용 시각, OS별 권장판, PC별 결과와 원복 여부를 인계합니다. 암호·등록키·토큰을 기록에 붙이지 않습니다. [문제 해결 및 지원 정보](../troubleshooting.md)
