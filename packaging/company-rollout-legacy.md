# {{TITLE}}

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

{{EXAMPLE_NOTE}}

> [!IMPORTANT]
> SSH를 새로 열거나 계정을 바꾸면 해당 장비의 값 세팅부터 실행하세요. 같은 세션에서 한 단계씩 실행하고 끝줄의 `OK` 또는 `✅`를 확인하세요. 실패하면 오류 묶음을 복사해 전달하세요.

{{ROLLOUT_CHANGES}}

<!-- contents:begin -->
<!-- contents:end -->

전송 담당자는 승인 채널의 `SHA256SUMS.txt`를 받아 자산 폴더에 둡니다. 해당 폴더의 Bash에서 아래 두 줄 중 하나를 실행하세요. 일부 점검은 목록에서 실제로 대조한 파일이 하나 이상 있어야 `OK`입니다. `다름`이 나오면 진행을 멈추고 목록과 자산을 승인 원본에서 다시 받으세요.

- 전체 자산을 받은 경우 `if sha256sum --strict --check --status SHA256SUMS.txt 2>/dev/null; then printf 'OK\n'; else printf '다름\n'; fi`
- 일부 자산만 받은 경우 `if sha256sum --strict --check --status --ignore-missing SHA256SUMS.txt 2>/dev/null; then printf 'OK\n'; else printf '다름\n'; fi`

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->

## 1. 패키징 서버 업데이트

> 🟦 **패키징 서버 · `{{SERVER_ACCOUNT}}` · FTP 반입 · 서버와 런처 권장판 갱신**

{{SERVER_LOGIN}}

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

**[FTP 클라이언트 → 패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!IMPORTANT]
> 처음 FTP로 반입할 때 표의 폴더마다 2개씩, 총 6개가 전송 완료되어야 합니다.

서버 Bash가 필요한 경우에만 아래 로그인 안내를 따르세요.

{{SERVER_LOGIN}}

| 묶음 | 최초 FTP 업로드 폴더 | 파일 | 전송 완료 | 뒤에서 하는 작업 |
|---|---|---|---:|---|
| 서버 | `{{SERVER_FTP_HOME}}/` | `ue-dt-server-rhel84.tar.gz`, `ue-dt-server-rhel84.tar.gz.sha256` | 2개 | 운영자가 2단계 도구로 승인 번들을 확인합니다. |
| Linux 런처 업데이트 | <code>{{TRANSFER_ROOT}}/ue-dt-launcher-{{VERSION}}-linux-x64/</code> | `ue-dt-launcher-{{VERSION}}-linux-x64.zip`, `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` | 2개 | 운영자가 2단계 사본 준비 블록을 실행하면 도구가 홈에 복사합니다. |
| Windows 런처 업데이트 | <code>{{TRANSFER_ROOT}}/ue-dt-launcher-{{VERSION}}-windows-x64/</code> | `ue-dt-launcher-{{VERSION}}-windows-x64.zip`, `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` | 2개 | 운영자가 2단계 사본 준비 블록을 실행하면 도구가 홈에 복사합니다. |

런처 전용 폴더가 없으면 표의 경로에 OS별 폴더를 만들고 해당 두 파일을 바이너리로 올리세요. 이미 홈에 6개를 올렸다면 홈 파일을 보관하고 런처 4개를 표의 전용 폴더에 전송하세요.

3D 앱의 ZIP과 `release.json`은 [8장의 전용 FTP 폴더](#8-3d-앱-패키지-올리기와-등록)로 보냅니다.

서버 운영 계정으로 로그인하고 홈에서 실행합니다. 승인한 서버 번들 사본의 경로는 <code>{{APPROVED_ARCHIVE}}</code>입니다.

### 2단계 · 값 세팅과 서버 도구 준비

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

{{SERVER_LOGIN}}

서버 운영 계정의 로그인 Bash에서 Python 3와 GNU tar, coreutils를 준비합니다. 아래 첫 블록은 승인 번들의 외부 SHA-256과 필요한 파일의 내부 해시를 확인합니다. 새 서버도 이 블록을 먼저 실행합니다. 승인 경로가 다르면 첫 줄의 `archive`를 바꿉니다. 기존 도구 폴더가 변조되었거나 권한이 다르면 운영 책임자가 그 폴더를 다른 이름으로 보관한 뒤 다시 실행합니다.

```bash
(
  umask 077
  archive=${server_setup_archive:-{{ARCHIVE_VALUE}}}
  log=$(mktemp -- "${HOME:?로그인 홈에서 실행하세요.}/.uedt-tool-prepare.XXXXXXXX.log") || { printf '%s\n' '단계: prepare · 종료 코드: 1 · 원인: 홈에 로그를 만들 수 없습니다.' >&2; exit 1; }
  env -u BASH_ENV bash -euo pipefail -s -- "$archive" {{TOOLS_DIR}} >"$log" 2>&1 <<'UEDT_PREPARE'
    umask 077
    archive=$1 target=$2
    [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" && $(realpath -e -- "$HOME") == "$HOME" ]] || { echo '비root 운영 계정의 홈을 확인하세요.'; exit 1; }
    [[ $archive = /* && -f $archive && ! -L $archive && -O $archive && $(realpath -e -- "$archive") == "$archive" ]] || { echo '운영 계정 소유의 승인 번들 절대 경로를 확인하세요.'; exit 1; }
    command -v python3 >/dev/null
    work=$(mktemp -d -- "$HOME/.uedt-tools.XXXXXXXX")
    names=({{TOOLS_MEMBERS}})
    cleanup() {
      rm -f -- "$work/archive" "$work/subset" "$work/tools/SHA256SUMS" "${names[@]/#/$work/tools/}"
      if [[ -d $work/tools ]]; then rmdir -- "$work/tools"; fi
      rmdir -- "$work"
    }
    trap cleanup EXIT
    cp -- "$archive" "$work/archive"
    (cd -- "$work" && printf '%s  archive\n' '{{SERVER_SHA}}' | sha256sum --strict --check)
    mkdir -- "$work/tools"
    tar -xzf "$work/archive" -C "$work/tools" --no-same-owner --no-same-permissions --strip-components=1 "${names[@]/#/ue-dt-server-rhel84/}" ue-dt-server-rhel84/SHA256SUMS
    for name in "${names[@]}" SHA256SUMS; do [[ -f $work/tools/$name && ! -L $work/tools/$name ]]; done
    (cd -- "$work/tools" && for name in "${names[@]}"; do awk -v name="$name" '$2 == name {print}' SHA256SUMS; done) >"$work/subset"
    mv -- "$work/subset" "$work/tools/SHA256SUMS"
    chmod 600 -- "$work/tools/"*
    (cd -- "$work/tools" && printf '%s  SHA256SUMS\n' '{{MANIFEST_HASH}}' | sha256sum --strict --check && sha256sum --strict --check SHA256SUMS)
    if [[ ! -e $target && ! -L $target ]]; then
      mv -T -n -- "$work/tools" "$target"
    fi
    [[ -d $target && ! -L $target && -O $target && $(stat -c %a -- "$target") == 700 ]]
    shopt -s dotglob nullglob
    entries=("$target"/*)
    [[ ${#entries[@]} -eq $((${#names[@]} + 1)) ]] || { printf '%s\n' '기존 도구 폴더의 파일 목록을 확인하세요.'; exit 1; }
    for name in "${names[@]}" SHA256SUMS; do
      [[ -f $target/$name && ! -L $target/$name && -O $target/$name && $(stat -c '%a %h' -- "$target/$name") == '600 1' ]]
    done
    (cd -- "$target" && printf '%s  SHA256SUMS\n' '{{MANIFEST_HASH}}' | sha256sum --strict --check && sha256sum --strict --check SHA256SUMS)
UEDT_PREPARE
  rc=$?
  if ((rc == 0)); then
    printf 'OK stage=prepare log=%s\n' "$log"
  else
    reason='운영 계정·승인 번들·도구 파일을 확인하세요.'
    share=$(mktemp -- "$HOME/.uedt-tool-prepare.XXXXXXXX.share.log") && printf '%s\n' "$reason" >"$share" || share=-
    printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' "단계: prepare   종료 코드: $rc" "원인: $reason" "로그: $share" '===== 끝 =====' >&2
  fi
  exit "$rc"
) && :
```

```text
OK stage=prepare log=/home/uedt-operator/.uedt-tool-prepare.ABC12345.log
```

같은 SSH에서 아래 값 블록을 실행합니다. 직전 설정을 비우면 활성 게시본과 매니페스트가 일치하는 직전 설정 하나를 찾습니다. 후보가 여러 개면 로그를 확인해 지정하세요.

```bash
account={{ACCOUNT_VALUE}}
archive={{ARCHIVE_VALUE}}
previous_config={{PREVIOUS_VALUE}}
previous_version={{PREVIOUS_SERVER_VERSION}}
ftp_inbox={{FTP_INBOX_VALUE}}
{{SERVER_VALUES}}
```

FTP 전송을 모두 마친 뒤 운영자가 이 사본 준비 블록을 실행합니다. 도구가 두 전용 폴더의 런처 파일 4개를 해시로 대조해 홈의 `uedt-upload`에 사본을 둡니다. `OK stage=stage-launchers`를 확인하세요. 같은 이름의 홈 파일이 다른 해시로 이미 있으면 기존 파일을 따로 보관한 뒤 다시 실행하세요.

```bash
{{STAGE_LAUNCHERS}}
```

### 3단계 · 반영 전 상태 확인

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

{{SERVER_LOGIN}}

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{PREFLIGHT}}
```

등록 상태 표의 **관리자 검토 대상**을 관리자에게 전달합니다. 마지막 줄의 ✅와 로그를 확인합니다.

### 4단계 · 서버 반영

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!WARNING]
> 서버 반영 승인과 키 백업 암호 입력을 요청할 때는 이 블록만 실행하세요.

{{SERVER_LOGIN}}

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{APPLY}}
```

