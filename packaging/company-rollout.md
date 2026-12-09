# {{TITLE}}

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

{{EXAMPLE_NOTE}}

전송 담당자는 승인 채널의 `SHA256SUMS.txt`를 받아 자산 폴더에서 `sha256sum --strict --check SHA256SUMS.txt`를 실행합니다. 모든 파일이 OK일 때 진행합니다. 실패하면 승인 원본에서 다시 받으세요.

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->

## 1. 패키징 서버 업데이트

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-server-rhel84.tar.gz`, `ue-dt-server-rhel84.tar.gz.sha256` | 패키징 서버 | `{{SERVER_ACCOUNT}}` | `{{SERVER_INBOX}}` |
| `ue-dt-launcher-{{VERSION}}-linux-x64.zip`, `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` | 패키징 서버 | `{{SERVER_ACCOUNT}}` | `{{SERVER_INBOX}}` |
| `ue-dt-launcher-{{VERSION}}-windows-x64.zip`, `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` | 패키징 서버 | `{{SERVER_ACCOUNT}}` | `{{SERVER_INBOX}}` |

3D 앱의 ZIP과 `release.json`은 [8장의 전용 FTP 폴더](#8-3d-앱-패키지-올리기와-등록)로 보냅니다.

서버 운영 계정으로 로그인하고 홈에서 실행합니다. 승인한 서버 번들 사본의 경로는 <code>{{APPROVED_ARCHIVE}}</code>입니다.

### 2단계 · 값 세팅과 서버 도구 준비

SSH에 접속할 때마다 이 값 블록을 먼저 실행하세요. 직전 설정을 비우면 활성 게시본과 매니페스트가 일치하는 직전 설정 하나를 찾습니다. 후보 개수가 다르면 로그의 목록을 확인해 지정하세요.

```bash
{{SERVER_VALUES}}
```

입력에 사용할 번들은 운영 계정만 쓸 수 있는 승인된 사본에 둡니다. 도구는 홈의 버전·번들 해시별 폴더에 준비합니다. 승인 번들의 해시 목록과 폴더 전체를 대조합니다. 추가 모듈이나 `__pycache__`가 있거나 기존 파일과 권한이 다르면 곧바로 중단하며 기존 폴더를 그대로 남깁니다. 운영 책임자가 기존 폴더를 다른 이름으로 보관한 뒤 다시 준비하세요.

```bash
(
  set +e
  umask 077
{{SERVER_READ}}
  log=$(mktemp -- "$HOME/.uedt-tool-prepare.XXXXXXXX.log") || {
    printf 'FAIL stage=prepare rc=1 log=-\n'
    exit 1
  }
  (
    set -euo pipefail
    umask 077
    target={{TOOLS_DIR}}
    work=$(mktemp -d -- "$HOME/.uedt-tools.XXXXXXXX")
    trap 'rm -f -- "$work/archive" "$work/tools/update-site.py" "$work/tools/site_values.py" "$work/tools/SHA256SUMS"; if [[ -d "$work/tools" ]]; then rmdir -- "$work/tools"; fi; rmdir -- "$work"' EXIT
    cp -- "$archive" "$work/archive"
    printf '%s  %s\n' '{{SERVER_SHA}}' "$work/archive" | sha256sum --strict --check
    mkdir -- "$work/tools"
    tar -xzf "$work/archive" -C "$work/tools" --no-same-owner --no-same-permissions --strip-components=1 ue-dt-server-rhel84/update-site.py ue-dt-server-rhel84/site_values.py
    tar -xOzf "$work/archive" ue-dt-server-rhel84/SHA256SUMS |
      awk '$2 == "update-site.py" || $2 == "site_values.py" { if (seen[$2]++) exit 1; print }
           END { if (length(seen) != 2) exit 1 }' > "$work/tools/SHA256SUMS"
    chmod 600 -- "$work/tools/update-site.py" "$work/tools/site_values.py" "$work/tools/SHA256SUMS"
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
      if [[ ${#entries[@]} -ne 3 ]]; then
        printf '기존 도구 폴더의 파일 목록이 승인본과 다릅니다 · %s\n' "$target" >&2
        exit 1
      fi
      for name in update-site.py site_values.py SHA256SUMS; do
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
  ) >"$log" 2>&1
  rc=$?
  if (( rc == 0 )); then
    printf 'OK stage=prepare log=%q\n' "$log"
  else
    printf 'FAIL stage=prepare rc=%s log=%q\n' "$rc" "$log"
  fi
  exit "$rc"
)
```

### 3단계 · 반영 전 상태 확인

```bash
{{PREFLIGHT}}
```

등록 상태 표의 **관리자 검토 대상**을 관리자에게 전달합니다. 마지막 줄의 ✅와 로그를 확인합니다.

### 4단계 · 서버 반영

```bash
{{APPLY}}
```

이 한 줄만 실행합니다. 버전·해시·대상을 확인하고 진행을 승인합니다. 키 백업 암호는 요청할 때 입력합니다. ✅ 확인 후 암호화한 키 백업을 승인된 외부 저장소에 보관합니다. 중단 후 재시도할 때는 같은 값과 진행 기록을 사용합니다.

### 5단계 · 반영 결과 확인

```bash
{{VERIFY}}
```

✅이면 활성 게시본·실행 서비스·두 OS 권장판·PC 권한 점검을 통과했습니다. 새 SSH 세션이면 값 블록부터 실행하세요.

운영 책임자가 원복을 승인하면 같은 운영 계정에서 다음 한 줄을 단독 실행합니다. 이전 게시본과 실행 서비스가 일치하는지 로그를 확인합니다.

```bash
{{ROLLBACK}}
```

## 2. 패키징 서버 초기 세팅

1. 인프라 관리자는 서버의 Rocky/RHEL 8.4 x86-64, /dt의 로컬 XFS, 비root 운영 계정과 사용자 systemd·linger, 공개 nginx 및 승인된 origin을 준비합니다. 운영 계정 홈과 반입 폴더는 운영 계정만 쓸 수 있게 합니다. 1장의 서버 번들과 해시를 FTP 바이너리로 반입합니다.
2. 운영 계정 Bash에서 다음 블록으로 승인된 번들 사본을 풀고 내부 해시를 확인합니다. 이미 있는 폴더는 보존하고 출력된 경로를 확인합니다.

```bash
(
  set -euo pipefail
  umask 077
  [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" ]]
  archive="$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz"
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
)
```

3. 풀린 폴더의 company-dt-setup.conf에서 승인된 publicUrl, signingKeyId, operatorUser, legacyProbe와 nginx 공존 모드를 확인합니다. 아래 명령에서 정상 설치와 관리자 인계서 경로를 확인하세요. 공간·포트·권한 오류는 check의 안내대로 조치합니다.

```bash
(
  cd -- "$HOME/uedt-bundle/release-{{VERSION}}/ue-dt-server-rhel84" &&
  ./dt-setup.sh check --config company-dt-setup.conf &&
  ./dt-setup.sh install --config company-dt-setup.conf &&
  ./dt-setup.sh admin-request --config company-dt-setup.conf
)
```

4. nginx 관리자는 인계서의 서명 경로·백업·적용 절차를 승인된 nginx 설정에 반영하고 nginx -t와 reload 결과를 확인합니다. 운영자는 설치 번들의 verify로 공개·loopback 확인 결과를 확인합니다.

```bash
(
  cd -- "$HOME/uedt-bundle/release-{{VERSION}}/ue-dt-server-rhel84" &&
  ./dt-setup.sh verify --config company-dt-setup.conf
)
```

5. 서버 콘솔의 등록 프로필 발급에서 승인한 프로젝트·에디션을 선택하고 생성된 company-enrollment.json을 신규 PC 담당자에게 승인 채널로 전달합니다. 기존 DT와 두 OS 런처 트랙은 서명된 ZIP과 .release.json을 운영 절차대로 접수, 승인 및 각각 권장판으로 승격합니다. 등록 요청은 4장과 6장의 승인 절차를 사용합니다.

## 3. 런처 Linux 업데이트

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-{{VERSION}}-linux-x64.zip`, `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` | 패키징 서버 | {{SERVER_ACCOUNT}} | {{SERVER_INBOX}} · 1장의 파일 |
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

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. FAIL이면 표시된 단계와 로그를 확인합니다. 공유 경로 안내가 나오면 표시된 권한 수정 명령을 해당 소유자가 실행하거나 관리자에게 요청한 뒤 다시 확인합니다.

## 4. 런처 Linux 처음 세팅

1. 전송 담당자는 승인된 launcher-linux-x64.zip과 등록 프로필 company-enrollment.json을 Linux 등록 계정의 홈 uedt-upload에 FTP 바이너리로 반입합니다. x86-64, glibc 2.28 이상, Python 3, unzip, readelf가 필요합니다.
2. 등록 계정 Bash에서 경로와 운영자가 배정한 고유 PC 이름을 확인합니다. 아래 예시에서 PC 이름을 바꿉니다. 압축을 푼 뒤 실행 파일·내부 해시·등록 프로필을 확인합니다.

```bash
upload="$HOME/uedt-upload"
install_dir="$HOME/uedt-launcher"
config="$install_dir/launcher.config.json"
profile="$install_dir/company-enrollment.json"
launcher="$install_dir/UeDtLauncher"
request_dir="$HOME/uedt-enrollment"
pc_name=demo-linux-pc
```

```bash
(
  set -euo pipefail
  umask 077
  if [[ -z ${upload:-} || -z ${install_dir:-} || -z ${profile:-} || -z ${config:-} ||
        -z ${launcher:-} || -z ${request_dir:-} || -z ${pc_name:-} ]]; then
    printf '%s\n' '값 세팅 블록부터 실행'
    exit 2
  fi
  [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" ]]
  for path in "$install_dir" "$config" "$profile" "$request_dir"; do
    if [[ -e "$path" || -L "$path" ]]; then
      printf '기존 경로를 보존하세요 · %s\n' "$path" >&2
      exit 1
    fi
  done
  [[ -f "$upload/launcher-linux-x64.zip" && -f "$upload/company-enrollment.json" ]]
  work=$(mktemp -d -- "$HOME/uedt-linux-setup.XXXXXXXX")
  cp -- "$upload/launcher-linux-x64.zip" "$work/"
  cd -- "$work"
  printf '%s  launcher-linux-x64.zip\n' '{{LINUX_SHA}}' | sha256sum --strict --check
  unzip -q launcher-linux-x64.zip
  sha256sum --strict --check launcher-linux-x64.tar.gz.sha256
  read -r sha _ < launcher-linux-x64.tar.gz.sha256
  mkdir -- "$install_dir" || exit 1
  (set -o noclobber; cat -- "$upload/company-enrollment.json" >"$profile") || exit 1
  python3 ./install-linux-portable.py --archive ./launcher-linux-x64.tar.gz --sha256 "$sha" \
    --install-dir "$install_dir" --config "$config" --enrollment-profile "$profile"
)
```

3. 이름이 사용자와 맞는지 확인한 뒤 요청을 만듭니다. 표시된 .enroll.json 한 개를 서버 운영자에게 전달합니다.

```bash
"$launcher" enroll prepare --profile "$profile" --name "$pc_name" --output "$request_dir"
```

4. 서버 운영자는 출처와 IP/CIDR를 확인하고 ~/uedt-enroll에 요청을 둡니다. 서버 Bash에서 아래 줄을 단독 실행한 뒤 **14 신규 PC 등록**에서 요청과 승인된 DT 및 런처 트랙을 선택합니다. 공개키 지문과 권한을 확인하고 승인하세요.

```bash
/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer console --config /dt/config/server.json
```

5. 승인 통보 후 같은 Linux 계정에서 등록을 마치고 온라인 진단 후 승인 DT를 실행합니다. 실패하면 설정·권한·네트워크를 확인한 뒤 해당 단계부터 재시도합니다.

```bash
"$launcher" enroll finish --profile "$profile" --session "$request_dir/enrollment-session.json" --output "$config"
```

```bash
"$launcher" doctor --online --config "$config"
```

```bash
"$launcher" run --config "$config"
```

## 5. 런처 Windows 업데이트

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-{{VERSION}}-windows-x64.zip`, `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` | 패키징 서버 | {{SERVER_ACCOUNT}} | {{SERVER_INBOX}} · 1장의 파일 |
| 기존 PC에 추가 반입할 파일 없음 | Windows PC | {{WINDOWS_ACCOUNTS}} | 기존 등록 바로가기 사용 |

### 2단계 · 업데이트 준비와 재시작

등록 사용자로 로그인하고 기존 바로가기를 엽니다. 트레이 **새 버전 확인**을 눌러 준비 완료를 확인하고 **완전 종료**를 선택합니다. 같은 바로가기로 다시 시작하세요.

### 3단계 · 값 세팅과 확인

Windows PowerShell 5.1에서 해당 PC의 값 블록을 실행합니다. 바로가기가 여러 개면 실제로 다시 시작한 바로가기의 기본 EXE와 등록 설정을 사용합니다.

{{WINDOWS_VALUES}}

아래 확인 블록을 한 번 붙여넣습니다.

```powershell
{{WINDOWS_UPDATE}}
```

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. 실패하면 로그를 확인하세요. 폴더 권한 오류는 관리자가 승인된 prepare-launcher-folder.ps1에서 대상 폴더를 확인한 뒤 조치합니다. PC1이 성공하면 PC2로 진행합니다.

같은 PowerShell의 `$LASTEXITCODE`에서 확인 블록의 종료 코드를 읽을 수 있습니다.

## 6. 런처 Windows 처음 세팅

1. 전송 담당자는 승인된 launcher-win-x64.zip과 company-enrollment.json을 등록 사용자만 쓰는 반입 폴더에 FTP 바이너리로 전달합니다. 실제 실행 사용자로 로그인합니다. 공용 경로를 쓸 경우 관리자가 경로와 필요한 상속 권한을 사전에 확인합니다.
2. PowerShell 5.1에서 반입과 배치 경로를 확인하고 다음 블록을 실행하세요. 새 배치 폴더와 승인 ZIP 해시가 일치할 때만 준비합니다.

```powershell
$Upload = Join-Path $env:USERPROFILE 'uedt-upload'
$Install = Join-Path $env:LOCALAPPDATA 'UE-DT Launcher\portable'
```

```powershell
& {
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
    Start-Process -FilePath (Join-Path $Install 'UeDtLauncher.exe')
}
```

3. **이 PC 등록**에서 배포 대상과 출처 확인을 진행합니다. 운영자가 배정한 고유 PC 이름으로 요청을 만든 뒤 **공개 요청 파일 만들기**에서 나온 .enroll.json만 운영자에게 전달합니다.
4. 서버 운영자가 4장 4단계와 같은 방법으로 요청을 승인하면 같은 Windows 계정에서 **전달 후 등록 확인**을 누릅니다. 등록 완료와 새 바로가기를 확인하세요. 키와 설정은 현재 사용자의 LocalAppData에 보존됩니다.
5. 새 바로가기에서 **연결 진단**과 승인 DT의 설치·실행을 확인합니다. 실패하면 진단 보고서를 보존하고 IP/권한/트랙 및 등록 설정을 확인한 뒤 등록 확인을 반복합니다.

## 7. 주의사항

- 승인 채널에서 받은 외부 SHA-256을 먼저 대조하세요. FTP는 바이너리 모드를 사용하세요. 3D 앱 전송 완료 폴더와 권한은 [8장](#8-3d-앱-패키지-올리기와-등록)에서 확인합니다.
- 서버와 Linux 런처는 비root 계정으로 실행합니다. 전환할 때는 su - 뒤에 승인 계정명을 지정하고 홈인지 확인하세요. SSH를 다시 열면 해당 값 세팅 블록부터 실행합니다.
- 다른 사용자가 쓰는 상위 폴더는 런처가 거부할 수 있습니다. 표시된 폴더만 권한을 정비하고 링크와 소유자를 확인하세요.
- 암호·승인·콘솔 입력을 묻는 명령은 한 줄씩 실행하세요. Linux 업데이트의 괄호 블록 안에서 보관 확인이 나오면 표시된 질문에만 응답합니다.
- 서버 점검 로그는 결과 줄에 표시된 경로와 ~/uedt-update-logs에서 확인하세요. Linux는 홈의 uedt-linux-update 로그와 확인 결과의 log 경로, Windows는 LocalAppData의 uedt-update 폴더와 확인 결과의 log 경로를 확인합니다. 실패 단계·종료 코드·로그 경로를 기록합니다.
- 값 블록, 등록 설정, 키·암호와 현장 로그는 승인된 저장소와 전달 경로에서만 공유하세요. 각 장비에서 승인 DT 실행과 실제 화면·스트리밍·장시간 동작을 확인하세요.

## 8. 3D 앱 패키지 올리기와 등록

**패키징 서버 / `{{SERVER_ACCOUNT}}`의 비root SSH Bash.** 새 SSH 세션마다 먼저 이 값을 설정합니다. 프로젝트 ID, 환경, 채널, 앱 버전, 대상 플랫폼을 개발자가 준비한 `release.json`에 맞춥니다. 마지막 폴더 이름은 이 반입에 처음 사용하는 이름으로 지정합니다. 한 세션에서 한 플랫폼씩 작업합니다.

```bash
project=demo-city
environment=prod
channel=stable
app_version=2.4.0
platform=linux-x64
package_folder="${project}-${environment}-${channel}-${platform}-${app_version}"
package_root='{{PACKAGE_ROOT}}'
package_account='{{SERVER_ACCOUNT}}'
package_dir="$package_root/store/ftp-inbox/$package_folder"
package_server="$package_root/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
package_config="$package_root/config/server.json"
package_release="$project/$environment/$channel/$app_version/$platform"
package_track=(--project-id "$project" --environment "$environment" --channel "$channel" --platform "$platform")
unset package_job package_revision package_confirmation

uedt_package_server() {
  if [[ $(id -u) == 0 || $(id -un) != "$package_account" ]]; then
    printf '운영 계정 %s의 로그인 Bash에서 실행하세요.\n' "$package_account" >&2
    return 2
  fi
  "$package_server" "$@" --config "$package_config"
}

uedt_package_step() {
  local stage=$1 rc=0
  shift
  package_log=$(mktemp -- "$HOME/uedt-package-$stage.XXXXXXXX.log") || {
    printf 'FAIL stage=%s rc=1 log=-\n' "$stage"
    return 1
  }
  if "$@" >"$package_log" 2>&1; then
    printf 'OK stage=%s log=%s\n' "$stage" "$package_log"
  else
    rc=$?
    printf 'FAIL stage=%s rc=%s log=%s\n' "$stage" "$rc" "$package_log"
  fi
  return "$rc"
}

uedt_package_intake() {
  local result rc=0
  [[ $package_folder =~ ^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$ && -d $package_dir && ! -L $package_dir ]] || {
    printf 'FTP 폴더 이름과 링크 여부를 확인하세요.\n' >&2
    return 2
  }
  result=$(uedt_package_server release intake-ftp --source "$package_dir") || rc=$?
  printf '%s\n' "$result"
  [[ $rc == 0 ]] || return "$rc"
  sed -n '/^{/,$p' <<< "$result" | python3 -c 'import json, sys; sys.exit(0 if json.load(sys.stdin)["state"] == "pending" else "접수가 pending 상태가 아닙니다.")'
}

uedt_package_approve() {
  local job
  [[ ${package_job:-} =~ ^[0-9a-f]{24}$ ]] || { printf '접수 로그의 jobId를 확인하세요.\n' >&2; return 2; }
  job=$(uedt_package_server inspect "$package_job") || return
  printf '%s\n' "$job"
  python3 -c '
import json, sys
from pathlib import Path
job = json.load(sys.stdin)
if job["state"] not in ("pending", "publishing") or not job["snapshot"]:
    sys.exit("승인할 작업의 상태와 스냅샷을 확인하세요.")
meta = json.loads((Path(job["snapshot"]) / "release.json").read_text(encoding="utf-8-sig"))
fields = ("projectId", "environment", "channel", "version", "platform")
if "/".join(meta[key] for key in fields) != sys.argv[1]:
    sys.exit("접수 메타데이터가 값 블록의 대상과 다릅니다.")
' "$package_release" <<< "$job" || return
  uedt_package_server approve "$package_job"
}

uedt_package_promote() {
  [[ ${package_revision:-} =~ ^[0-9]+$ && ${package_confirmation:-} == "승격 $package_release" ]] || {
    printf '현재 revision과 승격 확인 문구를 확인하세요.\n' >&2
    return 2
  }
  uedt_package_server promote "${package_track[@]}" --version "$app_version" --expected-revision "$package_revision" --reason '정확한 버전 설치·실행 검증 완료'
}

uedt_package_verify() {
  local report
  report=$(uedt_package_server overview --section projects --format json) || return
  printf '%s\n' "$report"
  python3 -c '
import json, sys
projects = json.load(sys.stdin)["projects"]["data"] or []
if not any(track["recommendedRelease"] == sys.argv[1] for project in projects for track in project["tracks"]):
    sys.exit("overview에서 대상 권장판을 확인할 수 없습니다.")
' "$package_release" <<< "$report"
}
```

### 1단계 · 개발 PC에서 준비하고 FTP로 전송

UE 패키징을 끝낸 개발자가 Developer 런처의 `prepare-package`로 패키징 폴더 또는 ZIP과 프로젝트 프로필을 검사하고 반입물을 만듭니다. Linux 개발 PC 예시는 `./UeDtLauncher.Developer prepare-package --project-profile ./project.json --source ./DemoCity/Linux --version 2.4.0`입니다. Windows PowerShell에서는 개발자 EXE를 호출하고 출력에 `| Out-Host`를 붙입니다. `--project-profile`에는 승인 프로필, `--source`에는 완성한 UE 패키지, `--version`에는 앱 버전을 지정합니다. 생성 위치는 명령 출력에서 확인합니다. 생성된 `package.zip`(또는 `release.json`의 `packageFile`에 적힌 ZIP)과 외부 `release.json`을 그대로 사용합니다. 메타데이터에 있는 프로젝트·환경·채널·버전·플랫폼과 ZIP 이름·크기·SHA-256을 확인합니다. 일반 운영용 Shipping 예시는 `prod/stable`입니다.

FTP 클라이언트에서 **바이너리**를 선택하고, 패키징 서버에 `{{SERVER_ACCOUNT}}`로 접속해 **`{{PACKAGE_ROOT}}/store/ftp-inbox/` 바로 아래의 새 `package_folder`**에 두 파일만 올립니다. 전송 내역에서 두 파일 모두 완료인지 확인하고 전송을 닫습니다. 실패하면 전송 로그에서 파일 이름·크기와 대상 경로를 확인합니다. [1장 FTP 표](#1-패키징-서버-업데이트)의 제품 업데이트 반입물은 그 장의 폴더를 사용합니다.

운영자는 완료 폴더가 자기 소유이고 inbox와 incoming이 같은 로컬 마운트인지 확인합니다. 1장의 도구 준비와 마찬가지로 완료된 반입물에 다른 계정의 쓰기 권한을 남기지 않습니다. `stat` 또는 `namei`로 확인하고, 그룹·기타 쓰기가 열린 경우 소유자가 링크가 아닌 완료 폴더와 두 파일에만 `chmod go-w`를 적용합니다. 상위 폴더나 다른 소유자의 파일은 운영 관리자에게 확인을 요청합니다. [7장 주의사항](#7-주의사항)

### 2단계 · 접수

```bash
uedt_package_step intake uedt_package_intake
```

`OK stage=intake log=…`이면 로그의 `state`가 `pending`인지 확인하고 `uploadId`(FTP 접수 ID)와 `jobId`(승인 작업 ID)를 기록합니다. 소형 패키지는 보통 수 초, 큰 ZIP은 해시 검사·복사·압축 검증으로 수 분 이상 걸릴 수 있습니다. 출력은 로그로 저장되므로 프롬프트가 돌아올 때까지 화면이 조용할 수 있습니다. 기다리는 동안 별도 SSH에서 로그나 콘솔의 작업 상세를 조회할 수 있습니다.

`FAIL`이면 출력 로그에서 완료 파일 누락·이름·크기·해시·소유자·마운트와 `preservedAt`을 확인합니다. 접수 ID나 작업 ID가 남았으면 같은 내용을 다시 전송하기 전에 콘솔 **2 작업 상세**에서 상태를 확인합니다. FTP 완료 폴더명은 접수 이력에 남습니다.

### 3단계 · 승인과 정확한 버전 확인

운영 책임자의 게시 승인을 받은 뒤 접수 로그의 `jobId`를 입력합니다.

```bash
read -r -p '접수 로그의 jobId: ' package_job
```

```bash
uedt_package_step approve uedt_package_approve
```

`approve`는 게시만 합니다. `OK stage=approve log=…`의 `releaseId`가 값 블록의 대상과 같은지 확인합니다. 작은 패키지는 수 초, 큰 패키지는 압축 해제와 파일별 Manifest 해시·서명으로 수 분 이상 걸릴 수 있습니다. 시간이 길어지면 작업 상태를 조회합니다. 실패하면 로그의 작업 상태, 디스크 여유, 동일 릴리스 ID의 기존 게시 여부를 확인합니다. 이미 게시된 작업은 기록과 동일한 `releaseId`를 확인하고 이어서 검증합니다.

승격 전 개발자는 해당 트랙 권한이 있는 Developer 런처에서 방금 게시한 정확한 버전을 선택해 설치·실행합니다. 앱의 첫 화면, 필수 동작과 종료를 확인하고 실제 결과를 운영자에게 전달합니다.

### 4단계 · 권장판 지정

```bash
uedt_package_step preview uedt_package_server promotion inspect "${package_track[@]}"
```

`OK stage=preview log=…`의 `track`, 현재 `recommendedRelease`와 `revision`을 확인합니다. 새 트랙의 revision은 `0`입니다. 정확한 버전 검증 결과를 받은 뒤 이 revision을 입력합니다.

```bash
read -r -p '조회 로그의 revision: ' package_revision
```

이 가이드의 확인 질문에 `승격 ` 뒤로 프로젝트/환경/채널/버전/플랫폼을 입력합니다. 위 예시의 전체 입력은 `승격 demo-city/prod/stable/2.4.0/linux-x64`입니다. Enter로 비워 두면 권장판을 바꾸지 않습니다. 서버의 직접 `promote` 명령은 추가 질문 없이 입력한 revision과 현재 revision을 대조합니다.

```bash
read -r -p "확인하려면 승격 $package_release 입력: " package_confirmation
```

```bash
uedt_package_step promote uedt_package_promote
```

보통 수 초 후 `OK stage=promote log=…`가 나오면 로그의 `recommendedRelease`가 대상인지 확인합니다. revision 충돌이나 다른 오류가 나면 `FAIL` 로그를 확인합니다. 충돌이면 4단계 조회부터 다시 실행해 새 현재 권장판을 검토합니다.

### 5단계 · 서버와 등록 PC에서 확인

```bash
uedt_package_step verify uedt_package_verify
```

보통 수 초 후 `OK stage=verify log=…`가 나오면 로그의 `recommendedRelease`와 overview 프로젝트 트랙의 권장 버전을 확인합니다. `FAIL`이면 로그에서 요청 트랙과 현재 권장판을 대조합니다.

등록 PC 담당자는 해당 트랙 접근 권한이 있는 {{VERSION}} 런처에서 프로젝트 목록을 새로 읽고 권장 버전이 앱 버전과 일치하는지 확인합니다. 앱을 정상 종료한 상태에서 설치 또는 업데이트하고 실행합니다. 내려받는 시간은 패키지 크기와 전송 속도에 따라 달라집니다. 성공 시 설치·실행 결과와 로그 경로를 기록합니다. 권장판이 보이지 않거나 설치에 실패하면 PC의 프로젝트·환경·채널·플랫폼과 연결 진단의 등록 권한, 설치 결과와 로그 경로를 확인합니다.
