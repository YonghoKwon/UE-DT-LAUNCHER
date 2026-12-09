# {{TITLE}}

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

{{EXAMPLE_NOTE}}

> ⚠️ SSH 접속마다 값 세팅 블록부터. 계정을 바꿀 때는 `su - {{SERVER_ACCOUNT}}` 또는 `su - {{LINUX_ACCOUNT}}`로 로그인하세요. 같은 세션에서 한 단계씩 실행하고 끝줄의 `OK` 또는 `✅`를 확인하세요. 실패하면 오류 묶음을 복사하고 해당 단계부터 확인하세요.

전송 담당자는 승인 채널의 `SHA256SUMS.txt`를 받아 자산 폴더에서 `sha256sum --strict --check SHA256SUMS.txt`를 실행합니다. 모든 파일이 OK일 때 진행합니다. 실패하면 승인 원본에서 다시 받으세요.

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->

## 1. 패키징 서버 업데이트

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-server-rhel84.tar.gz`, `ue-dt-server-rhel84.tar.gz.sha256` | 패키징 서버 | `{{SERVER_ACCOUNT}}` | `{{SERVER_FTP_HOME}}` |
| `ue-dt-launcher-{{VERSION}}-linux-x64.zip`, `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` | 패키징 서버 | `{{SERVER_ACCOUNT}}` | `{{TRANSFER_ROOT}}/ue-dt-launcher-{{VERSION}}-linux-x64/` |
| `ue-dt-launcher-{{VERSION}}-windows-x64.zip`, `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` | 패키징 서버 | `{{SERVER_ACCOUNT}}` | `{{TRANSFER_ROOT}}/ue-dt-launcher-{{VERSION}}-windows-x64/` |

3D 앱의 ZIP과 `release.json`은 [8장의 전용 FTP 폴더](#8-3d-앱-패키지-올리기와-등록)로 보냅니다.

서버 운영 계정으로 로그인하고 홈에서 실행합니다. 승인한 서버 번들 사본의 경로는 <code>{{APPROVED_ARCHIVE}}</code>입니다.

### 2단계 · 값 세팅과 서버 도구 준비

SSH에 접속할 때마다 이 값 블록을 먼저 실행하세요. 직전 설정을 비우면 활성 게시본과 매니페스트가 일치하는 직전 설정 하나를 찾습니다. 후보 개수가 다르면 로그의 목록을 확인해 지정하세요.
FTP 반입 위치가 다르면 `ftp_inbox`에 운영자가 지정한 실제 절대 경로를 넣으세요.

```bash
ftp_inbox={{FTP_INBOX_VALUE}}
{{SERVER_VALUES}}
```

FTP가 끝나면 두 런처 패키지의 해시를 대조하고 반영 도구가 읽는 홈의 `uedt-upload`에 사본을 둡니다. 이전 반영의 파일은 보존합니다. 이름은 같은데 해시가 다르면 기존 파일을 따로 보관하고 이 블록을 다시 실행하세요.

```bash
# uedt-error stage-launchers guarded
(
  {{SERVER_READ}}
  uedt_run stage-launchers env -u BASH_ENV bash -euo pipefail -s -- "${ftp_inbox:-}" <<'UEDT_STAGE'
  umask 077
  ftp_inbox=$1
  [[ $ftp_inbox = /* ]] || { printf '%s\n' '값 세팅 블록의 FTP 절대 경로를 확인하세요.' >&2; exit 2; }
  upload="$HOME/uedt-upload"
  [[ -d "$upload" && ! -L "$upload" && -O "$upload" ]] || exit 1
  stage_input() {
    local source=$1 name=$2 sha=$3 target temporary
    target="$upload/$name"
    if [[ ! -e "$target" && ! -L "$target" ]]; then
      [[ $(realpath -e -- "$ftp_inbox") = "$ftp_inbox" ]] || { printf 'FTP 폴더를 확인하세요 · %s\n' "$ftp_inbox" >&2; return 1; }
      [[ -f "$source" && ! -L "$source" ]] || { printf 'FTP 파일을 확인하세요 · %s\n' "$source" >&2; return 1; }
      temporary=$(mktemp -- "$upload/.stage.XXXXXXXX")
      if ! cp -- "$source" "$temporary" ||
         ! printf '%s  %s\n' "$sha" "$temporary" | sha256sum --strict --check ||
         ! mv -nT -- "$temporary" "$target"; then
        rm -f -- "$temporary"
        return 1
      fi
      rm -f -- "$temporary"
    fi
    [[ -f "$target" && ! -L "$target" && -O "$target" ]] || return 1
    printf '%s  %s\n' "$sha" "$target" | sha256sum --strict --check
  }
{{UPDATE_INPUTS}}
UEDT_STAGE
)
```

입력에 사용할 번들은 운영 계정만 쓸 수 있는 승인된 사본에 둡니다. 도구는 홈의 버전·번들 해시별 폴더에 준비합니다. 승인 번들의 해시 목록과 폴더 전체를 대조합니다. 추가 모듈이나 `__pycache__`가 있거나 기존 파일과 권한이 다르면 곧바로 중단하며 기존 폴더를 그대로 남깁니다. 운영 책임자가 기존 폴더를 다른 이름으로 보관한 뒤 다시 준비하세요.

```bash
# uedt-error prepare guarded
(
  set +e
  umask 077
{{SERVER_READ}}
  log=$(mktemp -- "$HOME/.uedt-tool-prepare.XXXXXXXX.log" 2>/dev/null) || {
    rc=$?
    uedt_error prepare "$rc" - '도구 준비 로그를 만들 수 없습니다.'
    exit "$rc"
  }
  env -u BASH_ENV bash -euo pipefail -s -- "$archive" {{TOOLS_DIR}} >"$log" 2>&1 <<'UEDT_PREPARE'
    umask 077
    archive=$1
    target=$2
    work=$(mktemp -d -- "$HOME/.uedt-tools.XXXXXXXX")
    trap 'rm -f -- "$work/archive" "$work/tools/update-site.py" "$work/tools/site_values.py" "$work/tools/operator_error.py" "$work/tools/SHA256SUMS"; if [[ -d "$work/tools" ]]; then rmdir -- "$work/tools"; fi; rmdir -- "$work"' EXIT
    cp -- "$archive" "$work/archive"
    printf '%s  %s\n' '{{SERVER_SHA}}' "$work/archive" | sha256sum --strict --check
    mkdir -- "$work/tools"
    names=(update-site.py site_values.py operator_error.py)
    tar -xzf "$work/archive" -C "$work/tools" --no-same-owner --no-same-permissions --strip-components=1 "${names[@]/#/ue-dt-server-rhel84/}"
    tar -xOzf "$work/archive" ue-dt-server-rhel84/SHA256SUMS |
      awk '$2 == "update-site.py" || $2 == "site_values.py" || $2 == "operator_error.py" { if (seen[$2]++) exit 1; print }
           END { if (length(seen) != 3) exit 1 }' > "$work/tools/SHA256SUMS"
    chmod 600 -- "$work/tools/"{update-site.py,site_values.py,operator_error.py,SHA256SUMS}
    (cd -- "$work/tools" && sha256sum --strict --check SHA256SUMS)
    if [[ ! -e "$target" && ! -L "$target" ]]; then
      mv -T -n -- "$work/tools" "$target" || [[ -e "$target" || -L "$target" ]]
    fi
    if [[ -d "$work/tools" ]]; then
      if ! [[ -d "$target" && ! -L "$target" && -O "$target" && $(stat -c %a -- "$target") == 700 ]]; then
        printf '기존 도구 폴더의 소유권과 권한을 확인하세요 · %s\n' "$target" >&2
        exit 1
      fi
      shopt -s dotglob nullglob
      entries=("$target"/*)
      if [[ ${#entries[@]} -ne 4 ]]; then
        printf '기존 도구 폴더의 파일 목록이 승인본과 다릅니다 · %s\n' "$target" >&2
        exit 1
      fi
      for name in "${names[@]}" SHA256SUMS; do
        if ! [[ -f "$target/$name" && ! -L "$target/$name" && -O "$target/$name" && $(stat -c %a -- "$target/$name") == 600 ]]; then
          printf '기존 도구 파일의 소유권과 권한을 확인하세요 · %s\n' "$target/$name" >&2
          exit 1
        fi
      done
      if ! cmp -s -- "$work/tools/SHA256SUMS" "$target/SHA256SUMS" ||
         ! (cd -- "$target" && sha256sum --strict --check SHA256SUMS); then
        printf '기존 도구가 승인본과 다릅니다 · %s\n' "$target" >&2
        exit 1
      fi
    fi
UEDT_PREPARE
  rc=$?
  if (( rc == 0 )); then
    printf 'OK stage=prepare log=%q\n' "$log"
  else
    uedt_error prepare "$rc" "$log"
  fi
  exit "$rc"
)
```

### 3단계 · 반영 전 상태 확인

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{PREFLIGHT}}
```

등록 상태 표의 **관리자 검토 대상**을 관리자에게 전달합니다. 마지막 줄의 ✅와 로그를 확인합니다.

### 4단계 · 서버 반영

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{APPLY}}
```

이 블록만 실행합니다. 버전·해시·대상을 확인하고 진행을 승인합니다. 키 백업 암호는 요청할 때 입력합니다. ✅ 확인 후 암호화한 키 백업을 승인된 외부 저장소에 보관합니다. 중단 후 재시도할 때는 같은 값과 진행 기록을 사용합니다.

### 5단계 · 반영 결과 확인

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{VERIFY}}
```

✅이면 활성 게시본·실행 서비스·두 OS 권장판·PC 권한 점검을 통과했습니다. 새 SSH 세션이면 값 블록부터 실행하세요.

운영 책임자가 원복을 승인하면 같은 운영 계정에서 다음 블록을 단독 실행합니다. 이전 게시본과 실행 서비스가 일치하는지 로그를 확인합니다.

```bash
{{ROLLBACK}}
```

## 2. 패키징 서버 초기 세팅

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 인프라 관리자는 서버의 Rocky/RHEL 8.4 x86-64, /dt의 로컬 XFS, 비root 운영 계정과 사용자 systemd·linger, 공개 nginx 및 승인된 origin을 준비합니다. 운영 계정 홈과 반입 폴더는 운영 계정만 쓸 수 있게 합니다. 1장의 서버 번들과 해시를 FTP 바이너리로 반입합니다.
2. 운영 계정의 로그인 Bash에서 다음 값 블록을 실행합니다. 다음 블록으로 승인된 번들 사본을 풀고 내부 해시를 확인합니다. 이미 있는 폴더는 보존하고 출력된 경로를 확인합니다.

```bash
server_setup_archive="$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz"
```

```bash
# uedt-error extract guarded
(
  uedt_run extract env -u BASH_ENV bash -euo pipefail -s -- "${server_setup_archive:-}" <<'UEDT_EXTRACT'
  umask 077
  [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" ]] || {
    printf '%s\n' '비root 운영 계정의 홈에서 실행하세요.' >&2
    exit 1
  }
  archive=$1
  if [[ $archive != /* ]]; then
    printf '%s\n' '신규 설치 값 세팅 블록에서 번들 절대 경로를 지정하세요.' >&2
    exit 2
  fi
  [[ -f "$archive" && ! -L "$archive" && -O "$archive" ]] || {
    printf '%s\n' 'FTP 반입 폴더의 승인 번들과 운영 계정 소유권을 확인하세요.' >&2
    exit 1
  }
  stage="$HOME/uedt-bundle/release-{{VERSION}}"
  mkdir -p -- "$HOME/uedt-bundle"
  mkdir -- "$stage"
  cp -- "$archive" "$stage/archive.tar.gz"
  cd -- "$stage"
  printf '%s  archive.tar.gz\n' '{{SERVER_SHA}}' | sha256sum --strict --check
  tar --no-same-owner --no-same-permissions -xzf archive.tar.gz
  cd -- ue-dt-server-rhel84
  sha256sum --strict --check SHA256SUMS
  cp --no-clobber dt-setup.conf.example company-dt-setup.conf
UEDT_EXTRACT
)
```

3. 풀린 폴더의 `company-dt-setup.conf`에서 승인된 `publicUrl`, `signingKeyId`, `operatorUser`와 `legacyProbe`를 지정합니다. 정적 배포가 없고 지정한 점검 URL이 404인 새 서버는 `nginxMode`를 `cutover`로 지정합니다. 기존 정적 배포를 병행할 때는 `coexist`와 기존 점검 URL을 사용합니다. 아래 명령에서 정상 설치와 관리자 인계서 경로를 확인하세요. 공간·포트·권한 오류는 check의 안내대로 조치합니다.

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
# uedt-error server-setup guarded
(
  cd -- "$HOME/uedt-bundle/release-{{VERSION}}/ue-dt-server-rhel84" 2>/dev/null || {
    uedt_error server-setup 1 - '승인 번들을 먼저 풀어 주세요.'
    exit 1
  }
  uedt_setup ./dt-setup.sh check --config company-dt-setup.conf &&
  uedt_setup ./dt-setup.sh install --config company-dt-setup.conf &&
  uedt_setup ./dt-setup.sh admin-request --config company-dt-setup.conf
)
```

4. nginx 관리자는 인계서의 서명 경로·백업·적용 절차를 승인된 nginx 설정에 반영하고 nginx -t와 reload 결과를 확인합니다. 운영자는 설치 번들의 verify로 공개·loopback 확인 결과를 확인합니다.

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
# uedt-error server-verify guarded
(
  cd -- "$HOME/uedt-bundle/release-{{VERSION}}/ue-dt-server-rhel84" 2>/dev/null || {
    uedt_error server-verify 1 - '승인 번들을 먼저 풀어 주세요.'
    exit 1
  }
  uedt_setup ./dt-setup.sh verify --config company-dt-setup.conf
)
```

5. 서버 콘솔의 등록 프로필 발급에서 승인한 프로젝트·에디션을 선택하고 생성된 company-enrollment.json을 신규 PC 담당자에게 승인 채널로 전달합니다. 기존 DT와 두 OS 런처 트랙은 서명된 ZIP과 .release.json을 운영 절차대로 접수, 승인 및 각각 권장판으로 승격합니다. 등록 요청은 4장과 6장의 승인 절차를 사용합니다.

## 3. 런처 Linux 업데이트

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요. 대화형 Bash에서 실패 직후 `$?`로 원래 종료 코드를 확인합니다.

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-{{VERSION}}-linux-x64.zip`, `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` | 패키징 서버 | {{SERVER_ACCOUNT}} | 1장의 Linux FTP 폴더 |
| 기존 PC에 추가 반입할 파일 없음 | Linux PC | {{LINUX_ACCOUNT}} | 기존 등록 유지 |

### 2단계 · 값 세팅

등록 계정의 로그인 Bash에서 실행합니다. 기본 런처와 기존 등록 설정 파일을 지정하세요.

```bash
{{LINUX_VALUES}}
```

### 3단계 · 업데이트 및 확인

아래 괄호 전체를 한 번에 붙여넣습니다. 보관 확인을 물으면 목록을 보고 응답하세요. 첫 실행이 성공하면 두 번째 실행에서 후보를 활성화합니다.

```bash
{{LINUX_UPDATE}}
```

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. 공유 경로 안내가 나오면 표시된 권한 수정 명령을 해당 소유자가 실행하거나 관리자에게 요청한 뒤 다시 확인합니다.

다운로드가 끊기면 같은 블록을 다시 실행합니다. 런처는 검증 가능한 위치부터 이어받습니다. 디스크 공간이 부족하면 해당 볼륨의 여유 공간을 확보한 뒤 재시도합니다.

## 4. 런처 Linux 처음 세팅

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 전송 담당자는 승인된 launcher-linux-x64.zip과 등록 프로필 company-enrollment.json을 Linux 등록 계정의 홈 uedt-upload에 FTP 바이너리로 반입합니다. x86-64, glibc 2.28 이상, Python 3, unzip, readelf가 필요합니다.
2. 등록 계정 Bash에서 경로와 운영자가 배정한 고유 PC 이름을 확인합니다. 아래 예시에서 PC 이름을 바꿉니다. 압축을 푼 뒤 실행 파일·내부 해시·등록 프로필을 확인합니다.

```bash
{
{{BASH_ERROR_HELPERS}}
  UEDT_EXIT_CODE=0
  if [[ -z ${HOME:-} ]]; then
    UEDT_EXIT_CODE=2
    uedt_error linux-values "$UEDT_EXIT_CODE" - '등록 계정의 로그인 홈에서 실행하세요.'
  else
    upload="$HOME/uedt-upload"
    install_dir={{LINUX_INSTALL_DIR}}
    config={{LINUX_CONFIG}}
    profile="$install_dir/company-enrollment.json"
    launcher={{LINUX_LAUNCHER}}
    request_dir="$HOME/uedt-enrollment"
    pc_name=demo-linux-pc
  fi
  uedt_status "$UEDT_EXIT_CODE"
} && :
```

```bash
# uedt-error linux-setup upload install_dir profile config launcher request_dir pc_name
  umask 077
  if [[ -z ${upload:-} || -z ${install_dir:-} || -z ${profile:-} || -z ${config:-} ||
        -z ${launcher:-} || -z ${request_dir:-} || -z ${pc_name:-} ]]; then
    printf '%s\n' '값 세팅 블록부터 실행' >&2
    exit 2
  fi
  [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" ]] || {
    printf '%s\n' '비root 등록 계정의 홈에서 실행하세요.' >&2
    exit 1
  }
  for path in "$install_dir" "$config" "$profile" "$request_dir"; do
    if [[ -e "$path" || -L "$path" ]]; then
      printf '기존 경로를 보존하세요 · %s\n' "$path" >&2
      exit 1
    fi
  done
  [[ "$launcher" = "$install_dir/UeDtLauncher" ]] || {
    printf '%s\n' '신규 Linux 설치의 실행 파일 이름은 UeDtLauncher입니다.' >&2
    exit 1
  }
  [[ -f "$upload/launcher-linux-x64.zip" && -f "$upload/company-enrollment.json" ]] || {
    printf '%s\n' '승인 ZIP과 등록 프로필의 실제 경로를 확인하세요.' >&2
    exit 1
  }
  work=$(mktemp -d -- "$HOME/uedt-linux-setup.XXXXXXXX")
  cp -- "$upload/launcher-linux-x64.zip" "$work/"
  cd -- "$work"
  printf '%s  launcher-linux-x64.zip\n' '{{LINUX_SHA}}' | sha256sum --strict --check
  unzip -q launcher-linux-x64.zip
  sha256sum --strict --check launcher-linux-x64.tar.gz.sha256
  read -r sha _ < launcher-linux-x64.tar.gz.sha256
  data_home=${XDG_DATA_HOME:-$HOME/.local/share}
  [[ $data_home = /* ]] || { printf '%s\n' 'XDG_DATA_HOME에는 절대 경로를 지정하세요.' >&2; exit 1; }
  mkdir -p -- "${install_dir%/*}" "$data_home"
  mkdir -- "$install_dir" || exit 1
  mkdir -p -- "${config%/*}"
  (set -o noclobber; cat -- "$upload/company-enrollment.json" >"$profile") || exit 1
  python3 ./install-linux-portable.py --archive ./launcher-linux-x64.tar.gz --sha256 "$sha" \
    --install-dir "$install_dir" --config "$config" --enrollment-profile "$profile"
```

3. 이름이 사용자와 맞는지 확인한 뒤 요청을 만듭니다. 표시된 .enroll.json 한 개를 서버 운영자에게 전달합니다.

```bash
# uedt-error enroll-prepare command
"${launcher:-}" enroll prepare --profile "${profile:-}" --name "${pc_name:-}" --output "${request_dir:-}"
```

4. 서버 운영자는 출처와 IP/CIDR를 확인하고 ~/uedt-enroll에 요청을 둡니다. 서버 Bash에서 아래 줄을 단독 실행한 뒤 **14 신규 PC 등록**에서 요청과 승인된 DT 및 런처 트랙을 선택합니다. 공개키 지문과 권한을 확인하고 승인하세요.

> ⚠️ SSH 접속마다 값 세팅 블록부터. 서버 계정에서 2장의 값 세팅 블록을 사용합니다.

```bash
# uedt-error enroll-console command
/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer console --config /dt/config/server.json
```

5. 승인 통보 후 같은 Linux 계정에서 등록을 마치고 온라인 진단 후 승인 DT를 실행합니다. 실패하면 설정·권한·네트워크를 확인한 뒤 해당 단계부터 재시도합니다.

```bash
# uedt-error enroll-finish command
"${launcher:-}" enroll finish --profile "${profile:-}" --session "${request_dir:-}/enrollment-session.json" --output "${config:-}"
```

```bash
# uedt-error doctor command
"${launcher:-}" doctor --online --config "${config:-}"
```

```bash
# uedt-error run command
"${launcher:-}" run --config "${config:-}"
```

### 수동 배포한 Linux 앱 넘겨받기

{{STREAMING_OWNER}} 앱과 스트리밍을 정상 종료하고 런처를 등록한 계정으로 진행합니다. 현재 폴더를 설치 대상 밖에 두세요. 아래 블록에서 대상 경로와 설치 방식을 정합니다. `simple`은 기존 스트리밍 스크립트가 쓰는 고정 폴더에 설치하고, `versioned`는 지정 위치 아래 프로젝트·환경·채널·버전·플랫폼별로 설치합니다. 서비스에서 실제 설치 경로를 확인하세요.

```bash
destination={{STREAMING_DESTINATION}}
layout=simple
```

```bash
# uedt-error adopt-preview command
"${launcher:-}" install-location adopt "${destination:-}" --config "${config:-}" --layout "${layout:-}" --confirm-stopped
```

대상에 수동 파일이 있으면 런처 안내대로 사용자 파일을 보관하고 폴더를 직접 옮기거나 지웁니다. 대상이 비었는지 다시 미리보기로 확인한 뒤 적용합니다. `--confirm-stopped`를 사용하기 전에 운영자가 호스트에서 스트리밍 스크립트와 서비스의 종료를 확인하세요.

```bash
# uedt-error adopt-apply command
"${launcher:-}" install-location adopt "${destination:-}" --config "${config:-}" --layout "${layout:-}" --confirm-stopped --apply
```

```bash
# uedt-error adopt-verify command
"${launcher:-}" doctor --verify-install --config "${config:-}"
```

설정 교체 중 중단되면 다음 설정 조회가 전환 저널로 원래 설정을 복구합니다. `RECOVERED`의 로그를 확인하세요. 다른 작업의 전환·복구로 조회가 10초 안에 끝나지 않으면 작업이 끝난 뒤 다시 조회합니다. 완료된 저널에 다른 계정으로 접근해 실패하면 전환한 계정으로 점검하세요. 드물게 마지막 확인과 파일 정리 사이에 같은 계정이 파일을 바꾸거나 저널을 읽을 수 없어 계속 실패하면, 보호 기록과 사용자 파일을 보관한 후 문제 설치 폴더를 직접 지우고 다시 설치하세요.

## 5. 런처 Windows 업데이트

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-{{VERSION}}-windows-x64.zip`, `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` | 패키징 서버 | {{SERVER_ACCOUNT}} | 1장의 Windows FTP 폴더 |
| 기존 PC에 추가 반입할 파일 없음 | Windows PC | {{WINDOWS_ACCOUNTS}} | 기존 등록 바로가기 사용 |

### 2단계 · 업데이트 준비와 재시작

등록 사용자로 로그인하고 기존 바로가기를 엽니다. 트레이 **새 버전 확인**을 눌러 준비 완료를 확인하고 **완전 종료**를 선택합니다. 같은 바로가기로 다시 시작하세요.

### 3단계 · 값 세팅과 확인

Windows PowerShell 5.1에서 해당 PC의 값 블록을 실행합니다. 공개본과 6장에서 같은 PowerShell 창으로 이어가는 신규 설치는 등록이 만든 시작 메뉴 또는 바탕화면의 DT Launcher 바로가기를 읽습니다. 회사본에서 기존 PC의 업데이트를 확인할 때는 지정된 실행 파일과 설정 경로를 사용합니다. 바로가기가 여러 개면 값 블록 앞에 `$UedtShortcut`으로 실제로 다시 시작한 `.lnk` 파일의 절대 경로를 지정하세요.

{{WINDOWS_VALUES}}

아래 확인 블록을 한 번 붙여넣습니다.

```powershell
{{WINDOWS_UPDATE}}
```

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. 폴더 권한 오류는 관리자가 승인된 prepare-launcher-folder.ps1에서 대상 폴더를 확인한 뒤 조치합니다. PC1이 성공하면 PC2로 진행합니다.

6장에서 방금 설치하고 등록한 장비는 6장의 PowerShell 창에서 같은 값 블록과 확인 블록을 실행하세요. 새 배치의 승인 해시와 빌드가 일치하고 등록된 Catalog에 연결되면 `OK installed=… doctor=ok log=…`가 표시됩니다.

같은 PowerShell의 `$LASTEXITCODE`에서 확인 블록의 종료 코드를 읽을 수 있습니다.

알림 영역 자동 적용은 **설정 → 일반 → 런처 업데이트 자동 적용**에서 켭니다. 기본값은 꺼짐입니다. 켜면 새 런처가 준비되고 진행 작업·대화창·실행 중인 DT 앱이 없을 때 기존 등록 바로가기로 한 번 재시작합니다. 시작 확인에 실패하면 직전 정상판이 실행됩니다.

## 6. 런처 Windows 처음 세팅

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 전송 담당자는 승인된 launcher-win-x64.zip과 company-enrollment.json을 등록 사용자만 쓰는 반입 폴더에 FTP 바이너리로 전달합니다. 실제 실행 사용자로 로그인합니다. 공용 경로를 쓸 경우 관리자가 경로와 필요한 상속 권한을 사전에 확인합니다.

{{WINDOWS_FTP}}

2. PowerShell 5.1에서 반입과 배치 경로를 확인하고 다음 블록을 실행하세요. 새 배치 폴더와 승인 ZIP 해시가 일치할 때만 준비합니다.

{{WINDOWS_SETUP_VALUES}}

```powershell
# uedt-error windows-setup
    if (!$UedtSetup -or !$UedtSetup.Upload -or !$UedtSetup.Install) { throw '값 세팅 블록부터 실행하세요.' }
    $Upload = $UedtSetup.Upload
    $Install = $UedtSetup.Install
    $ErrorActionPreference = 'Stop'
    $zip = Join-Path $Upload 'launcher-win-x64.zip'
    $profile = Join-Path $Upload 'company-enrollment.json'
    if (!(Test-Path -LiteralPath $profile -PathType Leaf) -or (Test-Path -LiteralPath $Install)) {
        throw '신규 폴더와 등록 프로필 경로를 확인하세요.'
    }
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine '{{WINDOWS_SHA}}') {
        throw '승인 ZIP 해시가 다릅니다.'
    }
    [void](New-Item -ItemType Directory -Path $Install)
    Expand-Archive -LiteralPath $zip -DestinationPath $Install
    Copy-Item -LiteralPath $profile -Destination (Join-Path $Install 'company-enrollment.json')
    $freshExe = Join-Path $Install 'UeDtLauncher.exe'
    $freshSha = (Get-FileHash -LiteralPath $freshExe -Algorithm SHA256).Hash
    Start-Process -FilePath $freshExe
    $global:UedtFreshLauncher = [pscustomobject]@{ Path=$freshExe; Sha256=$freshSha; Version='{{VERSION}}'; Commit='{{COMMIT}}' }
    Write-Output ('OK stage=windows-setup install={0}' -f $Install)
```

3. **이 PC 등록**에서 배포 대상과 출처 확인을 진행합니다. 운영자가 배정한 고유 PC 이름으로 요청을 만든 뒤 **공개 요청 파일 만들기**에서 나온 .enroll.json만 운영자에게 전달합니다.
4. 서버 운영자가 4장 4단계와 같은 방법으로 요청을 승인하면 같은 Windows 계정에서 **전달 후 등록 확인**을 누릅니다. 등록 완료와 새 바로가기를 확인하세요. 키와 설정은 현재 사용자의 LocalAppData에 보존됩니다.
5. 새 바로가기에서 **연결 진단**과 승인 DT의 설치·실행을 확인합니다. 실패하면 진단 보고서를 보존하고 IP/권한/트랙 및 등록 설정을 확인한 뒤 등록 확인을 반복합니다.

Windows 로그인 때 실행하려면 같은 사용자로 **Win+R**에서 `shell:startup`을 열고 등록이 만든 바로가기를 복사하세요. **설치된 프로그램 자동 업데이트**는 기본 꺼짐이며, **설정 → 일반**에서 켜고 저장하면 등록·트랙에서 기존 설치의 서명된 권장판을 확인해 설치합니다. 앱을 사용 중이면 종료한 뒤 갱신을 기다리세요. 갱신한 프로그램은 프로그램 화면에서 **실행**을 누릅니다.

## 7. 주의사항

- 실행 창에서 실패를 보면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.
- 로그를 전달하려면 결과에 표시된 `.share.log` 내용을 확인하고 승인된 전달 채널을 사용하세요. 특수 형식으로 반복된 비밀값 일부가 남을 수 있으므로 전달 전에 키·토큰·비밀번호를 한 번 더 확인하세요.
- 승인 채널에서 받은 외부 SHA-256을 먼저 대조하세요. FTP는 바이너리 모드를 사용하세요. 3D 앱 전송 완료 폴더와 권한은 [8장](#8-3d-앱-패키지-올리기와-등록)에서 확인합니다.
- 서버와 Linux 런처는 비root 계정으로 실행합니다. 전환할 때는 su - 뒤에 승인 계정명을 지정하고 홈인지 확인하세요. SSH를 다시 열면 해당 값 세팅 블록부터 실행합니다.
- 다른 사용자가 쓰는 상위 폴더는 런처가 거부할 수 있습니다. 표시된 폴더만 권한을 정비하고 링크와 소유자를 확인하세요.
- 암호·승인·콘솔 입력을 묻는 명령은 한 줄씩 실행하세요. Linux 업데이트의 괄호 블록 안에서 보관 확인이 나오면 표시된 질문에만 응답합니다.
- 서버 점검 로그는 결과 줄에 표시된 경로와 ~/uedt-update-logs에서 확인하세요. Linux는 홈의 uedt-linux-update 로그와 확인 결과의 log 경로, Windows는 LocalAppData의 uedt-update 폴더와 확인 결과의 log 경로를 확인합니다. 실패 단계·종료 코드·로그 경로를 기록합니다.
- 값 블록, 등록 설정, 키·암호와 현장 로그는 승인된 저장소와 전달 경로에서만 공유하세요. 각 장비에서 승인 DT 실행과 실제 화면·스트리밍·장시간 동작을 확인하세요.

Linux 런처 로그를 정리하려면 같은 등록 계정에서 3장의 값 세팅을 실행한 뒤 다음 블록을 실행합니다. 대상과 용량을 읽고 삭제할 때만 `y`를 입력하세요.

```bash
{{LINUX_CLEANUP}}
```

패키징 서버에서는 운영 계정으로 `/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer log clean --config /dt/config/server.json`을 실행합니다. 위 Linux 블록은 방금 저장한 값에서 설정 경로를 다시 읽고 검증된 활성 실행 파일로 정리합니다. Windows는 알림 영역 **로그 파일 정리 → 로그 파일 삭제**를 사용합니다. 후보와 용량을 먼저 확인합니다. 제품이 허용한 로그만 대상이며 최근 20개 점검 로그, 상태·저널·키 백업·감사 기록·UE 로그는 보존합니다.

## 8. 3D 앱 패키지 올리기와 등록

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

**패키징 서버 / `{{SERVER_ACCOUNT}}`의 비root SSH Bash.** 새 반입마다 이 블록 전체를 실행합니다. 프로젝트 ID, 환경, 채널, 앱 버전, 플랫폼을 개발자가 준비한 `release.json`에 맞추고 이번에만 사용할 FTP 폴더명을 지정합니다. 이후 확인과 복구까지 같은 SSH 세션을 사용합니다. `OK stage=values`의 로그에 적힌 대상과 경로를 확인하세요. 이 절차는 해당 세션의 보호된 홈 폴더에 작업 기록을 남깁니다. 세션이 끊기면 기존 단계 로그와 서버 작업 상태를 운영 책임자와 대조한 뒤 이어갈 방법을 정합니다.

단계 명령은 줄 끝의 `&& :`까지 붙여넣으세요. `set -e`가 켜진 SSH에서도 실패 후 다음 명령에서 `$?`로 원래 종료 코드를 확인합니다.

```bash
{{BASH_ERROR_HELPERS}}
project=demo-city
environment=prod
channel=stable
app_version=2.4.0
platform=linux-x64
package_folder="upload-${project}-${app_version}-${environment}-${channel}-${platform}"
package_root='/dt'
package_inbox="$package_root/store/ftp-inbox"
package_account={{PACKAGE_ACCOUNT}}
package_run=
unset package_intake_confirmation package_job package_confirmation package_rollback_confirmation

uedt_package_step() {
  local stage=$1 answer= rc=0
  case "$stage" in
    intake) answer=${package_intake_confirmation:-}; unset package_intake_confirmation ;;
    approve) answer=${package_job:-}; unset package_job ;;
    promote) answer=${package_confirmation:-}; unset package_confirmation ;;
    rollback) answer=${package_rollback_confirmation:-}; unset package_rollback_confirmation ;;
  esac
  package_log=$(mktemp -- "$HOME/uedt-package-$stage.XXXXXXXX.log" 2>/dev/null) || {
    rc=$?
    UEDT_EXIT_CODE=$rc
    uedt_error "$stage" "$rc" - '홈에 작업 로그를 만들 수 없습니다.'
    return "$rc"
  }
  if [[ $stage == values ]]; then
    package_run=$(mktemp -d -- "$HOME/.uedt-package.XXXXXXXX" 2>>"$package_log") || rc=$?
  fi
  if [[ $rc == 0 ]]; then
    uedt_package_run "$stage" "$answer" >"$package_log" 2>&1 || rc=$?
  fi
  if [[ $rc == 0 ]]; then
    printf 'OK stage=%s log=%s\n' "$stage" "$package_log"
  else
    uedt_error "$stage" "$rc" "$package_log"
  fi
  UEDT_EXIT_CODE=$rc
  return "$rc"
}

uedt_package_run() {
  python3 - "$1" "$2" "$package_run" "$$" "$package_account" "$package_root" \
    "$project" "$environment" "$channel" "$app_version" "$platform" "$package_folder" "$package_inbox" <<'PY'
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import stat
import subprocess
import sys

stage, answer, run, shell, account, root, project, env, channel, version, platform, folder, inbox = sys.argv[1:]
fields = ("projectId", "environment", "channel", "version", "platform")
target = [project, env, channel, version, platform]
release = "/".join(target)
track = "/".join([project, env, channel, platform])
flags = ["--project-id", project, "--environment", env, "--channel", channel, "--platform", platform]
base = Path(root)
store = base / "store"
ftp = Path(inbox)
server = base / "publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
config = base / "config/server.json"
inputs = [shell, account, root, folder, target, inbox]
state_file = Path(run) / "state.json"

def require(condition, message):
    if not condition:
        sys.exit(message)

def unique_fields(pairs):
    result, keys = {}, set()
    for key, value in pairs:
        folded = key.casefold()
        require(folded not in keys, "JSON의 중복 필드를 확인하세요. " + key)
        keys.add(folded)
        result[key] = value
    return result

def document(path):
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_fields)

def protected(path, kind):
    info = path.lstat()
    require(kind(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o022,
            "파일 종류·소유자·그룹/기타 쓰기 권한을 확인하세요. " + str(path))
    return info

def command(*args):
    sys.stdout.flush()
    result = subprocess.run([str(server), *args, "--config", str(config)], stdout=subprocess.PIPE)
    sys.stdout.buffer.write(result.stdout)
    sys.stdout.buffer.flush()
    if result.returncode:
        sys.exit(result.returncode if result.returncode > 0 else 128 - result.returncode)
    output = result.stdout.decode("utf-8")
    start = re.search(r"^{", output, re.M)
    require(start is not None, "서버 로그에서 JSON 결과를 확인하세요.")
    return json.loads(output[start.start():])

def package_metadata(directory, digest, verify_zip):
    protected(directory, stat.S_ISDIR)
    sidecar = directory / "release.json"
    protected(sidecar, stat.S_ISREG)
    with sidecar.open("rb") as stream:
        raw = stream.read(1024 * 1024 + 1)
    require(0 < len(raw) <= 1024 * 1024, "release.json 크기를 확인하세요.")
    meta = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_fields)
    require([meta[key] for key in fields] == target, "release.json의 대상이 값 블록과 다릅니다.")
    require(meta["packageSha256"].lower() == digest, "release.json의 SHA-256이 승인한 ZIP과 다릅니다.")
    name = meta["packageFile"]
    require(name == Path(name).name and re.fullmatch(r"[^/\\:]+\.zip", name, re.I), "ZIP 이름을 확인하세요.")
    archive = directory / name
    require(protected(archive, stat.S_ISREG).st_size == meta["packageSize"], "ZIP 크기가 다릅니다.")
    if verify_zip:
        actual = hashlib.sha256()
        with archive.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                actual.update(chunk)
        require(actual.hexdigest() == digest, "ZIP 파일의 SHA-256이 다릅니다.")
    return hashlib.sha256(raw).hexdigest()

def inspect_job(receipt):
    job = command("inspect", receipt["jobId"])
    require(job["id"] == receipt["jobId"] and
            Path(job["source"]) == store / "incoming" / ("ftp-" + receipt["uploadId"]),
            "서버 작업이 이번 FTP 접수와 다릅니다.")
    return job

def check_publication(receipt, job):
    require(job["state"] == "published", "이번 FTP 작업의 게시 상태를 확인하세요.")
    published = document(store / "releases" / release / "publication.json")
    require(published["jobId"] == receipt["jobId"] and published["packageSha256"].lower() == receipt["sha256"],
            "게시 기록의 작업 ID 또는 ZIP 해시가 이번 접수와 다릅니다.")

def recommendation():
    result = command("promotion", "inspect", *flags)
    require(result["track"] == track and type(result["revision"]) is int and result["revision"] >= 0,
            "트랙과 revision을 확인하세요.")
    return [result["recommendedRelease"], result["revision"]]

def change_recommendation(selected, revision, reason):
    parts = selected.split("/")
    require(len(parts) == 5 and [parts[0], parts[1], parts[2], parts[4]] == [project, env, channel, platform],
            "권장판 대상이 이번 접수의 트랙과 다릅니다.")
    result = command("promote", *flags, "--version", parts[3], "--expected-revision", str(revision), "--reason", reason)
    require(result["track"] == track and result["recommendedRelease"] == selected,
            "서버 권장판 결과를 확인하세요.")
    return [selected, result["revision"]]

def save(state):
    temporary = state_file.with_suffix(".next")
    with temporary.open("w", encoding="utf-8") as stream:
        json.dump(state, stream)
    os.replace(str(temporary), str(state_file))

def run_stage():
    require(os.getuid() != 0 and pwd.getpwuid(os.getuid()).pw_name == account,
            "지정한 비root 운영 계정의 Bash에서 실행하세요.")
    require(run, "값 블록부터 실행하세요.")
    protected(Path(run), stat.S_ISDIR)
    if stage == "values":
        require(not state_file.exists(), "값 블록 전체를 다시 붙여넣으세요.")
        require(all(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}", value) for value in target + [folder])
                and platform in ("linux-x64", "windows-x64"), "대상 값과 FTP 폴더 이름을 확인하세요.")
        require(Path(document(config)["root"]) == ftp.parent == store and ftp.name == "ftp-inbox",
                "서버 설정의 저장소가 FTP 경로와 다릅니다.")
        state = {"inputs": inputs, "intakeStarted": False}
        save(state)
        print(release + " " + str(ftp / folder))
        return
    protected(state_file, stat.S_ISREG)
    state = document(state_file)
    require(state["inputs"] == inputs, "값 블록 이후 대상이 바뀌었습니다. 값을 확인하고 처음부터 실행하세요.")
    require(Path(document(config)["root"]) == store, "서버 설정의 저장소가 FTP 경로와 다릅니다.")
    if stage == "intake":
        require(not state["intakeStarted"], "이미 접수를 시도했습니다. 원래 로그와 작업 상태를 확인하세요.")
        match = re.fullmatch(r"접수 " + re.escape(folder) + r" ([0-9A-Fa-f]{64})", answer)
        require(match is not None, "이번 FTP 완료 폴더와 승인한 ZIP의 SHA-256을 새로 입력하세요.")
        digest = match[1].lower()
        directory = ftp / folder
        metadata_digest = package_metadata(directory, digest, verify_zip=True)
        require(len(list(directory.iterdir())) == 2, "완료 폴더에 ZIP과 release.json 두 파일만 두세요.")
        state["intakeStarted"] = True
        save(state)
        result = command("release", "intake-ftp", "--source", str(directory))
        require(result["state"] == "pending" and result["originalRemoved"] and not result["preservedAt"] and
                re.fullmatch("[0-9a-f]{24}", result["jobId"]) and re.fullmatch("[0-9a-f]{32}", result["uploadId"]),
                "접수 결과가 pending 상태인지와 원본 보존 위치를 확인하세요.")
        receipt = {"jobId": result["jobId"], "uploadId": result["uploadId"], "releaseId": release,
                   "sha256": digest, "metadataSha256": metadata_digest}
        job = inspect_job(receipt)
        require(job["state"] == "pending" and job["snapshot"], "접수한 작업의 스냅샷을 확인하세요.")
        require(package_metadata(Path(job["snapshot"]), digest, verify_zip=False) == metadata_digest,
                "접수 스냅샷의 release.json이 승인한 반입물과 다릅니다.")
        state["receipt"] = receipt
        print(json.dumps(receipt))
    else:
        receipt = state.get("receipt")
        require(receipt and receipt["releaseId"] == release, "이번 접수 기록이 없습니다. 접수 로그를 확인하세요.")
        print(json.dumps(receipt))
        if stage == "approve":
            require(answer == receipt["jobId"], "입력한 작업 ID가 이번 접수와 다릅니다.")
            job = inspect_job(receipt)
            if job["state"] != "published":
                require(job["state"] in ("pending", "publishing") and job["snapshot"], "승인할 스냅샷을 확인하세요.")
                require(package_metadata(Path(job["snapshot"]), receipt["sha256"], verify_zip=True) == receipt["metadataSha256"],
                        "작업 스냅샷의 release.json이 이번 접수와 다릅니다.")
                result = command("approve", receipt["jobId"])
                require(result["releaseId"] == release and result["jobId"] == receipt["jobId"] and
                        result["metadata"]["packageSha256"].lower() == receipt["sha256"], "게시 결과가 접수 기록과 다릅니다.")
                job = inspect_job(receipt)
            check_publication(receipt, job)
        else:
            check_publication(receipt, inspect_job(receipt))
            if stage == "preview":
                require("promotion" not in state, "이번 권장판 지정이 이미 끝났습니다. 확인 또는 복구로 진행하세요.")
                state["preview"] = recommendation()
                require(state["preview"][0] != release, "현재 권장판이 이미 이 버전입니다. 기존 승격 기록을 확인하세요.")
            elif stage == "promote":
                prior = state.get("preview")
                require(prior and "promotion" not in state and answer == "승격 " + release,
                        "현재 권장판을 조회하고 이번 릴리스 ID를 확인하세요.")
                require(recommendation() == prior, "조회 뒤 권장판 또는 revision이 바뀌었습니다. 다시 조회하세요.")
                state["promotion"] = change_recommendation(release, prior[1], "정확한 버전 설치·실행 검증 완료")
            elif stage in ("rollback-preview", "rollback"):
                previous = state.get("preview", [None])[0]
                require(previous and "promotion" in state and "restored" not in state,
                        "이전 권장판 또는 이번 승격 기록이 없습니다. 운영 책임자에게 인계하세요.")
                require(recommendation() == state["promotion"], "권장판 또는 revision이 바뀌었습니다. 운영 책임자에게 인계하세요.")
                print("복구 대상: " + previous)
                if stage == "rollback":
                    require(state.get("rollbackPreview") == state["promotion"] and answer == "복구 " + previous,
                            "복구 조회를 실행하고 이전 릴리스 ID를 확인하세요.")
                    state["restored"] = change_recommendation(previous, state["promotion"][1], "승격 후 문제 확인 · 이전 권장판 복구")
                else:
                    state["rollbackPreview"] = state["promotion"]
            elif stage == "verify":
                expected = state.get("restored") or state.get("promotion")
                require(expected and recommendation() == expected, "현재 권장판 또는 revision이 이번 기록과 다릅니다.")
                projects = command("overview", "--section", "projects", "--format", "json")["projects"]["data"] or []
                require(any(row["track"] == track and row["recommendedRelease"] == expected[0]
                            for item in projects for row in item["tracks"]), "overview에서 권장판을 확인할 수 없습니다.")
            else:
                sys.exit("단계 이름을 확인하세요.")
    save(state)

try:
    run_stage()
except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
    sys.exit(str(error))
PY
}

uedt_package_step values && :
```

### 1단계 · 개발 PC에서 준비하고 FTP로 전송

UE 패키징을 끝낸 개발자가 Developer 런처의 `prepare-package`로 패키징 폴더 또는 ZIP과 프로젝트 프로필을 검사하고 반입물을 만듭니다. Linux 개발 PC 예시는 `./UeDtLauncher.Developer prepare-package --project-profile ./project.json --source ./DemoCity/Linux --version 2.4.0`입니다. Windows PowerShell에서는 개발자 EXE를 호출하고 출력에 `| Out-Host`를 붙입니다. `--project-profile`에는 승인 프로필, `--source`에는 완성한 UE 패키지, `--version`에는 앱 버전을 지정합니다. 생성 위치는 명령 출력에서 확인합니다. 생성된 `package.zip`(또는 `release.json`의 `packageFile`에 적힌 ZIP)과 외부 `release.json`을 그대로 사용합니다. 메타데이터에 있는 프로젝트·환경·채널·버전·플랫폼과 ZIP 이름·크기·SHA-256을 확인합니다. 일반 운영용 Shipping 예시는 `prod/stable`입니다.

FTP 클라이언트에서 **바이너리**를 선택하고 패키징 서버에 `{{SERVER_ACCOUNT}}`로 접속합니다. 값 세팅 결과의 로그에 적힌 `package_inbox/package_folder`에 두 파일만 올립니다. 기본 설치에서는 `/dt/store/ftp-inbox/` 아래입니다. 전송 내역에서 두 파일 모두 완료인지 확인하고 전송을 닫습니다. 실패하면 전송 로그에서 파일 이름·크기와 대상 경로를 확인합니다. [1장 FTP 표](#1-패키징-서버-업데이트)의 제품 업데이트 반입물은 그 장의 폴더를 사용합니다.

운영자는 완료 폴더가 자기 소유이고 inbox와 incoming이 같은 로컬 마운트인지 확인합니다. 1장의 도구 준비와 마찬가지로 완료된 반입물에 다른 계정의 쓰기 권한을 남기지 않습니다. `stat` 또는 `namei`로 확인하고, 그룹·기타 쓰기가 열린 경우 소유자가 링크가 아닌 완료 폴더와 두 파일에만 `chmod go-w`를 적용합니다. 상위 폴더나 다른 소유자의 파일은 운영 관리자에게 확인을 요청합니다. [7장 주의사항](#7-주의사항)

### 2단계 · 접수

이번 전송 완료 내역에서 폴더명을 확인하고 개발자가 승인 전달한 `release.json`의 `packageSha256`을 준비합니다. 확인 입력은 **`접수 폴더명 SHA-256`**입니다. 폴더명과 64자리 해시를 지금 받은 값으로 입력하세요. 예시 폴더명은 `upload-demo-city-2.4.0-prod-stable-linux-x64`입니다.

```bash
{ read -r -p '접수 폴더명 SHA-256 입력: ' package_intake_confirmation || { UEDT_EXIT_CODE=$?; package_intake_confirmation=; uedt_error intake "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step intake && :
```

서버에 접수하기 전에 이번 입력과 값 블록, FTP 폴더의 `release.json` 및 실제 ZIP 해시를 대조합니다. 하나라도 다르면 접수하지 않습니다. `OK stage=intake log=…`이면 로그의 `state: pending`과 마지막 접수 기록의 `uploadId`, `jobId`, `releaseId`, `sha256`을 확인하세요. 다음 단계에서 이 접수 기록을 사용합니다. 소형은 보통 수 초, 큰 ZIP은 해시 검사·복사·압축 검증으로 수 분 이상 걸릴 수 있습니다. 출력은 로그에 저장되므로 프롬프트가 돌아올 때까지 화면이 조용할 수 있습니다. 기다리는 동안 별도 SSH에서 로그나 콘솔 작업 상세를 읽을 수 있습니다.

접수 오류가 나면 완료 파일 누락·이름·크기·해시·소유자·마운트와 `preservedAt`을 확인합니다. 접수 ID나 작업 ID가 남았으면 같은 내용을 다시 전송하기 전에 콘솔 **2 작업 상세**에서 상태를 확인합니다. 접수 명령을 서버에 보낸 뒤에는 같은 실행의 재접수를 막습니다. FTP 완료 폴더명은 서버 이력에 남습니다.

### 3단계 · 승인과 정확한 버전 확인

운영 책임자의 게시 승인을 받은 뒤 이번 접수 로그의 `jobId`를 입력합니다. 입력과 기록이 일치하고 서버 스냅샷의 대상과 실제 ZIP 해시도 일치할 때만 이번 `jobId`를 승인합니다.

```bash
{ read -r -p '접수 로그의 jobId: ' package_job || { UEDT_EXIT_CODE=$?; package_job=; uedt_error approve "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step approve && :
```

`approve`는 게시만 합니다. `OK stage=approve log=…`의 `releaseId`가 값 블록의 대상과 같은지 확인합니다. 작은 패키지는 수 초, 큰 패키지는 압축 해제와 파일별 Manifest 해시·서명으로 수 분 이상 걸릴 수 있습니다. 시간이 길어지면 작업 상태를 조회합니다. 실패하면 로그의 작업 상태, 디스크 여유, 동일 릴리스 ID의 기존 게시 여부를 확인합니다. 이미 게시된 작업은 기록과 동일한 `releaseId`를 확인하고 이어서 검증합니다.

승격 전 개발자는 해당 트랙 권한이 있는 Developer 런처에서 방금 게시한 정확한 버전을 선택해 설치·실행합니다. 앱의 첫 화면, 필수 동작과 종료를 확인하고 실제 결과를 운영자에게 전달합니다.

### 4단계 · 권장판 지정

```bash
uedt_package_step preview && :
```

`OK stage=preview log=…`의 `track`, 현재 `recommendedRelease`와 `revision`을 확인하고 기록합니다. 새 트랙의 revision은 `0`입니다. 이 조회 결과를 다음 명령이 자동으로 사용합니다. 그사이 다른 승격이 있었다면 멈춥니다.

이 가이드의 확인 질문에 `승격 ` 뒤로 프로젝트/환경/채널/버전/플랫폼을 입력합니다. 위 예시의 전체 입력은 `승격 demo-city/prod/stable/2.4.0/linux-x64`입니다. Enter로 비워 두면 권장판을 바꾸지 않습니다. 서버의 직접 `promote` 명령은 추가 질문 없이 입력한 revision과 현재 revision을 대조합니다.

```bash
{ read -r -p '확인한 릴리스 ID를 승격 뒤에 입력: ' package_confirmation || { UEDT_EXIT_CODE=$?; package_confirmation=; uedt_error promote "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step promote && :
```

보통 수 초 후 `OK stage=promote log=…`가 나오면 로그의 `recommendedRelease`가 대상인지 확인합니다. 확인이 비었거나 revision이 충돌하면 같은 SSH 세션에서 4단계 조회부터 다시 실행합니다. 현재 권장판을 검토하고 승격 대상을 다시 입력하세요.

### 5단계 · 서버와 등록 PC에서 확인

```bash
uedt_package_step verify && :
```

보통 수 초 후 `OK stage=verify log=…`가 나오면 로그의 `recommendedRelease`와 overview 프로젝트 트랙의 권장 버전을 확인합니다. 확인 오류가 나면 요청 트랙과 현재 권장판을 대조합니다.

등록 PC 담당자는 해당 트랙 접근 권한이 있는 {{VERSION}} 런처에서 프로젝트 목록을 새로 읽고 권장 버전이 앱 버전과 일치하는지 확인합니다. 앱을 정상 종료한 상태에서 설치 또는 업데이트하고 실행합니다. 내려받는 시간은 패키지 크기와 전송 속도에 따라 달라집니다. 성공 시 설치·실행 결과와 로그 경로를 기록합니다. 권장판이 보이지 않거나 설치에 실패하면 PC의 프로젝트·환경·채널·플랫폼과 연결 진단의 등록 권한, 설치 결과와 로그 경로를 확인합니다.

### 6단계 · 문제가 있을 때 이전 권장판 복구

운영 책임자가 복구를 승인하면 같은 SSH 세션에서 아래 조회를 실행합니다. 4단계에서 기록한 이전 `recommendedRelease`가 있어야 하고, 서버의 현재 권장판과 revision은 이번 승격 결과와 일치해야 합니다. 이미 다른 승격이 있었거나 이전 권장판이 없으면 작업을 중단하고 운영 책임자에게 인계합니다.

```bash
uedt_package_step rollback-preview && :
```

`OK stage=rollback-preview log=…`에서 현재 권장판과 **복구 대상**을 확인합니다. 확인 입력은 **`복구 이전-릴리스-ID`**로, 로그의 이전 릴리스 ID 전체를 넣습니다. 예를 들어 이전 버전이 2.3.0이면 `복구 demo-city/prod/stable/2.3.0/linux-x64`입니다.

```bash
{ read -r -p '복구 뒤에 이전 릴리스 ID 입력: ' package_rollback_confirmation || { UEDT_EXIT_CODE=$?; package_rollback_confirmation=; uedt_error rollback "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step rollback && :
```

복구는 현재 revision으로 이전 버전을 다시 승격합니다. 보통 수 초 뒤 `OK stage=rollback log=…`에서 `recommendedRelease`가 이전 릴리스인지 확인하세요. 복구 오류가 나면 revision 변경이나 이전 버전의 보관 여부를 확인하고 운영 책임자에게 인계합니다.

```bash
uedt_package_step verify && :
```

`OK stage=verify log=…`의 overview에서 이전 버전이 권장판인지 확인합니다. 등록 PC의 목록을 새로 읽어 같은 이전 버전이 보이는지 확인하세요. 이 작업은 서버 권장판을 바꿉니다. 이미 설치된 PC는 운영 책임자의 안내에 따라 확인합니다.