이 블록만 실행합니다. 버전·해시·대상을 확인하고 진행을 승인합니다. 키 백업 암호는 요청할 때 입력합니다. ✅ 확인 후 암호화한 키 백업을 승인된 외부 저장소에 보관합니다. 중단 후 재시도할 때는 같은 값과 진행 기록을 사용합니다.

### 5단계 · 반영 결과 확인

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

{{SERVER_LOGIN}}

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{VERIFY}}
```

✅이면 활성 게시본·실행 서비스·두 OS 권장판·PC 권한 점검을 통과했습니다. 새 SSH 세션이면 값 블록부터 실행하세요.

### 6단계 · 이전 서버 게시본 복구

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!CAUTION]
> 운영 책임자의 복구 승인 후에만 실행하세요.

{{SERVER_LOGIN}}

운영 책임자가 원복을 승인하면 같은 운영 계정에서 다음 블록을 단독 실행합니다. 이전 게시본과 실행 서비스가 일치하는지 로그를 확인합니다.

```bash
{{ROLLBACK}}
```

## 2. 패키징 서버 초기 세팅

> 🟩 **패키징 서버 · `{{SERVER_ACCOUNT}}` 및 nginx 관리자 · 신규 설치 · 연결 확인 · 등록 준비**

{{SERVER_LOGIN}}

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 인프라 관리자는 서버의 Rocky/RHEL 8.4 x86-64, /dt의 로컬 XFS, 비root 운영 계정과 사용자 systemd·linger, 공개 nginx 및 승인된 origin을 준비합니다. 운영 계정 홈과 반입 폴더는 운영 계정만 쓸 수 있게 합니다. 1장의 서버 번들과 해시를 FTP 바이너리로 반입합니다.
### 1단계 · 번들과 내부 해시 확인

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

{{SERVER_LOGIN}}

운영 계정의 로그인 Bash에서 아래 값 블록을 실행한 뒤 [1장 2단계](#2단계--값-세팅과-서버-도구-준비)의 첫 블록으로 승인 도구를 준비합니다. 같은 창에서 돌아와 두 번째 블록을 실행하면 승인 번들 사본을 풀고 내부 해시를 확인합니다. 이미 있는 폴더는 보존합니다. 성공 로그에서 설정 파일 경로를 확인하세요.

```bash
server_setup_archive="$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz"
```

```bash
{{EXTRACT}}
```

### 2단계 · 서버 설치와 관리자 인계

**[패키징 서버 · `{{SERVER_ACCOUNT}}` 및 nginx 관리자]**

> [!IMPORTANT]
> 설치 성공 후 관리자 인계서를 nginx 관리자에게 전달하세요.

{{SERVER_LOGIN}}

풀린 폴더의 `company-dt-setup.conf`에서 승인된 `publicUrl`, `signingKeyId`, `operatorUser`와 `legacyProbe`를 지정합니다. 정적 배포가 없고 지정한 점검 URL이 404인 새 서버는 `nginxMode`를 `cutover`로 지정합니다. 기존 정적 배포를 병행할 때는 `coexist`와 기존 점검 URL을 사용합니다. 아래 명령에서 정상 설치와 관리자 인계서 경로를 확인하세요. 공간·포트·권한 오류는 check의 안내대로 조치합니다.

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{SERVER_SETUP}}
```

### 3단계 · nginx 반영과 연결 확인

**[패키징 서버 · nginx 관리자 → `{{SERVER_ACCOUNT}}`]**

> [!IMPORTANT]
> nginx 관리자가 반영을 마친 뒤 운영 계정으로 돌아와 검증하세요.

{{SERVER_LOGIN}}

nginx 관리자는 인계서의 서명 경로·백업·적용 절차를 승인된 nginx 설정에 반영하고 nginx -t와 reload 결과를 확인합니다. 운영자는 설치 번들의 verify로 공개·loopback 확인 결과를 확인합니다.

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{{SERVER_VERIFY}}
```

### 4단계 · 새 PC 등록 준비

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

{{SERVER_LOGIN}}

서버 콘솔의 등록 프로필 발급에서 승인한 프로젝트·에디션을 선택하고 생성된 company-enrollment.json을 신규 PC 담당자에게 승인 채널로 전달합니다. 기존 DT와 두 OS 런처 트랙은 서명된 ZIP과 .release.json을 운영 절차대로 접수, 승인 및 각각 권장판으로 승격합니다. 등록 요청은 4장과 6장의 승인 절차를 사용합니다.

## 3. 런처 Linux 업데이트

> 🟧 **Linux PC · `{{LINUX_ACCOUNT}}` · 기존 등록에서 활성 런처 갱신 · 온라인 확인**

{{LINUX_LOGIN}}

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요. 대화형 Bash에서 실패 직후 `$?`로 원래 종료 코드를 확인합니다.

### 1단계 · FTP 바이너리 전송

**[FTP 클라이언트 → 패키징 서버 / Linux PC · `{{SERVER_ACCOUNT}}` / `{{LINUX_ACCOUNT}}`]**

Linux PC에 로그인해 다음 단계로 진행할 때 아래 안내를 따르세요.

{{LINUX_LOGIN}}

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-{{VERSION}}-linux-x64.zip`, `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` | 패키징 서버 | {{SERVER_ACCOUNT}} | 1장의 Linux FTP 폴더 |
| 기존 PC에 추가 반입할 파일 없음 | Linux PC | {{LINUX_ACCOUNT}} | 기존 등록 유지 |

### 2단계 · 값 세팅

**[Linux PC · `{{LINUX_ACCOUNT}}`]**

{{LINUX_LOGIN}}

등록 계정의 로그인 Bash에서 실행합니다. 기본 런처와 기존 등록 설정 파일을 지정하세요.

이 블록은 가이드에 포함된 확인 도구를 같은 Bash에 준비합니다. 승인한 기본 런처와 등록 설정의 경로만 확인하세요. 기존 PC에서 추가 파일을 반입할 필요 없이 3단계까지 실행합니다.

```bash
{{LINUX_VALUES}}
```

### 3단계 · 업데이트 및 확인

**[Linux PC · `{{LINUX_ACCOUNT}}`]**

