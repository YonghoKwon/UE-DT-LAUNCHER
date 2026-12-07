# 회사 업데이트 가이드

## 이 PC/서버 값

| 항목 | 입력과 확인 |
|---|---|
| 기준 → 목표 | `1.1.4` → `1.1.5` |
| 승인 Release · SHA-256 | 승인된 1.1.5 Release와 별도 승인 기록의 서버 번들 SHA-256을 준비합니다. Release의 `ue-dt-server-rhel84.tar.gz.sha256`과 대조합니다. |
| 서버 / 운영 계정 | `<비root 운영 계정>@<배포 서버>` |
| 서버 경로 | 활성 게시 링크·서버 JSON·저장소 HEAD. 경로를 모르면 [2단계 경로 찾기](#서버-경로-찾기)부터 실행합니다. |
| 대상 등록 | 폐기되지 않은 모든 등록 PC가 점검 대상입니다. |
| Windows PC1 / PC2 | 각 PC의 등록 사용자와 기존 바로가기를 사용합니다. 아래 Windows 값 블록을 채웁니다. 6단계 첫 블록에서 실제 EXE와 설정을 찾습니다. |
| Linux | 아래 Linux 값 블록을 채웁니다. `id -un`, `command -v UeDtLauncher`, 기존 시작 스크립트의 `--config` 또는 5단계 검색으로 현재 값을 확인합니다. |

서버 값 · 이 PC에 맞게 바꿀 값입니다. 새 SSH 세션마다 이 블록부터 실행합니다. 모르는 경로는 [서버 경로 찾기](#서버-경로-찾기)에서 확인합니다.

```bash
BASE='1.1.4'
V='1.1.5'
SHA='<승인된 서버 번들 SHA-256>'
SITE_UPLOAD="$HOME/uedt-upload"
SITE_ACTIVE='<활성 게시 링크의 절대 경로>'
SITE_CONFIG='<서버 JSON의 절대 경로>'
SITE_HEAD=''
SITE_PREVIOUS_CONFIG=''
```

Windows 값 · PC1과 PC2 각각의 6단계에서 등록 사용자의 PowerShell에 붙여 넣습니다. 후보가 여러 개면 바로가기의 **경로로 복사** 값을 `$Shortcut`에 넣습니다. `$CheckLogDir`에는 그 계정이 쓸 수 있는 기존 폴더를 지정합니다. `$ExpectedLaunchDir`은 경로를 아직 모르면 빈 값으로 둡니다.

```powershell
$V = '1.1.5'
$Shortcut = ''
$ExpectedLaunchDir = ''
$Zip = '<launcher-win-x64.zip 절대 경로>'
$CheckLogDir = (Get-Location).ProviderPath
```

Linux 값 · 5단계에서 등록 사용자로 로그인한 뒤 같은 Bash에 붙여 넣습니다.

```bash
V='1.1.5'
linux_user='<Linux 등록 계정>'
linux_root="$HOME/uedt"
launcher="$linux_root/launcher/UeDtLauncher"
client_conf="$linux_root/pc/launcher.config.json"
```

| 순서 | 실행 위치와 예상 소요 시간 |
|---|---|
| 1. 파일 반입 | 운영자 PC → FTP · 약 5~30분 |
| 2~4. 반영 전 확인 → 반영 → 반영 후 확인 | 배포 서버의 같은 SSH Bash · 확인 각 1~5분, 반영 5~30분 |
| 5. Linux | 등록 사용자의 같은 Bash · 약 2~15분 |
| 6. PC1 → PC2 | 각 PC의 등록 사용자 PowerShell · PC마다 약 2~15분 |
| 7. 현장 확인 | 해당 PC와 운영 콘솔 · 약 5~20분과 DT 파일 다운로드 시간 |
| 8. 점검 로그 정리 | 서버 운영 계정의 Bash · 약 1분 |
| 원복 | 승인 후 서버 Bash와 해당 PC의 PowerShell · 약 5~15분 |

시간은 예상치입니다. 큰 번들을 확인하거나 DT 파일을 받는 작업은 오래 걸려도 멈춘 것이 아닐 수 있습니다. 진행률, 파일 수·바이트 및 단계 로그를 확인합니다. `✅`이면 다음 단계로 진행하고 `❌`이면 표시된 로그에서 원인을 확인합니다.

```mermaid
flowchart LR
    A[FTP 전송] --> B[반영 전 확인]
    B --> C[운영자 승인 및 키 백업]
    C --> D[서버 반영 후 확인]
    D --> E[Linux]
    E --> F[PC1]
    F --> G[PC2]
    G --> H[현장 확인]
    H --> L[점검 로그 정리]
    D -. 원복 승인 .-> R[서버 원복]
    H -. 원복 승인 .-> R
```

## 1. 받을 파일과 FTP 전송

배포 담당자가 승인된 Release에서 여섯 파일을 받아 서버의 `SITE_UPLOAD`에 동일한 이름으로 바이너리 모드로 전송합니다.

| 파일 | 용도 |
|---|---|
| `ue-dt-server-rhel84.tar.gz` | 서버와 한 줄 반영 도구 |
| `ue-dt-server-rhel84.tar.gz.sha256` | 서버 번들 전송 검증 |
| `ue-dt-launcher-1.1.5-windows-x64.zip` | Windows 런처 자동 갱신 |
| `ue-dt-launcher-1.1.5-windows-x64.release.json` | Windows 접수 메타데이터 |
| `ue-dt-launcher-1.1.5-linux-x64.zip` | Linux 런처 자동 갱신 |
| `ue-dt-launcher-1.1.5-linux-x64.release.json` | Linux 접수 메타데이터 |

✅ 여섯 파일 전송 완료 · FTP 전송 이력. ❌ 전송 실패 · FTP 전송 이력과 대상 경로를 확인합니다.

## 2. 서버 반영 전 상태 확인

운영자 PC 터미널에서 아래 한 줄로 접속하고 터미널에서 인증합니다. 이후 서버 블록은 같은 SSH Bash에서 비root 운영 계정으로 실행합니다.

```bash
ssh '<비root 운영 계정>@<배포 서버>'
```

로그인 뒤 운영 계정의 Bash가 열렸는지 확인합니다. 실패하면 SSH 화면의 계정과 인증 메시지를 확인합니다.

### 서버 경로 찾기

현재 경로를 모를 때만 운영 계정의 SSH Bash에서 실행합니다. dt-setup 설치에서는 보통 `/dt`로 바로 찾습니다. 설치 상위 경로가 다르면 아래 `SITE_SEARCH_ROOT`만 먼저 바꿉니다. 활성 링크·서버 JSON·저장소 HEAD를 모두 확인해 같은 설치의 값이 로그에 출력됐는지 봅니다. 승인된 수동 배치는 서비스 관리자의 기동 명령과 `--config`에서 서버 JSON을 확인합니다.

```bash
SITE_SEARCH_ROOT=/dt
find_server_paths() (
    umask 077
    log_dir="$HOME/uedt-update-logs/checks"
    log=$(mkdir -p -- "$log_dir" 2>/dev/null &&
        [[ -O $HOME/uedt-update-logs && ! -L $HOME/uedt-update-logs && -O $log_dir && ! -L $log_dir ]] &&
        mktemp "$log_dir/uedt-server-paths.XXXXXXXX.log" 2>/dev/null) || {
        printf '❌ 서버 경로 · 로그 생성 실패\n'; exit 1;
    }
    find -H "$SITE_SEARCH_ROOT" -maxdepth 5 -type l -name dt-current -print0 2>>"$log" |
        while IFS= read -r -d '' active; do
            [[ $(basename -- "$(dirname -- "$active")") == publish ]] || continue
            root=$(dirname -- "$(dirname -- "$active")")
            config="$root/config/server.json"
            [[ -x $active/server-linux-x64/UeDtLauncher.DistributionServer &&
               -x $active/linux-x64/UeDtLauncher && -f $config && -r $config ]] || continue
            head=$(python3 -c 'import json,os,sys; root=json.load(open(sys.argv[1], encoding="utf-8"))["root"]; print(os.path.join(root,"authority","HEAD")) if os.path.isabs(root) else sys.exit("서버 JSON의 root는 절대 경로여야 합니다.")' "$config" 2>>"$log") || continue
            [[ -f $head && -r $head ]] || continue
            printf 'SITE_ACTIVE=%q\nSITE_CONFIG=%q\nSITE_HEAD=%q\n\n' "$active" "$config" "$head"
        done >>"$log"
    case $(grep -c '^SITE_ACTIVE=' "$log") in
        1) printf '✅ 서버 경로 세 가지 확인 · %s\n' "$log" ;;
        0) printf '❌ 서버 경로 · 활성 게시본·서버 JSON·HEAD를 한 세트로 찾지 못함 · %s\n' "$log"; exit 1 ;;
        *) printf '❌ 서버 경로 · 여러 설치 후보가 있음 · %s\n' "$log"; exit 1 ;;
    esac
)
find_server_paths
```

`✅`이면 로그의 세 값을 상단 서버 값 블록에 옮깁니다. 후보가 여러 개면 사용자 서비스의 `systemctl --user status ue-dt-distribution.service`와 설치 인계서에서 활성 설치를 대조합니다. 권한 또는 저장소 오류는 로그를 확인합니다.

같은 Bash에서 서버 값 블록을 실행한 뒤 아래 사전 점검을 붙여 넣습니다. 후보 번들의 승인 해시와 내부 해시를 검증하고, 빠진 값과 경로를 점검한 뒤 기준 버전을 확인합니다. 점검 중 SITE_HEAD가 비어 있으면 서버 설정에서 계산합니다. 등록 상태와 런처 권한 표는 표시된 로그에서 확인합니다. 오래 접속하지 않았거나 기록이 없는 ID는 관리자에게 전달합니다. 기본 대상은 폐기되지 않은 등록 PC 전체입니다. 일부 PC만 검사하려면 PC_IDS에 ID를 공백이나 쉼표로 구분해 넣습니다.

```bash
prepare_rollout_check() (
    set -o pipefail
    umask 077
    name=ue-dt-server-rhel84.tar.gz
    home=$(cd -P -- "$HOME" && pwd -P) || return 1
    safe_check_home() {
        local mode
        [[ -d $home && -O $home && ! -L $home && $(realpath -e -- "$home") == "$home" ]] &&
            mode=$(stat -c %a -- "$home") && (( (8#$mode & 022) == 0 ))
    }
    if ! safe_check_home; then
        printf '❌ 서버 점검 · 운영자 홈 소유권과 쓰기 권한을 확인하세요.\n'
        return 1
    fi
    work=$(mktemp -d "$home/uedt-check.XXXXXXXX") || { printf '❌ 서버 점검 작업 폴더 생성 실패\n'; return 1; }
    log=$(mktemp "$home/uedt-check-log.XXXXXXXX.log") || { printf '❌ 서버 점검 로그 생성 실패 · %s\n' "$work"; return 1; }
    identity=$(stat -c '%d:%i' -- "$work") || { printf '❌ 점검 작업 폴더 확인 실패 · %s\n' "$work"; return 1; }
    bundle="$work/ue-dt-server-rhel84"
    server="$bundle/server-linux-x64/UeDtLauncher.DistributionServer"
    if ! ( [[ $SHA =~ ^[0-9a-fA-F]{64}$ && -d $SITE_UPLOAD && -O $SITE_UPLOAD && ! -L $SITE_UPLOAD &&
              -f $SITE_UPLOAD/$name && -O $SITE_UPLOAD/$name && ! -L $SITE_UPLOAD/$name ]] &&
           cp --no-dereference -- "$SITE_UPLOAD/$name" "$work/$name" &&
           cd -- "$work" && [[ -f $name && ! -L $name ]] &&
           printf '%s  %s\n' "${SHA,,}" "$name" | sha256sum --strict --check --quiet &&
           tar --no-same-owner -xzf "$name" &&
           cd -- ue-dt-server-rhel84 && sha256sum --strict --check --quiet SHA256SUMS ) >"$log" 2>&1; then
        printf '❌ 점검 도구 검증 · 작업 폴더 %s · 로그 %s\n' "$work" "$log"
        return 1
    fi

    clients=()
    if [[ -n ${PC_IDS-} ]]; then clients=(--clients "$PC_IDS"); fi
    if ! ( source "$bundle/tools/uedt-check-env" &&
           "$server" overview --rollout-check --expect "$BASE" --active "$SITE_ACTIVE" --config "$SITE_CONFIG" "${clients[@]}" &&
           roster=$(mktemp "$home/uedt-client-report.XXXXXXXX.log") &&
           printf '등록 상태 로그 · %s\n' "$roster" &&
           { "$server" client list --config "$SITE_CONFIG" && "$server" client stale --config "$SITE_CONFIG"; } >"$roster" 2>&1 ) 2>&1 | tee -a "$log"; then
        printf '❌ 서버 사전 점검 · 작업 폴더 %s · 로그 %s\n' "$work" "$log"
        return 1
    fi

    if ! safe_check_home ||
       [[ $work != "$home"/uedt-check.???????? || ! -d $work || ! -O $work || -L $work ||
          $(realpath -e -- "$work") != "$work" || $(stat -c '%d:%i' -- "$work") != "$identity" ]] ||
       ! rm -rf --one-file-system -- "$work"; then
        printf '❌ 작업 폴더 정리 · 작업 폴더 %s · 로그 %s\n' "$work" "$log"
        return 1
    fi
    rm -f -- "$log" || { printf '❌ 점검 로그 정리 · %s\n' "$log"; return 1; }
)
prepare_rollout_check
```

성공하면 이번에 만든 점검 폴더를 정리합니다. 실패하면 폴더와 로그 경로를 표시합니다. 로그에서 환경 값, 서버 버전, 양 OS 권장판, 등록 권한을 확인한 뒤 사전 점검을 다시 실행합니다.

## 서버 한 줄 반영

3단계입니다.

다운타임을 알리고 2단계를 실행한 같은 Bash에서 아래 한 줄만 따로 실행합니다. 미리보기에 서버 전환, Windows·Linux 런처 접수·승격, 등록 PC의 런처 권한이 표시됩니다. 대상이 맞으면 `y`를 입력합니다. 이어서 서명 키 백업 암호를 두 번, 같은 암호로 백업 검증을 한 번 입력합니다. 도구가 운영자 홈의 작업 폴더 권한을 먼저 정리합니다. 승인 후 업로드 폴더와 여섯 파일에서 그룹·기타 쓰기 권한을 제거합니다. 링크나 다른 소유자 때문에 멈추면 화면의 경로와 확인·보관 명령을 따라 조치한 뒤 같은 한 줄로 재개합니다.

```bash
( SHA=${SHA,,}; umask 077; work=$(mktemp -d /tmp/uedt-site.XXXXXXXX) || exit 1; name=ue-dt-server-rhel84.tar.gz; upload="$SITE_UPLOAD"; previous_args=(); if [[ -n $SITE_PREVIOUS_CONFIG ]]; then previous_args=(--previous-config "$SITE_PREVIOUS_CONFIG"); fi; log="$work/bootstrap.log"; if ( [[ -d $upload && -O $upload && ! -L $upload ]] && cd -- "$upload" && [[ -f $name && -O $name && ! -L $name && $SHA =~ ^[0-9a-f]{64}$ ]] && cp --no-dereference -- "$name" "$work/$name" && [[ -f $work/$name && ! -L $work/$name ]] && cd -- "$work" && printf '%s  %s\n' "$SHA" "$name" | sha256sum --strict -c - && tar -xOzf "$name" ue-dt-server-rhel84/update-site.py > update-site.py && test -s update-site.py ) >"$log" 2>&1; then trap 'rm -f -- "$work/$name" "$work/update-site.py" "$log"; rmdir -- "$work"' EXIT; PYTHONIOENCODING=utf-8 python3 "$work/update-site.py" apply --version "$V" --sha256 "$SHA" --archive "$work/$name" "${previous_args[@]}"; else rm -f -- "$work/$name" "$work/update-site.py"; printf '❌ 반영 도구 준비 · 운영자 소유의 실제 경로와 승인 해시를 확인하세요. · ls -ld -- %q %q · %s\n' "$upload" "$upload/$name" "$log" >&2; exit 1; fi )
```

**정상** · `✅ 반영 결과`, 양 OS 권장판 `1.1.5`, 등록 PC의 런처 권한이 나옵니다. **실패 시** · 표시된 단계 로그를 확인하고 원인을 정리한 뒤 같은 한 줄로 재개합니다. 갱신이 남아 있으면 이번 실행에서 백업을 검증합니다. `~/uedt-update-logs/release-1.1.5`, `~/uedt-bundle/release-1.1.5`, 암호화 키 백업을 보존합니다. 결과 화면의 **키 백업 파일** 경로를 기록하고 그 파일을 서버 밖 승인된 저장소에도 보관합니다.

직전 설정 후보가 없거나 여러 개면 실제 직전 설정을 확인하고 상단 값의 `SITE_PREVIOUS_CONFIG`에 실제 절대 경로를 지정하고 다시 실행합니다. 지정한 파일도 활성 게시본과 같은 번들의 매니페스트 및 실제 설치 설정에 맞아야 합니다.

## 4. 서버 반영 후 상태 확인

2단계 값을 점검한 같은 서버 Bash에서 실행합니다.

```bash
"$SITE_ACTIVE/server-linux-x64/UeDtLauncher.DistributionServer" overview --rollout-check --expect "$V" --active "$SITE_ACTIVE" --config "$SITE_CONFIG"
```

**정상** · `✅ 반영 점검`. **실패 시** · `overview` 로그의 서버 버전, 두 권장판과 등록 PC 권한을 반영 단계 로그와 대조합니다. 서비스 원복이 승인되면 [서버 원복](#서버-원복)을 실행합니다.

## 5. Linux 런처

Linux PC의 **설정 파일을 소유한 등록 계정**으로 로그인합니다. 다른 계정은 기존 등록 키를 읽을 수 없습니다. 현재 실행기나 시작 스크립트에서 `--config`를 확인합니다. 상단의 Linux 값 블록을 먼저 실행합니다. 경로를 모르면 같은 Bash에서 아래 명령으로 접근 가능한 후보를 찾습니다.

```bash
find_linux_paths() (
    umask 077
    log=$(mktemp "$HOME/uedt-linux-paths.XXXXXXXX.log" 2>/dev/null) || {
        printf '❌ Linux 경로 · 로그 생성 실패\n'; exit 1;
    }
    find "$linux_root" -xdev -type f \
        \( -name UeDtLauncher -executable -printf '런처 %p\n' -o \
           -name launcher.config.json -readable -printf '설정 %p\n' \) >"$log" 2>/dev/null || :
    missing=()
    grep -q '^런처 ' "$log" || missing+=('런처')
    grep -q '^설정 ' "$log" || missing+=('설정')
    if ((${#missing[@]} == 0)); then
        printf '✅ Linux 런처·설정 경로 후보 · %s\n' "$log"
    else
        printf '❌ Linux 경로 누락 · %s · %s\n' "${missing[*]}" "$log"
        exit 1
    fi
)
find_linux_paths
```

`✅`이면 로그에서 두 경로를 확인합니다. `❌`에는 찾지 못한 종류가 표시됩니다. 공용 런처는 시작 스크립트의 실행 경로를 확인하고, 검색 루트가 다르면 실제 경로를 직접 지정합니다. 둘 이상의 설정이 나오면 시작 스크립트의 `--config`와 대조합니다. 상단 값을 확인한 뒤 같은 Bash에서 아래 전제 조건부터 점검합니다. `✅`일 때만 다음 명령을 실행합니다.

```bash
linux_first_status=1
if [[ $(id -un) == "$linux_user" && -f $client_conf && -O $client_conf && -r $client_conf && -x $launcher ]]; then
    printf '✅ Linux 실행 준비 · 등록 계정과 설정 확인\n'
else
    printf '❌ Linux 실행 준비 · 등록 계정, 설정 소유자 또는 실행 경로를 확인하세요.\n'
fi
```

`run --no-launch`는 런처와 DT 앱을 갱신할 수 있으며 DT 앱 시작은 생략합니다. 각 실행은 같은 터미널에서 한 줄만 붙여 넣습니다. 별도 파일 목록과 승인 질문이 나오면 화면의 내용을 확인하고 계속할 때만 `y`를 입력합니다.

```bash
TMPDIR=/tmp "$launcher" run --no-launch --config "$client_conf"
```

명령이 끝나면 다른 명령을 입력하기 전에 바로 아래 블록으로 결과를 확인합니다. 첫 실행은 새 런처 슬롯을 준비할 수 있습니다.

```bash
linux_first_status=$?
if ((linux_first_status == 0)); then
    printf '✅ Linux 첫 실행 · 다음 실행에서 슬롯 확인\n'
else
    printf '❌ Linux 첫 실행 · 종료 코드 %s · 터미널 출력과 런처 로그 확인\n' "$linux_first_status"
fi
```

첫 실행이 성공했을 때만, 같은 Bash에서 두 번째 실행을 아래 한 줄로 시작합니다. 슬롯이 준비됐다면 다음 시작에서 적용합니다. 두 번째 실행에서도 파일 목록과 승인 질문을 화면에서 확인합니다.

```bash
TMPDIR=/tmp "$launcher" run --no-launch --config "$client_conf"
```

두 번째 실행이 끝나면 다른 명령을 입력하기 전에 바로 아래 블록으로 결과를 판정합니다. 두 실행의 종료 코드와 활성 슬롯·온라인 진단을 확인합니다. 실행 중 메시지는 터미널에 표시되고, 이 블록의 상세 판정은 로그에 저장됩니다.

```bash
linux_second_status=$?
update_state="$(dirname -- "$launcher")/launcher-update-state/general.json"
linux_update_check() {
    local slot_hash candidate build
    if [[ ${linux_first_status:-1} != 0 || $linux_second_status != 0 ]]; then
        printf '런처 실행 결과 · 첫 번째 %s · 두 번째 %s\n' "${linux_first_status:-미실행}" "$linux_second_status"
        return 1
    fi
    slot_hash=$(python3 -c 'import json,re,sys; s=json.load(open(sys.argv[1])); a=s.get("active") or {}; h=a.get("manifestHash") or ""; assert a.get("version") == sys.argv[2] and not s.get("pending") and not s.get("trial") and re.fullmatch("[0-9a-f]{64}", h), s; print(h)' "$update_state" "$V") &&
    candidate="$(dirname -- "$launcher")/launcher-versions/$V-$slot_hash/UeDtLauncher" &&
    build=$(TMPDIR=/tmp "$candidate" --build-info) && printf '%s\n' "$build" &&
    printf '%s\n' "$build" | python3 -c 'import json,sys; b=json.load(sys.stdin); sys.exit(0 if b["version"].split("+",1)[0] == sys.argv[1] and b["platform"] == "linux-x64" and b["edition"] == "General" else "활성 슬롯 빌드 불일치")' "$V" &&
    TMPDIR=/tmp "$candidate" doctor --online --config "$client_conf" --format text
}
umask 077
if linux_log=$(mktemp "$HOME/uedt-linux-update.XXXXXXXX.log" 2>/dev/null); then
    if linux_update_check >"$linux_log" 2>&1; then printf '✅ active=%s · doctor · %s\n' "$V" "$linux_log"; else printf '❌ Linux 런처 · %s\n' "$linux_log"; fi
else printf '❌ 사용자 홈에 로그를 생성할 수 없습니다.\n'; fi
```

**정상**은 `✅ active=<V>`입니다. 기본 EXE의 빌드 정보는 직전 버전일 수 있습니다. `pending`이 남거나 등록키 오류가 발생하면 로그인 계정, 설정 파일 소유자, 등록 권한, 로그의 지원 ID 순으로 확인합니다. [Linux 설치와 실행](../clients/linux.md#설치와-실행)

## 6. Windows PC1 → PC2

PC1과 PC2에서 기존 런처의 실제 사용자로 일반 Windows PowerShell을 엽니다. PC1에서 완료한 뒤 PC2에서 반복합니다. 각 PC에서 맨 위 Windows 값 블록을 먼저 실행합니다. 현재 사용자와 공용 바탕 화면 및 시작 메뉴의 일반 런처 바로가기를 아래 첫 블록으로 확인합니다. 등록 설정이 여러 개이면 `$Shortcut`에 실제 바로가기의 절대 경로를 넣고 다시 실행합니다. 자동 업데이트, 상세 진단, 직접 교체 및 복원은 아래 첫 블록을 성공시킨 같은 PowerShell에서 실행합니다.

```powershell
function New-LauncherCheckLog($Name) {
    Join-Path $CheckLogDir ($Name + '-' + [guid]::NewGuid().ToString('N') + '.log') -ErrorAction Stop
}
function Read-LauncherSlotState {
    if (!$Launcher) { throw '6단계에서 실제 바로가기를 확인하세요.' }
    $Path = Join-Path (Split-Path -Parent $Launcher) 'launcher-update-state\general.json'
    if (!(Test-Path -LiteralPath $Path -ErrorAction Stop)) { return }
    $Raw = Get-Content -Raw -LiteralPath $Path -Encoding utf8 -ErrorAction Stop
    $State = $Raw | ConvertFrom-Json -ErrorAction Stop
    if ($Raw -notmatch '^\s*\{' -or $State.schema -ne 1) { throw "슬롯 상태 파일 형식 확인 필요 · $Path" }
    foreach ($Slot in @($State.active,$State.pending,$State.trial)) {
        if ($null -ne $Slot -and ($Slot.version -notmatch '^\d+\.\d+\.\d+$' -or $Slot.manifestHash -notmatch '^[0-9a-f]{64}$')) { throw "슬롯 버전 또는 해시 확인 필요 · $Path" }
    }
    $State
}
function Write-LauncherCheckFailure($Failure, $Log) {
    if ($Log) { $Failure | Out-String | Add-Content -LiteralPath $Log -Encoding utf8 -ErrorAction SilentlyContinue }
    $Message = ($Failure.Exception.Message -split '[\r\n]+')[0]
    if ($Log) { "❌ $Message · $Log" } else { "❌ $Message" }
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
    if ($ExpectedLaunchDir) {
        $ExpectedPath = [IO.Path]::GetFullPath($ExpectedLaunchDir).TrimEnd('\')
        $ShortcutPath = [IO.Path]::GetFullPath((Split-Path -Parent $Launcher)).TrimEnd('\')
        if ($ExpectedPath -ne $ShortcutPath) { throw '바로가기의 실제 런처 폴더와 입력한 폴더가 다릅니다.' }
    }
    if (!(Test-Path -LiteralPath $CheckLogDir -PathType Container)) { throw '로그 작업 폴더를 확인하세요.' }
    $PathLog = New-LauncherCheckLog 'paths'
    "실행 계정=$([Security.Principal.WindowsIdentity]::GetCurrent().Name)`nEXE=$Launcher`n설정=$Config`n바로가기=$LinkPath" | Set-Content -LiteralPath $PathLog -Encoding utf8 -ErrorAction Stop
    "✅ 런처 경로 확인 · $PathLog"
} catch { $Launcher = $Config = $LinkPath = $null; Write-LauncherCheckFailure $_ }
```

**정상** · `✅ 런처 경로 확인`과 EXE·설정 경로를 적은 로그. **실패 시** · 탐색기에서 실제 바로가기를 찾아 **경로로 복사**하고 `$Shortcut`을 채웁니다. 로그 폴더에 오류가 나면 지정한 로그 작업 폴더의 쓰기 권한을 확인합니다.

### 자동 업데이트

PC1과 PC2에서는 기존 바로가기를 열고 트레이의 **새 버전 확인**을 선택합니다. 상태 블록에 pending=1.1.5가 표시되면 **완전 종료**한 뒤 같은 바로가기를 다시 열고 상태 블록을 반복합니다. active=1.1.5를 확인하고 활성 런처에서 **새 버전 확인**을 실행합니다. 기본 EXE는 기존 버전으로 남을 수 있습니다.

```powershell
$SlotLog = $null
try {
    if (!$Launcher) { throw '6단계에서 실제 바로가기를 확인하세요.' }
    $StatePath = Join-Path (Split-Path -Parent $Launcher) 'launcher-update-state\general.json'
    $SlotLog = New-LauncherCheckLog "slots"
    $State = Read-LauncherSlotState
    "상태 파일=$StatePath" | Set-Content -LiteralPath $SlotLog -Encoding utf8 -ErrorAction Stop
    ConvertTo-Json -InputObject $State -Depth 10 | Add-Content -LiteralPath $SlotLog -Encoding utf8 -ErrorAction Stop
    if ($State.active.version -eq $V -and !$State.pending -and !$State.trial) {
        $SlotExe = Join-Path (Split-Path -Parent $Launcher) "launcher-versions\$V-$($State.active.manifestHash)\UeDtLauncher.exe"
        if (!(Test-Path -LiteralPath $SlotExe -PathType Leaf -ErrorAction Stop)) { throw "활성 슬롯 EXE를 찾을 수 없습니다. $SlotExe" }
        "✅ active=$V · $SlotLog"
    } elseif ($State.pending.version -eq $V) { "✅ pending=$V · 다시 열어 적용 · $SlotLog" } else { "❌ 자동 업데이트 상태 확인 · $SlotLog" }
} catch { Write-LauncherCheckFailure $_ $SlotLog }
```

**정상** · `✅ active=1.1.5`.

### 서버형 PC의 폴더 권한 점검과 조치

서버형 PC에서는 Administrators가 런처 폴더를 소유하고, 실제 실행 계정은 수정, Users는 읽기·실행 권한을 사용합니다. 드라이브 최상위에서 물려받은 Users의 파일·폴더 만들기 권한도 업데이트를 차단할 수 있습니다. PowerShell 5.1에서 실제 실행 계정으로 다음 블록을 실행합니다.

```powershell
$AclLog = $null
try {
    $AclLog = New-LauncherCheckLog 'update-folder'
    if (!(Test-Path -LiteralPath $Launcher -PathType Leaf)) { throw '런처 경로를 확인하세요.' }
    $Root = Split-Path -Parent $Launcher
    $Account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    "실행 계정=$Account" | Set-Content -LiteralPath $AclLog -Encoding utf8 -ErrorAction Stop
    foreach ($Path in @($Root, (Join-Path $Root 'launcher-versions'), (Join-Path $Root 'launcher-update-state'))) {
        if (Test-Path -LiteralPath $Path -PathType Container) {
            Get-Acl -LiteralPath $Path -ErrorAction Stop | Format-List Path,Owner,AreAccessRulesProtected,AccessToString |
                Out-File -LiteralPath $AclLog -Append -Encoding utf8 -ErrorAction Stop
        } else {
            "생성 전: $Path" | Add-Content -LiteralPath $AclLog -Encoding utf8 -ErrorAction Stop
        }
    }
    "✅ 권한 조회 완료 · $AclLog"
} catch { Write-LauncherCheckFailure $_ $AclLog }
```

권한 조회에는 폴더 소유자와 상속 규칙이 나오며 안전 여부는 업데이트 화면과 함께 확인합니다. 1.1.5의 **관리자 조치 안내**에서 ZIP을 선택하고 보호 작업 폴더 블록을 복사하거나 저장합니다. 원격 세션에서 표준 계정의 UAC 창에 관리자 정보를 입력할 수 없으면 관리자가 자기 관리자 PowerShell 5.1 세션에서 실행합니다. 1.1.4에서 막혔을 때도 [보호 작업 폴더 방식](../clients/windows.md#서버형-pc에서-관리자-조치)을 사용합니다. 조치가 성공하면 보호 작업 폴더를 정리합니다. 경고나 실패가 표시되면 해당 줄의 작업 폴더 경로를 관리자에게 전달합니다.

PC2의 1.1.4 런처가 시작할 때 폴더 권한에 막혔다면, 관리자 `OK`를 확인한 뒤 트레이에서 **완전 종료**하고 같은 사용자로 기존 바로가기를 다시 엽니다. 새 프로세스가 폴더 권한을 읽고 업데이트를 준비합니다. **런처 업데이트 준비됨**이 표시되면 다시 **완전 종료**하고 기존 바로가기를 열어 `active=1.1.5`를 확인합니다. 1.1.5의 **관리자 조치 안내**를 열어 둔 경우에는 조치 후 **다시 확인**을 사용할 수 있습니다.

1.1.5가 활성화되면 실제 실행 계정에서 부트스트랩 폴더에 대한 읽기 전용 판정을 확인합니다.

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $AclDoctorLog = $null
    try {
        $Slot = (Read-LauncherSlotState).active
        $Doctor = if ($Slot.version -eq $V) {
            Join-Path (Split-Path -Parent $Launcher) "launcher-versions\$V-$($Slot.manifestHash)\UeDtLauncher.exe"
        } else { $Launcher }
        if (!(Test-Path -LiteralPath $Doctor -PathType Leaf)) { throw '런처 진단 EXE를 찾을 수 없습니다.' }
        $AclDoctorLog = New-LauncherCheckLog 'update-folder-doctor'
        [IO.File]::Open($AclDoctorLog, 'CreateNew', 'Write', 'None').Dispose()
        $global:LASTEXITCODE = $null
        & $Doctor --powershell doctor --update-folder 2>&1 |
            Out-File -LiteralPath $AclDoctorLog -Encoding utf8 -ErrorAction Stop
        $DoctorExit = $global:LASTEXITCODE
        if ($null -eq $DoctorExit) { throw '런처 진단 종료 코드를 받지 못했습니다.' }
        if ($DoctorExit -ne 0) { throw "업데이트 폴더 권한 · 종료 코드 $DoctorExit" }
        "✅ 업데이트 폴더 권한 · $AclDoctorLog"
    } catch { Write-LauncherCheckFailure $_ $AclDoctorLog }
}
```

권한을 조치한 뒤에도 자동 업데이트를 준비할 수 없고 활성·대기·시험 슬롯이 비어 있으면 [직접 교체](#자동-업데이트-실패-시-직접-교체)를 사용합니다.

## 7. 현장 확인

| 확인 | 한 줄 결과와 상세 기록 |
|---|---|
| 런처 버전·연결 | PC1·PC2의 **설정 → 정보** 및 트레이에서 1.1.5를 확인하고 [상세 진단](#windows-상세-진단)을 실행합니다. Linux는 5단계 로그를 확인합니다. PC마다 `✅ 적용` 또는 `❌ 적용`과 로그 경로를 기록합니다. |
| DT 위치·실행 | 새 등록은 **짧은 폴더** 구조가 기본입니다. 기존 등록과 설치는 기존 위치를 사용합니다. 옮겨야 하면 **설정 → 일반 → 프로젝트 설치 위치 → 변경**에서 위치와 구조를 선택합니다. 버전별 구조에서 옮긴 위치는 선택한 버전에 적용됩니다. 다음 권장판은 설정의 기본 설치 위치에 버전별로 설치됩니다. 충돌 시 표시된 기존 트랙과 경로를 확인합니다. 승인된 DT 권장판 설치·실행을 확인하고 `✅ DT 실행` 또는 `❌ DT 실행`과 로그 경로를 기록합니다. |
| 진행률과 종료 | 설치 중 다운로드 파일 수·바이트, 검증 준비·적용, 요청 제한 대기를 확인합니다. X는 기본 설정에서 트레이로 숨깁니다. 설치를 중단하려면 트레이 **완전 종료 → 설치 중단 후 종료**를 사용합니다. 적용 중이면 작업 완료를 기다립니다. |

반영 시각과 승인 해시, 양 OS 권장판, PC별 적용 방식·버전, 실패 지원 ID, 원복 여부를 인계합니다. 수행하지 못한 확인은 `미실행`으로 기록합니다. 암호·등록키·토큰은 기록에서 제외합니다. [운영 인수](operational-acceptance.md)

## 8. 점검 로그 정리

성공한 서버 반영이 `~/bin/uedt-clean-logs`를 설치하고 한 번 실행합니다. 같은 이름의 기존 파일이 다르면 반영 결과에 백업 경로가 표시됩니다. 현장 확인을 마친 후 운영 계정 Bash에서 정리합니다.

```bash
"$HOME/bin/uedt-clean-logs"
```

결과는 ✅와 이동·삭제 개수, 보관 위치를 표시합니다. 기본값은 최근 20개이며 `--keep 30`처럼 바꿀 수 있습니다. 실패하면 운영 계정 홈과 `~/uedt-update-logs/checks`의 권한을 확인합니다. 점검용 번들 폴더는 사전 점검이 끝날 때 직접 정리합니다. 이 로그 도구의 정리 범위는 overview와 경로 찾기 로그입니다. 반영 기록, 번들 원본과 키 백업은 별도 경로에 보존됩니다.

## 서버 원복

서버 원복 승인을 받은 운영자가 처음과 같은 Bash에서 아래 한 줄을 실행합니다. 새 SSH 세션이면 상단 서버 값 블록을 먼저 실행합니다. 수동 교체한 Windows 기본 EXE는 [직접 교체 단계의 복원](#자동-업데이트-실패-시-직접-교체)을 사용합니다. 자동 갱신한 PC의 원복은 배포 운영자가 양 OS 권장판과 해당 PC 권한을 확인한 뒤 결정합니다.

```bash
PYTHONIOENCODING=utf-8 python3 "$HOME/uedt-bundle/release-$V/ue-dt-server-rhel84/update-site.py" rollback --version "$V" --sha256 "$SHA"
```

**정상** · `✅ 서버 원복과 확인`. 직전 게시본·서비스를 확인합니다. 런처 권장판과 PC 권한은 원복 직전 상태에 머무릅니다. 반영 중 오류가 있었다면 일부 게시나 권한 추가가 남아 있을 수 있습니다. **실패 시** · 로그의 활성 경로와 진행 기록을 확인합니다. 원복 기록이 생긴 뒤에는 아래 수동 재갱신으로 이어갑니다.

## 부록 · 수동 재갱신

원복 뒤 같은 1.1.5을 다시 적용할 승인을 받은 서버 운영자가 사용합니다. 직전 원복의 진행 기록을 보존하고 새 키 백업을 만듭니다. 새 SSH 세션이라면 값 블록과 2단계 점검을 다시 실행합니다. 원복 후 권장판이 이미 바뀌었다면 이때의 1.1.4 기준 조회는 ❌를 출력합니다. 아래 블록은 같은 Bash에 한 블록씩 붙이며 암호가 필요한 줄은 단독 실행합니다.

```bash
umask 077
stage="$HOME/uedt-bundle/release-$V/ue-dt-server-rhel84"
state="$HOME/uedt-update-logs/release-$V/state.json"
setup="$stage/dt-setup.sh"
conf="$stage/company-dt-setup.conf"
backup_dir=''
prepare_reapply() {
    [[ $(id -u) != 0 && -O $state && -O $conf && -x $setup ]] || return 1
    previous=$(python3 -c 'import json,sys; s=json.load(open(sys.argv[1])); assert s.get("rolled_back") is True and s["version"]==sys.argv[2]; print(s["previous"])' "$state" "$V") &&
    candidate=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["candidate"])' "$state") &&
    [[ $(readlink -f -- "$SITE_ACTIVE") == "$previous" ]] &&
    (cd -- "$stage" && sha256sum --strict -c SHA256SUMS --quiet) && "$setup" check --config "$conf" &&
    backup_dir=$(mktemp -d "$HOME/uedt-key-backup/release-$V.XXXXXXXX")
}
if reapply_log=$(mktemp "$HOME/uedt-reapply.XXXXXXXX.log" 2>/dev/null); then if prepare_reapply >"$reapply_log" 2>&1; then printf '✅ 재갱신 준비 · %s\n' "$reapply_log"; else printf '❌ 재갱신 준비 · %s\n' "$reapply_log"; fi; else printf '❌ 재갱신 준비 · 로그 생성 실패\n'; fi
```

**정상** · `✅ 재갱신 준비`. **실패 시** · 원복 상태와 번들 검증 로그를 확인합니다.

`✅ 재갱신 준비`를 확인한 뒤 아래 명령을 단독 실행하고 화면에서 암호를 두 번 입력합니다.

```bash
"$setup" key-backup --output "$backup_dir/signing.pem" --config "$conf" --korean-prompts
```

명령이 끝나면 다른 명령을 실행하기 전에 바로 아래 블록으로 백업 결과와 검증 준비를 확인합니다.

```bash
backup_status=$?
verified_key=''
verified_key_digest=''
key_to_verify=''
keys=("${backup_dir:-}"/signing-*.pem)
if [[ $backup_status == 0 && -n ${backup_dir:-} && ${#keys[@]} == 1 && -f ${keys[0]} && $(readlink -f -- "$SITE_ACTIVE") == "$previous" ]] &&
   verified_key_digest=$(sha256sum -- "${keys[0]}" 2>>"$reapply_log"); then
    key_to_verify="${keys[0]}"
    printf '✅ 새 키 백업 · %s\n' "$key_to_verify"
else
    printf '❌ 키 백업 또는 검증 준비 · 터미널 출력과 %s 확인\n' "${reapply_log:-로그 없음}"
fi
```

`✅ 새 키 백업`이 확인된 경우에만 같은 Bash에서 다음 명령을 단독 실행합니다. 암호를 화면에서 입력합니다.

```bash
"$setup" key-verify --backup "$key_to_verify" --config "$conf" --korean-prompts --site-previous "$previous" --site-candidate "$candidate"
```

명령이 끝나면 바로 아래 블록으로 검증 결과와 백업 해시를 확인합니다.

```bash
verify_status=$?
verified_key=''
if [[ $verify_status == 0 && -n ${key_to_verify:-} && $(sha256sum -- "$key_to_verify" 2>>"$reapply_log") == "$verified_key_digest" ]]; then
    verified_key=$key_to_verify
    printf '✅ 키 백업 검증 · %s\n' "$reapply_log"
else
    printf '❌ 키 백업 검증 · 터미널 출력과 %s 확인\n' "${reapply_log:-로그 없음}"
fi
```

`✅ 키 백업 검증` 뒤 같은 Bash에서 재갱신을 실행합니다.

```bash
( set -o pipefail; if [[ -n ${verified_key:-} && -f $verified_key && $(readlink -f -- "$SITE_ACTIVE") == "$previous" ]] && ( [[ $(sha256sum -- "$verified_key") == "$verified_key_digest" ]] && "$setup" update --config "$conf" --site-previous "$previous" --site-candidate "$candidate" && "$setup" verify --config "$conf" && systemctl --user is-active ue-dt-distribution.service && [[ $(readlink -f -- "$SITE_ACTIVE") == "$candidate" ]] ) >>"$reapply_log" 2>&1; then "$SITE_ACTIVE/server-linux-x64/UeDtLauncher.DistributionServer" overview --rollout-check --expect "$V" --active "$SITE_ACTIVE" --config "$SITE_CONFIG"; else printf '❌ 서버 재갱신 · 준비와 로그 확인 · %s\n' "${reapply_log:-로그 없음}"; exit 1; fi )
```

**정상** · `✅ 반영 점검`. **실패 시** · 재갱신 로그와 `overview` 로그를 확인합니다. 서버가 이미 1.1.5이면 누락된 OS의 [접수·승격](release.md#검증-후-승격) 또는 [등록 PC 런처 권한](../enrollment.md#기존-pc에-런처-트랙-추가)을 완료한 다음 4단계로 최종 판정합니다. 권한에 버전 제한이 있으면 1.1.5을 허용하는지 확인합니다. 서버 갱신을 다시 시도할 때는 키를 다시 검증합니다.

초기 반영을 수동으로 해야 할 때는 같은 버전의 검증된 번들·설정을 준비하고 키 백업과 검증, 서버 갱신·확인, 양 OS 접수·승격, PC 권한 확인 순으로 수행합니다. [기존 수동 반영 절차 전문](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/404fdbe9f129f1a5372fbca7ca689aafc961aa2b/docs/operations/company-update-guide.md#수동-반영-기록--111--112) · [서버 운영](server.md) · [배포 게시와 승격](release.md#검증-후-승격)

## Windows 상세 진단

6단계 첫 블록을 성공시킨 같은 PowerShell에서 실행합니다. `--output`을 생략해 기본 위치에 저장합니다. 1.1.5는 사용자 로컬 앱 데이터의 `DT Launcher Diagnostics`에 저장을 시도하고, 실패하면 문서 폴더 아래 같은 이름의 폴더를 사용합니다. 로그의 `savedReportPath`에서 저장 경로를 확인합니다. `$Config`는 실제 바로가기의 `--config` 경로입니다. 활성 슬롯이 있으면 그 실행 파일의 빌드 정보와 로컬·온라인 진단을 로그에 저장합니다. 자동 적용의 통과 조건은 목표 빌드, `active` 슬롯의 1.1.5 및 최근 확인 결과 `up-to-date`입니다. 직접 교체했으면 아래 직접 교체 단계에서 검증한 EXE 해시를 이어서 사용할 수 있도록 같은 PowerShell로 돌아와 이 명령을 실행합니다. 기본 EXE의 목표 빌드와 해시, 온라인 점검을 확인합니다. 활성·대기 슬롯 없이 과거 자동 업데이트 실패만 남아 있어도 온라인 점검이 `healthy`이고 최근 확인이 `up-to-date`면 ✅이며, 실패 이력은 참고로 표시합니다. 이력이 없는 직접 교체는 `no-record`와 `not-checked/no-local-record`도 허용합니다. 서버 권장판은 4단계 overview 로그에서 확인합니다.

```powershell
$DoctorLog = $null
try {
    $DoctorLog = New-LauncherCheckLog 'doctor'
    $State = Read-LauncherSlotState
    $DoctorExe = $Launcher
    if ($State.active) {
        $DoctorExe = Join-Path (Split-Path -Parent $Launcher) "launcher-versions\$($State.active.version)-$($State.active.manifestHash)\UeDtLauncher.exe"
    }
    if (!(Test-Path -LiteralPath $DoctorExe -PathType Leaf)) { throw '실행 중인 런처의 경로를 확인하세요.' }
    $global:LASTEXITCODE = $null
    $buildJson = & $DoctorExe --build-info 2>> $DoctorLog | Out-String
    $buildExit = $global:LASTEXITCODE
    $global:LASTEXITCODE = $null
    $localJson = & $DoctorExe --powershell doctor --summary --config $Config --format json 2>> $DoctorLog | Out-String
    $localExit = $global:LASTEXITCODE
    $global:LASTEXITCODE = $null
    $onlineJson = & $DoctorExe --powershell doctor --online --config $Config --format json 2>> $DoctorLog | Out-String
    $onlineExit = $global:LASTEXITCODE
    "build exit=$buildExit`n$buildJson`nsummary exit=$localExit`n$localJson`nonline exit=$onlineExit`n$onlineJson" |
        Add-Content -LiteralPath $DoctorLog -Encoding utf8 -ErrorAction Stop
    if ($buildExit -ne 0 -or $localExit -ne 0 -or $onlineExit -ne 0) { throw '빌드 정보 또는 doctor 종료 코드를 확인하세요.' }
    if ($State.active -and $State.active.version -ne $V) { throw "활성 슬롯=$($State.active.version) · 목표=$V · 자동 업데이트 상태를 확인하세요." }
    if ($State.pending -or $State.trial) { throw '대기·시험 슬롯을 확인하세요. 완전 종료 후 같은 바로가기를 다시 엽니다.' }
    $Build = ConvertFrom-Json -InputObject $buildJson -ErrorAction Stop
    $Local = ConvertFrom-Json -InputObject $localJson -ErrorAction Stop
    $Online = ConvertFrom-Json -InputObject $onlineJson -ErrorAction Stop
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
        "✅ doctor · 기본 EXE $V 및 해시 일치 · 온라인 점검 정상 · 참고: 과거 자동 업데이트 실패 $($update.failedVersion) · $DoctorLog"
    } else {
        "✅ doctor · $detail · $DoctorLog"
    }
} catch { Write-LauncherCheckFailure $_ $DoctorLog }
```

## 자동 업데이트 실패 시 직접 교체

자동 업데이트 실패를 조치한 뒤에도 활성·대기·시험 슬롯이 없는 경우에 사용합니다. Windows 사용자가 **완전 종료**한 뒤, 승인된 같은 Release의 일반용 `launcher-win-x64.zip`과 `.sha256`을 받습니다. ZIP과 `.sha256`은 상단 Windows 값의 경로에 받고, 교체용 작업·임시 폴더는 기존 EXE의 폴더 안에 둡니다. 6단계 첫 블록을 성공시킨 같은 PowerShell에서 실행합니다. Windows PowerShell 5.1 이상을 사용합니다. [구형 PowerShell 절차](../clients/windows.md#구형-powershell에서-zip-확인과-교체)

기본 EXE에 직접 `--build-info`를 호출하면 활성 슬롯으로 연결될 수 있습니다. 아래 명령은 교체 대상 파일을 별도 이름으로 복사해 그 사본에서 `--build-info`를 읽고 기본 EXE 자체 버전으로 백업 이름을 정합니다. **설정 → 정보**와 슬롯 상태의 버전은 자동 업데이트 결과 확인에 사용합니다.

```powershell
$PreviousErrorAction = $ErrorActionPreference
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
function Assert-DirectReplacementAllowed {
    $Slots = Read-LauncherSlotState
    if ($Slots.active -or $Slots.pending -or $Slots.trial) { throw '활성·대기·시험 슬롯이 있습니다. 자동 갱신과 슬롯 상태를 확인하세요.' }
}
$Work = $Backup = $ExpectedRestoreHash = $ExpectedFailedHash = $VerifiedDirectHash = $null
$ReplaceLog = $null
try {
    $ReplaceLog = New-LauncherCheckLog 'replace'
    Assert-LauncherClosed
    Assert-DirectReplacementAllowed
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
        Assert-DirectReplacementAllowed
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
} catch { Write-LauncherCheckFailure $_ $ReplaceLog } finally { $ErrorActionPreference = $PreviousErrorAction }
```

**정상**은 `✅ EXE 교체`와 `UeDtLauncher.exe.<이전버전>.bak`, 또는 기본 EXE와 후보의 해시가 같을 때의 `✅ 이미 최신`입니다. 이미 최신이면 기본 EXE를 그대로 두고 백업도 만들지 않습니다. 기존 바로가기로 다시 실행하고 **설정 → 정보**에서 버전을 확인한 뒤 [Windows 상세 진단](#windows-상세-진단)을 같은 PowerShell에서 실행합니다. 이미 실행 중이라고 나오면 트레이로 돌아가 종료합니다. 해시·쓰기 권한 오류는 ZIP과 실제 사용자 경로를 확인합니다. 교체한 EXE의 시작이나 연결이 실패하고 복구가 승인되면 완전히 종료한 후 아래를 같은 PowerShell에서 실행합니다. 이전 파일을 복구하고 교체했던 파일도 보존합니다.

```powershell
$RestoreLog = $null
try {
    $RestoreLog = New-LauncherCheckLog 'restore'
    Assert-LauncherClosed
    Assert-DirectReplacementAllowed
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
} catch { Write-LauncherCheckFailure $_ $RestoreLog }
```

복원 후 같은 바로가기로 시작해 **설정 → 정보**와 **연결 진단**을 확인합니다. 자동 업데이트 슬롯은 이 EXE 복원과 별개입니다. 이전 버전으로 돌아가지 않거나 다시 목표 버전이 준비되면 배포 운영자가 4단계의 권장판과 진단 로그를 확인합니다.
