# {{TITLE}}

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

서버 → Linux → Windows PC1 → PC2 → 현장 확인 → 로그 정리 순서로 진행합니다. 한 단계씩 실행하고 마지막 결과 줄과 로그를 확인하세요.

## 이 PC/서버 값

{{DEVICE_VALUES}}

## 1. 받을 파일과 FTP 전송

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

전송 담당자는 승인 채널의 `SHA256SUMS.txt`를 받아 자산 폴더에서 `sha256sum --strict --check SHA256SUMS.txt`를 실행합니다. 모든 파일이 OK일 때 진행합니다. 실패하면 승인 원본에서 다시 받으세요.

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->

운영자는 FTP 바이너리 모드로 서버 번들과 바로 옆의 `.sha256`, 두 OS 자체 업데이트 ZIP과 각각의 `.release.json`을 운영 계정 홈의 `uedt-upload`에 올립니다. 운영 계정 {{SERVER_ACCOUNT}}으로 직접 접속하거나 계정 전환 시 {{SERVER_LOGIN}}을 단독 실행합니다. 홈에서 진행하세요.

입력에 사용할 번들은 운영 계정만 쓸 수 있는 승인된 사본에 둡니다. 도구는 홈의 버전·번들 해시별 폴더에 준비합니다. 승인 번들의 해시 목록과 폴더 전체를 대조합니다. 추가 모듈이나 `__pycache__`가 있거나 기존 파일과 권한이 다르면 곧바로 중단하며 기존 폴더를 그대로 남깁니다. 운영 책임자가 기존 폴더를 다른 이름으로 보관한 뒤 다시 준비하세요.

```bash
(
  set +e
  umask 077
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
    cp -- {{SERVER_ARCHIVE}} "$work/archive"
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

{{SERVER_VALUES}}

## 2. 서버 반영 전 상태 확인

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

```bash
python3 -I -B {{TOOLS_DIR}}/update-site.py preflight --site-values {{SERVER_FILE}}
```

등록 상태 표와 ✅ 및 로그 경로를 확인하세요. **관리자 검토 대상**에 나온 ID는 관리자에게 확인을 요청합니다. ❌이면 로그의 실패 단계를 확인하세요.

## 3. 서버 한 줄 반영

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

```bash
python3 -I -B {{TOOLS_DIR}}/update-site.py apply --site-values {{SERVER_FILE}}
```

명령 한 줄을 단독 실행합니다. 미리보기에서 버전·SHA·대상을 확인한 뒤 승인하세요. 서명 키 백업 암호는 화면이 요청할 때 별도로 두 번 입력하고, 백업 검증 요청이 나오면 다시 입력합니다. ✅와 로그 경로를 확인하세요. ❌이면 같은 값 파일을 보관하고 로그와 진행 기록을 확인하세요. 성공하면 암호화한 키 백업을 승인된 외부 저장소에도 보관합니다.

## 4. 서버 반영 후 상태 확인

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

```bash
python3 -I -B {{TOOLS_DIR}}/update-site.py verify --site-values {{SERVER_FILE}}
```

✅와 로그 경로가 나오면 활성 서버·두 OS 권장판·등록 PC 권한 점검을 통과했습니다. ❌이면 실패 단계를 확인하세요.

## 5. Linux 런처

{{LINUX_ACCOUNT}}으로 직접 로그인하거나 {{LINUX_LOGIN}}을 단독 실행합니다. 승인된 Linux ZIP의 해시를 확인하고 계정 홈의 새 `uedt-linux-release` 폴더에 풉니다.

{{LINUX_VALUES}}

```bash
"$HOME/uedt-linux-release/uedt-update" --apply --verify --site-values {{LINUX_FILE}}
```

`OK active=… doctor=ok log=…`에서 대상 버전을 확인하세요. `FAIL stage=… rc=… log=…`이면 단계와 로그를 확인합니다. `log=-`이면 표준 오류의 안내를 확인하세요. 계정이나 홈이 맞지 않으면 로그인 셸에서 다시 실행합니다.

- 운영 계정이 보호하는 런처 파일과 전용 직속 폴더를 사용합니다.
- root 소유 sticky 공유 상위 폴더 아래에서도 위 조건을 적용합니다.
- 그 밖의 공유 쓰기 상위 폴더에서는 `--allow-shared-dir`를 지정해도 실행 전에 `FAIL stage=launcher rc=1 log=-`가 나옵니다.
- stderr 안내에 따라 상위 폴더의 쓰기 권한을 정비하거나 보호된 경로로 옮기세요. 설치 관리자가 안전을 확인한 경로에서는 런처를 직접 실행할 수 있습니다.

## 6. Windows PC1 → PC2

각 PC에서 해당 장비 계정으로 로그인합니다. 기존 등록 바로가기에서 열고 트레이의 **새 버전 확인**을 누릅니다. 준비가 끝나면 **완전 종료**하고 같은 바로가기로 다시 시작하세요. 승인된 일반용 ZIP의 해시를 확인하고 새 폴더에 풉니다. 그 폴더에서 Windows PowerShell 5.1을 열고 해당 PC의 확인 줄을 실행하세요.

{{WINDOWS_COMMANDS}}

`OK active=… doctor=ok log=…`에서 대상 버전을 확인하고 다음 PC로 이동하세요.

### 서버형 PC의 폴더 권한 점검과 조치

`FAIL stage=acl`이면 관리자에게 승인 ZIP의 `prepare-launcher-folder.ps1` 준비 블록 실행을 요청하세요. 관리자가 준비를 마치면 해당 PC에서 확인 명령을 다시 실행합니다. 그 외 실패는 표시된 단계와 로그를 확인하세요.

## 7. 현장 확인

서버 담당자는 `verify`의 로그 위치를 기록합니다. 각 PC 담당자는 활성판과 온라인 진단 결과를 기록하고 승인된 DT를 실행해 화면과 장시간 동작을 확인합니다. 오류가 있으면 실패 단계·종료 코드·로그 경로를 남기고 다음 장비 진행을 멈추세요.

## 서버 원복

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

운영 책임자가 원복을 승인한 뒤 운영 계정 홈에서 실행합니다. 사용자 서비스가 이전 게시본과 일치하는지 결과 줄과 로그를 확인하세요.

```bash
python3 -I -B {{TOOLS_DIR}}/update-site.py rollback --version '{{VERSION}}' --sha256 '{{SERVER_SHA}}'
```

{{WINDOWS_RECOVERY}}

## 8. 점검 로그 정리

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

서버 점검 기록의 보관 여부를 확인한 뒤 운영 계정 홈에서 실행합니다. 결과의 보관 위치와 실패 단계를 확인하세요.

```bash
"$HOME/bin/uedt-clean-logs"
```