> [!IMPORTANT]
> 계속 설치할 때만 보관 대상 파일을 확인한 뒤 질문에 응답하세요.

{{LINUX_LOGIN}}

대화형 Bash에서 아래 블록만 붙여넣습니다. 별도 파일 목록이 나타나면 보관할 파일을 확인하고, 계속 설치할 때만 질문에 `y`를 입력하세요. 첫 실행이 성공하면 두 번째 실행에서 후보를 활성화합니다.

```bash
{{LINUX_UPDATE}}
```

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. 공유 경로 안내가 나오면 표시된 권한 수정 명령을 해당 소유자가 실행하거나 관리자에게 요청한 뒤 다시 확인합니다.

이전 런처가 만든 전용 업데이트 폴더에 그룹·기타 쓰기 권한이 있으면 이 블록이 해당 쓰기 권한만 없애고 경로를 표시합니다.

다운로드가 끊기면 같은 블록을 다시 실행합니다. 런처는 검증 가능한 위치부터 이어받습니다. 디스크 공간이 부족하면 해당 볼륨의 여유 공간을 확보한 뒤 재시도합니다.

1.2.2부터 설치된 3D 앱의 버전·경로·용량을 조회할 수 있습니다. 위 등록 계정에서 2단계 값 세팅을 실행한 뒤 아래 블록을 사용하세요. 합계에 이전 버전 보관 폴더가 포함됩니다. 일부를 읽지 못하면 확인된 용량과 읽기 제한 경로를 표시합니다.

```bash
{{LINUX_INSTALLED_APPS}}
```

이 PC의 휴대용 런처를 제거할 때는 같은 등록 계정에서 2단계 값 세팅을 실행한 뒤 아래 블록을 사용하세요. 1.1.5~1.2.1 기본 실행 파일에서도 검증된 활성 슬롯으로 동작합니다. 계획을 확인한 뒤 `제거`를 입력하면 실행합니다. 설치된 3D 앱과 확인·지원 로그는 기본으로 남깁니다. 서버 등록은 남으므로 정리가 필요하면 결과에 표시된 PC 이름을 운영 관리자에게 전달하세요.

```bash
{{LINUX_UNINSTALL}}
```

## 4. 런처 Linux 처음 세팅

> 🟪 **Linux PC 및 패키징 서버 · `{{LINUX_ACCOUNT}}` → `{{SERVER_ACCOUNT}}` → `{{LINUX_ACCOUNT}}` · 신규 설치 · 등록 · 첫 실행**

{{LINUX_LOGIN}}

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

**[FTP 클라이언트 → Linux PC · `{{LINUX_ACCOUNT}}`]**

{{LINUX_LOGIN}}

전송 담당자는 승인된 `launcher-linux-x64.zip`과 운영자가 출처를 확인해 전달한 `company-enrollment.json`을 비root 등록 계정의 홈 `uedt-upload`에 FTP 바이너리로 반입합니다. x86-64, glibc 2.28 이상, Python 3, readelf가 필요합니다.

반입을 마친 뒤 Linux PC 등록 계정 Bash에서 아래 한 줄을 실행해 반입 폴더와 파일, 데이터 폴더의 그룹·기타 쓰기 권한을 미리 제거합니다.

```bash
( umask 077; err=0
  chk_d() { local p=$1 mk=$2 m; [[ -e $p || -L $p ]] || { [[ $mk == 1 ]] && mkdir -m 700 -- "$p" || { printf '폴더 없음: %s\n' "$p" >&2; err=1; return 1; }; }; [[ ! -L $p && -d $p ]] || { printf '링크 또는 폴더 아님: %s\n' "$p" >&2; err=1; return 1; }; [[ -O $p ]] || { printf '소유자 다름(관리자 요청): %s\n' "$p" >&2; err=1; return 1; }; m=$(stat -c %a -- "$p") || { err=1; return 1; }; (( (8#$m & 8#022) == 0 )) || chmod go-w -- "$p" || { err=1; return 1; }; return 0; }
  chk_f() { local p=$1 mh m h; [[ -e $p || -L $p ]] || { printf '반입 파일 없음: %s\n' "$p" >&2; err=1; return 1; }; [[ ! -L $p && -f $p ]] || { printf '링크 또는 일반 파일 아님: %s\n' "$p" >&2; err=1; return 1; }; [[ -O $p ]] || { printf '소유자 다름(관리자 요청): %s\n' "$p" >&2; err=1; return 1; }; mh=$(stat -c '%a:%h' -- "$p") || { err=1; return 1; }; m=${mh%:*}; h=${mh#*:}; [[ $h == 1 ]] || { printf '하드 링크 파일(링크 수 %s): %s\n' "$h" "$p" >&2; err=1; return 1; }; (( (8#$m & 8#022) == 0 )) || chmod go-w -- "$p" || { err=1; return 1; }; return 0; }
  if [[ -n ${HOME:-} ]] && chk_d "$HOME" 0; then chk_d "$HOME/.local" 1 && chk_d "$HOME/.local/share" 1; chk_d "$HOME/uedt-upload" 0 && { chk_f "$HOME/uedt-upload/launcher-linux-x64.zip"; chk_f "$HOME/uedt-upload/company-enrollment.json"; }; else err=1; fi; (( err == 0 )) ) && :
```

### 2단계 · 설치 및 등록 요청

**[Linux PC · `{{LINUX_ACCOUNT}}`]**

{{LINUX_LOGIN}}

로그인 Bash에서 첫 줄의 `pc_name`에 운영자가 배정한 실제 PC 이름을 넣고 블록 전체를 한 번 실행하세요. 기본 자리표시값(`demo-linux-pc`)은 그대로 실행하면 거부됩니다. 첫 줄의 설치 경로와 설정 경로를 확인하세요. 공개 가이드는 사용자 홈을 기본으로 제시하고 회사 가이드는 지정된 설치 경로를 전달합니다.

```bash
{{LINUX_INSTALL}}
```

승인 ZIP과 내부 아카이브를 확인한 뒤 설치하고 요청 파일 경로와 해시를 표시합니다. 표시된 `.enroll.json`만 운영자에게 전달하세요. 등록 세션과 키는 PC에 보관합니다.

### 3단계 · 서버에서 등록 승인

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!IMPORTANT]
> Linux·Windows PC의 등록 요청을 서버 운영자에게 넘긴 뒤 서버 세션에서 승인합니다.
> **승인된 DT를 선택하고 자동으로 포함되는 런처 업데이트 트랙을 유지하세요.** 요청 OS의 런처 게시본을 [1장](#1-패키징-서버-업데이트)에서 올려 권장판으로 지정해야 기본 런처 확인을 마칠 수 있습니다.

{{SERVER_LOGIN}}

요청 출처와 IP/CIDR를 확인하고 `~/uedt-enroll`에 요청을 둡니다. 서버 Bash에서 아래 블록을 단독 실행한 뒤 **14 신규 PC 등록**을 엽니다. **허용 트랙 번호 또는 직접 입력 (쉼표 구분)**에서 승인된 DT를 고르세요. 번호를 선택하거나 트랙을 직접 입력해도 **런처 업데이트 기본 포함 · ue-dt-launcher:prod:stable**이 적용됩니다. `-launcher`는 입력하지 마세요. 요청 OS 게시본이 보이지 않으면 Windows에서 **기본 런처 확인 대기**로 남을 수 있습니다. **등록 미리보기**에서 공개키 지문과 권한을 확인한 뒤 승인하세요. 이름 충돌 등으로 요청이 거절되면 화면(또는 단일 `client-enroll --request` 출력)의 `UE-DT-ENROLLMENT-REJECTED ...` 한 줄을 새 PC 이름과 함께 PC 사용자에게 전달하세요.

> ⚠️ 새 SSH 접속이면 서버 계정에서 [1장 2단계](#2단계--값-세팅과-서버-도구-준비)의 값 세팅부터 실행하세요.

```bash
{{ENROLL_CONSOLE}}
```

### 4단계 · 같은 명령으로 등록 완료

**[Linux PC · `{{LINUX_ACCOUNT}}`]**

> [!IMPORTANT]
> 승인 통보 후 Linux PC 등록 계정으로 돌아옵니다.

{{LINUX_LOGIN}}

승인 통보 후 아래 블록을 그대로 실행하세요. 2단계에서 저장한 PC 이름을 자동으로 사용하므로 `pc_name`은 비워 둡니다(2단계에서 경로를 바꿨다면 같은 경로만 맞춥니다). SSH 재접속 직후에도 이 블록을 실행하면 기존 요청을 이어갑니다. 승인 대기 또는 등록 권한 확인이 표시되면 운영자에게 승인과 접근 권한을 확인하고 같은 명령을 다시 실행하세요. 거절 통보를 받았다면 아래 **거절 통보를 받았다면** 블록으로 새 이름을 다시 요청하세요.

```bash
{{LINUX_RESUME}}
```

`등록 완료 · 온라인 점검 통과`가 표시되면 승인된 DT를 실행할 수 있습니다.

**거절 통보를 받았다면**

운영자가 서버 콘솔 **14 신규 PC 등록**(또는 단일 `client-enroll --request` 출력)에서 복사해 준 `UE-DT-ENROLLMENT-REJECTED ...` 한 줄과 새로 배정받은 PC 이름을 아래 블록 첫 줄의 `rejection`과 `pc_name`에 넣고 실행하세요. 서명과 기존 요청이 일치할 때만 이전 요청을 초기화하고 새 `.enroll.json`을 만듭니다. 새 `.enroll.json`을 운영자에게 전달해 3단계 승인을 받은 뒤 위 4단계 블록을 실행하세요.

```bash
{{LINUX_REJECT}}
```

### 5단계 · 첫 실행

**[Linux PC · `{{LINUX_ACCOUNT}}`]**

{{LINUX_LOGIN}}

2단계에서 경로를 바꿨다면 아래 첫 줄에도 같은 경로를 지정하세요.

```bash
{{LINUX_RUN}}
```

설치된 앱의 위치와 용량은 [3장의 조회 블록](#3단계--업데이트-및-확인)을 사용하세요.

### 6단계 · 수동 배포한 Linux 앱 넘겨받기

**[Linux PC · `{{LINUX_ACCOUNT}}`]**

> [!CAUTION]
> 기존 앱과 스트리밍을 종료하고 수동 파일의 보관과 대상 미리보기를 마친 뒤 적용하세요.

{{LINUX_LOGIN}}

{{STREAMING_OWNER}} 앱과 스트리밍을 정상 종료하고 런처를 등록한 계정으로 진행합니다. 현재 폴더를 설치 대상 밖에 두세요. 아래 블록에서 대상 경로와 설치 방식을 정합니다. `simple`은 기존 스트리밍 스크립트가 쓰는 고정 폴더에 설치하고, `versioned`는 지정 위치 아래 프로젝트·환경·채널·버전·플랫폼별로 설치합니다. 서비스에서 실제 설치 경로를 확인하세요.

```bash
destination={{STREAMING_DESTINATION}}
layout=simple
```

```bash
{{LINUX_ADOPT_PREVIEW}}
```

대상에 수동 파일이 있으면 런처 안내대로 사용자 파일을 보관하고 폴더를 직접 옮기거나 지웁니다. 대상이 비었는지 다시 미리보기로 확인한 뒤 적용합니다. `--confirm-stopped`를 사용하기 전에 운영자가 호스트에서 스트리밍 스크립트와 서비스의 종료를 확인하세요.

```bash
{{LINUX_ADOPT_APPLY}}
```

```bash
{{LINUX_ADOPT_VERIFY}}
```

설정 교체 중 중단되면 다음 설정 조회가 전환 저널로 원래 설정을 복구합니다. `RECOVERED`의 로그를 확인하세요. 다른 작업의 전환·복구로 조회가 10초 안에 끝나지 않으면 작업이 끝난 뒤 다시 조회합니다. 완료된 저널에 다른 계정으로 접근해 실패하면 전환한 계정으로 점검하세요. 드물게 마지막 확인과 파일 정리 사이에 같은 계정이 파일을 바꾸거나 저널을 읽을 수 없어 계속 실패하면, 보호 기록과 사용자 파일을 보관한 후 문제 설치 폴더를 직접 지우고 다시 설치하세요.

이 PC의 휴대용 런처를 제거해야 하면 등록 계정에서 3장 값 세팅 뒤 [3장의 휴대용 런처 제거 블록](#3단계--업데이트-및-확인)을 사용하세요.

## 5. 런처 Windows 업데이트

> 🟥 **Windows PC · {{WINDOWS_ACCOUNTS}} · 기존 바로가기에서 런처 갱신 · 연결 확인**

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

**[FTP 클라이언트 → 패키징 서버 · `{{SERVER_ACCOUNT}}`]**

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-{{VERSION}}-windows-x64.zip`, `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` | 패키징 서버 | {{SERVER_ACCOUNT}} | 1장의 Windows FTP 폴더 |
| 기존 PC에 추가 반입할 파일 없음 | Windows PC | {{WINDOWS_ACCOUNTS}} | 기존 등록 바로가기 사용 |

### 2단계 · 업데이트 준비와 재시작

**[Windows PC · {{WINDOWS_ACCOUNTS}}]**

> [!IMPORTANT]
> 트레이의 준비 완료를 확인한 뒤 완전 종료하고 같은 바로가기로 다시 시작하세요.

등록 사용자로 로그인하고 기존 바로가기를 엽니다. 트레이 **새 버전 확인**을 눌러 준비 완료를 확인하고 **완전 종료**를 선택합니다. 같은 바로가기로 다시 시작하세요.

### 3단계 · 업데이트 확인

**[Windows PC · {{WINDOWS_ACCOUNTS}}]**

진행 순서 **{{WINDOWS_DEVICES}}**. 등록 계정으로 다시 연 런처의 메인 화면에서 **업데이트 확인**을 누릅니다. 트레이의 같은 버튼도 사용할 수 있습니다. 새 버전으로 처음 시작했을 때 안내가 보이면 그 자리에서 버튼을 누르세요.

결과 창에서 버전 **{{VERSION}}**, 전체 커밋 `{{COMMIT}}`, **활성 슬롯 검증 통과**, **온라인 연결 성공**을 확인합니다. PC별 확인 시각과 지원 ID를 기록합니다. PC1 확인을 마친 뒤 PC2로 진행하세요. 실패하면 결과 창의 다음 조치와 지원 ID를 운영 담당자에게 전달합니다. 폴더 권한 오류는 관리자가 승인된 준비 스크립트로 확인한 뒤 조치합니다.

1.2.2부터 portable 런처의 **설정 → 설치된 3D 앱**에서 버전·설치 경로·용량을 확인할 수 있습니다. **폴더 열기**로 확인할 폴더를 열 수 있습니다. 합계에 이전 버전 보관 폴더가 포함됩니다.

알림 영역 자동 적용은 **설정 → 일반 → 런처 업데이트 자동 적용**에서 켭니다. 기본값은 꺼짐입니다. 켜면 새 런처가 준비되고 진행 작업·대화창·실행 중인 DT 앱이 없을 때 기존 등록 바로가기로 한 번 재시작합니다. 시작 확인에 실패하면 직전 정상판이 실행됩니다.

## 6. 런처 Windows 처음 세팅

> 🟨 **Windows PC · {{WINDOWS_ACCOUNTS}} 및 공용 폴더 관리자 · 신규 배치·등록·첫 실행**
>
> 일반 PC는 1단계로 끝냅니다. 🟧 관리자가 사전에 배치하는 공용 장비는 1단계에서 파일을 받은 뒤 2~5단계를 따릅니다.

### 1단계 · FTP 전송과 일반 PC 처음 설정

**[FTP 클라이언트 → Windows PC · 전송 담당자와 {{WINDOWS_ACCOUNTS}}]**

전송 담당자는 `launcher-win-x64.zip`과 `company-enrollment.json`을 등록 사용자만 쓰는 반입 폴더에 FTP 바이너리로 전달합니다. 공용 관리자 배치용으로는 독립 `prepare-launcher-folder.ps1`도 전달합니다.

{{WINDOWS_FTP}}

일반 PC의 권장 설치 위치는 `%LOCALAPPDATA%\UE-DT-Launcher\Windows`입니다. 등록 계정으로 탐색기에서 ZIP의 **모두 압축 풀기**를 열고, 압축을 풀 대상 칸에 `%LOCALAPPDATA%\UE-DT-Launcher\Windows`를 입력한 뒤 풀린 `UeDtLauncher.exe`를 엽니다. D:·E:의 로컬 NTFS 폴더도 위치 검사를 통과하면 사용할 수 있습니다. 실행 전에 ZIP 해시를 확인하려면 반입 폴더의 Windows PowerShell에서 아래 한 줄을 실행하세요. `다름`이면 승인 원본에서 ZIP을 다시 받으세요.

`if ((Get-FileHash -LiteralPath .\launcher-win-x64.zip -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash -eq '{{WINDOWS_SHA}}') { 'OK' } else { '다름' }`

1. 처음 설정 창에서 표시된 위치를 확인합니다. 거부되면 창에 표시된 경로와 권한 안내를 따릅니다. `company-enrollment.json`을 EXE 옆에 두거나 창에서 관리자가 제공한 파일을 선택하고 **등록 계속**을 누릅니다.
2. 배포 대상과 공개키 SHA-256 지문을 관리자가 알려 준 값과 대조합니다. 배정받은 고유 PC 이름으로 등록 요청을 만들고 **공개 요청 파일 만들기**에서 나온 `.enroll.json` 한 개를 관리자에게 전달합니다. 관리자는 [4장 3단계](#3단계--서버에서-등록-승인)에서 승인합니다. 해당 계정이 같은 후보의 Windows 런처 게시본을 볼 수 있어야 합니다.
3. **전달 후 등록 확인**을 누릅니다. **등록 완료 · 기본 런처 확인 완료**가 표시되면 **바로가기 만들기**를 눌러 바탕 화면과 시작 메뉴의 결과를 각각 확인합니다. 동일 등록의 기존 바로가기를 교체하면 백업 경로가 표시되며, 다른 등록의 같은 이름 바로가기가 있으면 기존 링크는 그대로 두고 폴더 이름을 붙인 새 링크(`DT Launcher (<폴더 이름>).lnk`)를 만들어 두 경로를 함께 보여 줍니다. 그 이름도 이미 사용 중이면 덮지 않고 안내합니다. 바로가기 작업이 실패해도 기본 런처 확인이 끝났으면 **업데이트 확인**을 진행할 수 있습니다.
4. **업데이트 확인**에서 버전 **{{VERSION}}**, 전체 커밋 `{{COMMIT}}`, **신규 설치 · 기본 런처 확인**, **온라인 연결 · 성공**을 확인합니다. 처음 설정 창을 **나중에**로 닫았더라도 기본 런처 확인이 끝난 상태라면 메인 화면의 **업데이트 확인**이 성공할 때 처음 설정도 완료됩니다. 처음 설정이 남아 있는 동안은 런처 자체 업데이트와 자동 적용이 보류되며 트레이와 화면에 보류 이유가 표시됩니다. 1.2.1에서 처음 설정이 남은 PC에 `launcher-base-approval.json` 승인 기록이 이미 있으면 1.2.1 실행 파일에서 처음 설정의 **업데이트 확인**을 먼저 마친 뒤 자체 업데이트로 넘어갑니다(이미 실행 파일만 바꿨다면 승인된 1.2.1 ZIP의 `UeDtLauncher.exe`로 되돌려 완료합니다). 승인 기록이 아직 없다면 새 버전 실행 파일로 교체해 처음 설정을 이어서 완료할 수 있습니다. 다음 시작은 새 바로가기 또는 압축을 푼 EXE에서 합니다. 기본 런처 확인이 대기 중이면 관리자에게 지원 ID를 전달하고 같은 등록에서 **기본 런처 다시 확인**을 누릅니다.

### 2단계 · 값 세팅과 승인 도구 확인

**[Windows 공용 PC · 관리자 또는 {{WINDOWS_ACCOUNTS}}]**

관리자 사전 배치에 사용하는 Windows PowerShell 5.1을 엽니다. 해당 PC의 값 블록에서 반입 폴더·새 배치 경로·등록 계정을 확인하세요. 공유할 경로는 입력 전에 승인받습니다.

{{WINDOWS_SETUP_VALUES}}

아래 블록은 ZIP의 외부 SHA-256과 독립 스크립트의 승인 SHA-256을 대조합니다. 화면에 `OK stage=windows-prepare`가 나온 같은 PowerShell에서 이어서 실행하세요.

```powershell
$UedtInstalled = $null
$UedtPrepare = & {
    $ErrorActionPreference = 'Stop'
    $global:LASTEXITCODE = 1
    try {
        if (!$UedtSetup.Upload -or !$UedtSetup.Install -or !$UedtSetup.Account) { throw '해당 PC의 값 세팅 블록부터 실행하세요.' }
        $zip = Join-Path $UedtSetup.Upload 'launcher-win-x64.zip'
        $source = Join-Path $UedtSetup.Upload 'prepare-launcher-folder.ps1'
        foreach ($path in $zip, $source) {
            $file = Get-Item -LiteralPath $path -Force
            if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '링크 없는 승인 파일을 지정하세요.' }
        }
        if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine '{{WINDOWS_SHA}}') { throw '승인 ZIP SHA-256이 다릅니다.' }
        if ($file.Length -ne {{WINDOWS_PREPARE_SIZE}}) { throw '승인 준비 스크립트 크기가 다릅니다.' }
        $bytes = [IO.File]::ReadAllBytes($source)
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') } finally { $sha.Dispose() }
        if ($hash -ine '{{WINDOWS_PREPARE_SHA}}') { throw '승인 준비 스크립트 SHA-256이 다릅니다.' }
        $text = [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF)
        $tool = [ScriptBlock]::Create($text)
        $global:LASTEXITCODE = 0
        Write-Host 'OK stage=windows-prepare'
        $tool
    } catch {
        $reason = $_.Exception.Message
        $log = [IO.Path]::GetTempFileName()
        [IO.File]::WriteAllText($log, $reason, [Text.UTF8Encoding]::new($false))
        $share = "$log.share.log"
        [IO.File]::WriteAllText($share, '값과 승인 파일 해시를 확인하세요.', [Text.UTF8Encoding]::new($false))
        [Console]::Error.WriteLine("===== 오류 (이 부분을 복사해서 전달) =====`n단계: windows-prepare   종료 코드: 1`n원인: 값과 승인 파일 해시를 확인하세요.`n로그: $share`n===== 끝 =====")
    }
}
```

### 3단계 · 공용 폴더 권한 준비

**[Windows 공용 PC · 관리자]**

> [!WARNING]
> 공용 폴더 권한 준비는 관리자 창에서 실행하세요.

관리자 PowerShell 5.1을 엽니다. 2단계 값 블록의 `Upload`에는 승인 파일이 있는 절대 경로를, `Account`에는 실제 등록 계정을 지정하세요. 같은 창에서 2단계 해시 확인 뒤 아래 명령을 실행합니다. 권한 확인 성공 후 관리자 창을 닫고 등록 사용자 창으로 돌아갑니다.

```powershell
{{WINDOWS_ADMIN_STEP}}
```

### 4단계 · 등록 사용자로 배치하고 시작

**[Windows 공용 PC · {{WINDOWS_ACCOUNTS}}]**

> [!IMPORTANT]
> 관리자 준비를 마쳤다면 등록 사용자 창으로 돌아가세요.

PowerShell 5.1에서 2단계를 실행한 뒤 아래 블록으로 승인 ZIP에서 일반 런처를 배치합니다. 이 블록은 승인 버전·커밋, 실행 파일 경로·해시를 배치 폴더에 함께 기록합니다. 관리자가 준비한 빈 폴더를 사용합니다. 성공하면 다음 블록으로 런처를 시작하세요.

```powershell
{{WINDOWS_INSTALL_STEP}}
```

```powershell
{{WINDOWS_START_STEP}}
```

### 5단계 · PC 등록과 첫 실행

**[Windows 공용 PC · {{WINDOWS_ACCOUNTS}}]**

처음 설정 창의 등록 프로필을 확인하고 **등록 계속**을 누릅니다. 운영자가 배정한 고유 PC 이름으로 요청을 만든 뒤 **공개 요청 파일 만들기**에서 나온 `.enroll.json` 한 개를 운영자에게 전달합니다.

서버 운영자가 [4장 3단계](#3단계--서버에서-등록-승인)로 승인하면 같은 Windows 계정에서 **전달 후 등록 확인**을 누릅니다. 기본 런처 확인은 관리자 배치 기록의 경로·버전·커밋·SHA-256을 대조합니다. **바로가기 만들기**에서 바탕 화면과 시작 메뉴 결과를 확인하세요. 키와 설정은 현재 사용자의 LocalAppData에 보존됩니다.

**업데이트 확인**을 누릅니다. 결과 창에 버전 **{{VERSION}}**, 전체 커밋 `{{COMMIT}}`, **신규 설치 · 기본 런처 확인**, **온라인 연결 · 성공**이 표시되는지 확인하고 지원 ID를 기록하세요. 창에서 오류가 나면 지원 ID를 전달하세요. PowerShell에서 실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

설치된 DT 앱은 프로그램 화면에서 직접 업데이트하고 실행합니다. Windows 로그인 때 런처를 시작하려면 같은 사용자로 **Win+R**에서 `shell:startup`을 열고 등록이 만든 바로가기를 복사합니다.

## 7. 주의사항

> 🟫 **패키징 서버 · Linux PC · Windows PC · `{{SERVER_ACCOUNT}}` / `{{LINUX_ACCOUNT}}` / {{WINDOWS_ACCOUNTS}} · 로그 정리와 Windows 지원 확인**

{{BOTH_LINUX_LOGINS}}

- 실행 창에서 실패를 보면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.
- 로그를 전달하려면 결과에 표시된 `.share.log` 내용을 확인하고 승인된 전달 채널을 사용하세요. 특수 형식으로 반복된 비밀값 일부가 남을 수 있으므로 전달 전에 키·토큰·비밀번호를 한 번 더 확인하세요.
- 승인 도구를 실행하기 전에 승인 채널에서 받은 외부 SHA-256을 대조하세요. 일반 Windows 첫 설정의 ZIP 확인 방법은 [6장](#6-런처-windows-처음-세팅)에 있습니다. FTP는 바이너리 모드를 사용하세요. 3D 앱 전송 완료 폴더와 권한은 [8장](#8-3d-앱-패키지-올리기와-등록)에서 확인합니다.
- 서버와 Linux 런처는 비root 계정으로 실행합니다. 전환할 때는 su - 뒤에 승인 계정명을 지정하고 홈인지 확인하세요. SSH를 다시 열면 해당 값 세팅 블록부터 실행합니다.
- 다른 사용자가 쓰는 상위 폴더는 런처가 거부할 수 있습니다. 표시된 폴더만 권한을 정비하고 링크와 소유자를 확인하세요.
- 일반 PC는 사용자가 압축을 푼 런처 폴더를 사용합니다. 공용 장비는 관리자가 배치한 폴더를 사용합니다. 런처 EXE와 `launcher-base-approval.json`을 함께 바꾸면 **업데이트 확인**에서 판별할 수 없으므로 두 파일을 직접 바꾸지 마세요.
- 암호·승인·콘솔 입력을 묻는 명령은 한 줄씩 실행하세요. 로그 정리는 표시된 대상과 용량을 확인한 뒤 화면의 질문에 응답합니다.
- 서버 점검 로그는 결과 줄에 표시된 경로와 ~/uedt-update-logs에서 확인하세요. Linux는 홈의 uedt-linux-update 로그와 확인 결과의 log 경로, Windows는 LocalAppData의 uedt-update 폴더와 확인 결과의 log 경로를 확인합니다. 실패 단계·종료 코드·로그 경로를 기록합니다.
- 값 블록, 등록 설정, 키·암호와 현장 로그는 승인된 저장소와 전달 경로에서만 공유하세요. 각 장비에서 승인 DT 실행과 실제 화면·스트리밍·장시간 동작을 확인하세요.

### 1단계 · 로그 정리

**[패키징 서버 · Linux PC · Windows PC · `{{SERVER_ACCOUNT}}` / `{{LINUX_ACCOUNT}}` / {{WINDOWS_ACCOUNTS}}]**

> [!CAUTION]
> 삭제를 실행하기 전에 표시된 대상과 용량을 확인하세요.

{{BOTH_LINUX_LOGINS}}

Linux 런처 로그를 정리하려면 같은 등록 계정에서 3장의 값 세팅을 실행한 뒤 다음 블록을 실행합니다. 대상과 용량을 읽고 삭제할 때만 `y`를 입력하세요.

```bash
{{LINUX_CLEANUP}}
```

패키징 서버에서는 운영 계정으로 `/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer log clean --config /dt/config/server.json`을 실행합니다. 위 Linux 블록은 방금 저장한 값에서 설정 경로를 다시 읽고 검증된 활성 실행 파일로 정리합니다. Windows는 알림 영역 **로그 파일 정리 → 로그 파일 삭제**를 사용합니다. 후보와 용량을 먼저 확인합니다. Portable 런처의 crash 로그는 기본 실행 파일 옆 `logs`에서 확인하며 활성 슬롯으로 실행해도 같은 폴더를 사용합니다. 제품이 허용한 로그만 대상이며 최근 20개 점검 로그, 상태·저널·키 백업·감사 기록·UE 로그는 보존합니다.

### 2단계 · 휴대용 런처 제거 (Windows)

**[Windows PC · {{WINDOWS_ACCOUNTS}}]**

등록한 Windows 계정에서 휴대용 런처를 한 번에 제거할 수 있습니다. 설치된 3D 앱과 확인·지원 로그는 기본으로 남기며, 제거 확인 창에서 체크했을 때만 함께 지웁니다. 관리형(MSI/Agent) 설치에서는 이 화면이 보이지 않습니다.

- **설정 버튼**: 런처의 **설정 → 일반** 맨 아래쪽 **런처 제거**를 누릅니다. **1.2.1 이하로 설치한 뒤 자체 업데이트한 PC**에는 런처 폴더에 제거 파일이 없으므로 이 설정 버튼을 사용합니다.
- **런처 폴더의 제거 파일**: 1.2.2 이상 Windows ZIP으로 설치한 폴더에서 `uninstall-launcher.cmd`를 두 번 눌러 같은 제거 확인 창을 엽니다.
- 제거를 확인하면 런처 창과 알림 영역 아이콘이 정상 종료되고 작은 결과 창에서 **완료 / 일부 남음 / 시작 거부**를 확인합니다. 일부 남으면 남은 파일을 쓰는 프로그램을 닫은 뒤 결과 창의 **다시 시도**를 누르세요.
- 결과 창에 표시되는 임시 사본(약 90MB)은 창을 닫은 뒤 직접 지워도 되며, 다음 런처 실행 또는 제거 때 자동으로 정리됩니다.
- 서버 등록은 남습니다. 정리가 필요하면 확인 창이나 결과 창에 표시된 **등록 PC 이름**을 복사해 운영 관리자에게 전달하세요.

Linux PC 제거는 3장 값 세팅 뒤 [3장의 휴대용 런처 제거 블록](#3단계--업데이트-및-확인)을 사용하세요.

### 3단계 · 부록 — Windows 지원 확인

**[Windows PC · {{WINDOWS_ACCOUNTS}}]**

지원 담당자가 정밀 확인을 요청한 Windows PC에서 등록 사용자 Windows PowerShell 5.1을 사용합니다. 승인 활성 EXE와 등록 설정의 절대 경로를 각각 `$active`, `$config`에, 승인 버전과 전체 커밋을 `$version`, `$commit`에 지정한 뒤 한 줄을 실행합니다. 결과의 슬롯과 온라인 상태, 지원 ID, 종료 코드를 전달하세요.

```powershell
& $active --powershell update-check --expect $version --commit $commit --config $config | ForEach-Object { ConvertFrom-Json $_ }
```

## 8. 3D 앱 패키지 올리기와 등록

> ⬛ **패키징 서버 · 개발 PC · 등록 PC · `{{SERVER_ACCOUNT}}` 및 해당 PC 사용자 · FTP 반입 · 승인 · 권장판 지정**

{{SERVER_LOGIN}}

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · 값 세팅과 FTP 반입

**[패키징 서버 및 개발 PC · `{{SERVER_ACCOUNT}}` 및 개발 사용자]**

{{SERVER_LOGIN}}

**패키징 서버 / `{{SERVER_ACCOUNT}}`의 비root SSH Bash.** 새 반입마다 이 블록 전체를 실행합니다. 프로젝트 ID, 환경, 채널, 앱 버전, 플랫폼을 개발자가 준비한 `release.json`에 맞추고 이번에만 사용할 FTP 폴더명을 지정합니다. 이후 확인과 복구까지 같은 SSH 세션을 사용합니다. `OK stage=values`의 로그에 적힌 대상과 경로를 확인하세요. 이 절차는 해당 세션의 보호된 홈 폴더에 작업 기록을 남깁니다. 세션이 끊기면 기존 단계 로그와 서버 작업 상태를 운영 책임자와 대조한 뒤 이어갈 방법을 정합니다.

[1장 2단계](#2단계--값-세팅과-서버-도구-준비)의 첫 블록으로 승인 도구를 준비합니다. 단계 명령은 줄 끝의 `&& :`까지 붙여넣으세요. `set -e`가 켜진 SSH에서도 실패 후 다음 명령에서 `$?`로 원래 종료 코드를 확인합니다.

```bash
project=demo-city environment=prod channel=stable
app_version=2.4.0 platform=linux-x64
package_folder="upload-${project}-${app_version}-${environment}-${channel}-${platform}"
package_root='/dt'
package_inbox="$package_root/store/ftp-inbox"
package_account={{PACKAGE_ACCOUNT}} package_answer=
package_run=$(umask 077; mktemp -d -- "${HOME:?로그인 홈에서 실행하세요.}/.uedt-package.XXXXXXXX") || package_run=
{{PACKAGE_VALUES}}
```

#### 개발 PC에서 새 반입물 만들기

UE 패키징을 끝낸 개발자가 Developer 런처의 `prepare-package`로 패키징 폴더 또는 ZIP과 프로젝트 프로필을 검사하고 반입물을 만듭니다. Linux 개발 PC 예시는 `./UeDtLauncher.Developer prepare-package --project-profile ./project.json --source ./DemoCity/Linux --version 2.4.0`입니다. Windows PowerShell에서는 개발자 EXE를 호출하고 출력에 `| Out-Host`를 붙입니다. `--project-profile`에는 승인 프로필, `--source`에는 완성한 UE 패키지, `--version`에는 앱 버전을 지정합니다. 생성 위치는 명령 출력에서 확인합니다. 생성된 `package.zip`(또는 `release.json`의 `packageFile`에 적힌 ZIP)과 외부 `release.json`을 그대로 사용합니다. 메타데이터에 있는 프로젝트·환경·채널·버전·플랫폼과 ZIP 이름·크기·SHA-256을 확인합니다. 일반 운영용 Shipping 예시는 `prod/stable`입니다.

#### ZIP에서 release.json 만들기

프로젝트·트랙·OS·버전별 최종 ZIP을 준비합니다. ZIP 안의 패키지 루트와 그 루트를 기준으로 한 실행 파일 경로를 확인합니다. 파일이 ZIP 최상단에 있으면 `--payload-root .`을 지정합니다. 아래 경로·이름·버전·트랙은 **예시 값**입니다. 승인된 Developer 런처가 있는 개발 PC에서 실행합니다.

Linux Bash 예시입니다. ZIP 안에 `Linux/DemoCity.sh`가 있습니다.

```bash
./UeDtLauncher.Developer release-metadata --zip ./demo-city-linux.zip --project-id demo-city --version 2.4.0 --environment prod --channel stable --platform linux-x64 --payload-root Linux --entry-point DemoCity.sh --output ./release.json && :
```

Windows PowerShell 5.1 예시입니다. ZIP 안에 `Windows/DemoCity.exe`가 있습니다. 출력에 `| Out-Host`를 연결하고 `$LASTEXITCODE`가 `0`인지 확인합니다. OS별로 별도 작업 폴더에서 생성하세요.

```powershell
& '.\UeDtLauncher.Developer.exe' release-metadata --zip '.\demo-city-windows.zip' --project-id demo-city --version 2.4.0 --environment prod --channel stable --platform windows-x64 --payload-root Windows --entry-point DemoCity.exe --output '.\release.json' | Out-Host
```

Linux에서 실행 권한이 필요한 추가 파일은 루트 기준 `--executable-paths`로 지정합니다. 배포 설명이 필요하면 UTF-8 `--notes-file`(최대 64 KiB)을 지정합니다. 생성 경고를 읽고 `release.json`의 프로젝트·환경·채널·버전·플랫폼·루트·진입점과 `packageFile`, `packageSize`, `packageSha256`을 실제 ZIP과 대조합니다. Linux는 `wc -c`와 `sha256sum`, Windows는 `Get-Item`의 `Length`와 `Get-FileHash -Algorithm SHA256`을 사용합니다. ZIP 이름이나 내용이 바뀌면 `release.json`을 다시 생성합니다.

#### FTP로 두 파일 전송

FTP 클라이언트에서 **바이너리**를 선택하고 패키징 서버에 `{{SERVER_ACCOUNT}}`로 접속합니다. 값 세팅 결과의 로그에 적힌 `package_inbox/package_folder`에 원래 이름의 ZIP과 외부 `release.json` 두 파일만 올립니다. 기본 설치에서는 `/dt/store/ftp-inbox/` 아래입니다. 전송 내역에서 두 파일 모두 완료인지 확인하고 연결을 닫습니다. 승인한 폴더명과 ZIP SHA-256을 운영자에게 전달합니다. 실패하면 전송 로그에서 파일 이름·크기와 대상 경로를 확인합니다. [1장 FTP 표](#1-패키징-서버-업데이트)의 제품 업데이트 반입물은 그 장의 폴더를 사용합니다.

운영자는 완료 폴더가 자기 소유이고 inbox와 incoming이 같은 로컬 마운트인지 확인합니다. 1장의 도구 준비와 마찬가지로 완료된 반입물에 다른 계정의 쓰기 권한을 남기지 않습니다. `stat` 또는 `namei`로 확인하고, 그룹·기타 쓰기가 열린 경우 소유자가 링크가 아닌 완료 폴더와 두 파일에만 `chmod go-w`를 적용합니다. 상위 폴더나 다른 소유자의 파일은 운영 관리자에게 확인을 요청합니다. [7장 주의사항](#7-주의사항)

### 2단계 · 접수

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!IMPORTANT]
> FTP 전송이 끝난 폴더와 승인 ZIP의 SHA-256을 확인한 뒤 접수하세요.

{{SERVER_LOGIN}}

이번 전송 완료 내역에서 폴더명을 확인하고 개발자가 승인 전달한 `release.json`의 `packageSha256`을 준비합니다. 확인 입력은 **`접수 폴더명 SHA-256`**입니다. 첫 단어 `접수`도 함께 입력하세요. 폴더명과 64자리 해시를 지금 받은 값으로 입력하세요. 예시 폴더명은 `upload-demo-city-2.4.0-prod-stable-linux-x64`입니다.

```bash
IFS= read -r -p '접수 폴더명 SHA-256 입력: ' package_answer || package_answer=
```

```bash
{{PACKAGE_INTAKE}}
```

서버에 접수하기 전에 이번 입력과 값 블록, FTP 폴더의 `release.json` 및 실제 ZIP 해시를 대조합니다. 하나라도 다르면 접수하지 않습니다. `OK stage=intake log=…`이면 로그의 `state: pending`과 마지막 접수 기록의 `uploadId`, `jobId`, `releaseId`, `sha256`을 확인하세요. 다음 단계에서 이 접수 기록을 사용합니다. 소형은 보통 수 초, 큰 ZIP은 해시 검사·복사·압축 검증으로 수 분 이상 걸릴 수 있습니다. 출력은 로그에 저장되므로 프롬프트가 돌아올 때까지 화면이 조용할 수 있습니다. 기다리는 동안 별도 SSH에서 로그나 콘솔 작업 상세를 읽을 수 있습니다.

접수 오류가 나면 완료 파일 누락·이름·크기·해시·소유자·마운트와 `preservedAt`을 확인합니다. 접수 ID나 작업 ID가 남았으면 같은 내용을 다시 전송하기 전에 콘솔 **2 작업 상세**에서 상태를 확인합니다. 접수 명령을 서버에 보낸 뒤에는 같은 실행의 재접수를 막습니다. FTP 완료 폴더명은 서버 이력에 남습니다.

### 3단계 · 승인과 정확한 버전 확인

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!IMPORTANT]
> 접수한 작업 ID와 같은지 확인한 뒤 승인하세요.

{{SERVER_LOGIN}}

운영 책임자의 게시 승인을 받은 뒤 이번 접수 로그의 `jobId`를 입력합니다. 입력과 기록이 일치하고 서버 스냅샷의 대상과 실제 ZIP 해시도 일치할 때만 이번 `jobId`를 승인합니다.

```bash
IFS= read -r -p '접수 로그의 jobId: ' package_answer || package_answer=
```

```bash
{{PACKAGE_APPROVE}}
```

`approve`는 게시만 합니다. `OK stage=approve log=…`의 `releaseId`가 값 블록의 대상과 같은지 확인합니다. 작은 패키지는 수 초, 큰 패키지는 압축 해제와 파일별 Manifest 해시·서명으로 수 분 이상 걸릴 수 있습니다. 시간이 길어지면 작업 상태를 조회합니다. 실패하면 로그의 작업 상태, 디스크 여유, 동일 릴리스 ID의 기존 게시 여부를 확인합니다. 이미 게시된 작업은 기록과 동일한 `releaseId`를 확인하고 이어서 검증합니다.

승격 전 개발자는 해당 트랙 권한이 있는 Developer 런처에서 방금 게시한 정확한 버전을 선택해 설치·실행합니다. 앱의 첫 화면, 필수 동작과 종료를 확인하고 실제 결과를 운영자에게 전달합니다.

### 4단계 · 권장판 지정

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!WARNING]
> 현재 권장판을 기록하고 대상 릴리스를 확인한 뒤 승격하세요.

{{SERVER_LOGIN}}

```bash
{{PACKAGE_PREVIEW}}
```

`OK stage=preview log=…`의 `track`, 현재 `recommendedRelease`와 `revision`을 확인하고 기록합니다. 새 트랙의 revision은 `0`입니다. 이 조회 결과를 다음 명령이 자동으로 사용합니다. 그사이 다른 승격이 있었다면 멈춥니다.

이 가이드의 확인 질문에 `승격 ` 뒤로 프로젝트/환경/채널/버전/플랫폼을 입력합니다. 위 예시의 전체 입력은 `승격 demo-city/prod/stable/2.4.0/linux-x64`입니다. Enter로 비워 두면 권장판을 바꾸지 않습니다. 서버의 직접 `promote` 명령은 추가 질문 없이 입력한 revision과 현재 revision을 대조합니다.

```bash
IFS= read -r -p '확인한 릴리스 ID를 승격 뒤에 입력: ' package_answer || package_answer=
```

```bash
{{PACKAGE_PROMOTE}}
```

보통 수 초 후 `OK stage=promote log=…`가 나오면 로그의 `recommendedRelease`가 대상인지 확인합니다. 확인이 비었거나 revision이 충돌하면 같은 SSH 세션에서 4단계 조회부터 다시 실행합니다. 현재 권장판을 검토하고 승격 대상을 다시 입력하세요.

### 5단계 · 서버와 등록 PC에서 확인

**[패키징 서버 → 등록 PC · `{{SERVER_ACCOUNT}}` → 해당 PC 등록 사용자]**

{{SERVER_LOGIN}}

```bash
{{PACKAGE_VERIFY}}
```

보통 수 초 후 `OK stage=verify log=…`가 나오면 로그의 `recommendedRelease`와 overview 프로젝트 트랙의 권장 버전을 확인합니다. 확인 오류가 나면 요청 트랙과 현재 권장판을 대조합니다.

등록 PC 담당자는 해당 트랙 접근 권한이 있는 {{VERSION}} 런처에서 프로젝트 목록을 새로 읽고 권장 버전이 앱 버전과 일치하는지 확인합니다. 앱을 정상 종료한 상태에서 설치 또는 업데이트하고 실행합니다. 내려받는 시간은 패키지 크기와 전송 속도에 따라 달라집니다. 성공 시 설치·실행 결과와 로그 경로를 기록합니다. 권장판이 보이지 않거나 설치에 실패하면 PC의 프로젝트·환경·채널·플랫폼과 연결 진단의 등록 권한, 설치 결과와 로그 경로를 확인합니다.

### 6단계 · 문제가 있을 때 이전 권장판 복구

**[패키징 서버 · `{{SERVER_ACCOUNT}}`]**

> [!CAUTION]
> 운영 책임자가 승인하고 이전 권장판과 현재 revision을 확인한 뒤 복구하세요.

{{SERVER_LOGIN}}

운영 책임자가 복구를 승인하면 같은 SSH 세션에서 아래 조회를 실행합니다. 4단계에서 기록한 이전 `recommendedRelease`가 있어야 하고, 서버의 현재 권장판과 revision은 이번 승격 결과와 일치해야 합니다. 이미 다른 승격이 있었거나 이전 권장판이 없으면 작업을 중단하고 운영 책임자에게 인계합니다.

```bash
{{PACKAGE_ROLLBACK_PREVIEW}}
```

`OK stage=rollback-preview log=…`에서 현재 권장판과 **복구 대상**을 확인합니다. 확인 입력은 **`복구 이전-릴리스-ID`**로, 로그의 이전 릴리스 ID 전체를 넣습니다. 예를 들어 이전 버전이 2.3.0이면 `복구 demo-city/prod/stable/2.3.0/linux-x64`입니다.

```bash
IFS= read -r -p '복구 뒤에 이전 릴리스 ID 입력: ' package_answer || package_answer=
```

```bash
{{PACKAGE_ROLLBACK}}
```

복구는 현재 revision으로 이전 버전을 다시 승격합니다. 보통 수 초 뒤 `OK stage=rollback log=…`에서 `recommendedRelease`가 이전 릴리스인지 확인하세요. 복구 오류가 나면 revision 변경이나 이전 버전의 보관 여부를 확인하고 운영 책임자에게 인계합니다.

```bash
{{PACKAGE_VERIFY}}
```

`OK stage=verify log=…`의 overview에서 이전 버전이 권장판인지 확인합니다. 등록 PC의 목록을 새로 읽어 같은 이전 버전이 보이는지 확인하세요. 이 작업은 서버 권장판을 바꿉니다. 이미 설치된 PC는 운영 책임자의 안내에 따라 확인합니다.

## 9. 부록 · Linux 운영 명령 요약

> ⬜ **패키징 서버 · Linux PC · `{{SERVER_ACCOUNT}}` / `{{LINUX_ACCOUNT}}` · 실행 위치별 운영 명령 찾기**

{{BOTH_LINUX_LOGINS}}

{{LINUX_COMMANDS_SUMMARY}}

[linux-slot-values]: #2단계--값-세팅
[linux-slot-update]: #3단계--업데이트-및-확인
[linux-slot-cleanup]: #1단계--로그-정리

설치 방식별 서비스 관리와 전체 명령은 [Linux 운영 명령 전체 설명서](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{{COMMIT}}/docs/operations/linux-commands.md)에서 확인하세요.
