# UE-DT Launcher {{VERSION}} 반영 가이드

> ⚠️ SSH 접속마다 값 블록부터 실행하거나 값 파일을 지정하세요.

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

## 파일 확인

전송 담당자는 승인 채널의 `SHA256SUMS.txt`를 받아 자산 폴더에서 `sha256sum --strict --check SHA256SUMS.txt`를 실행합니다. 모든 파일이 OK일 때 진행합니다. 실패하면 승인 원본에서 다시 받으세요.

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->

## 서버

운영자는 FTP 바이너리 모드로 서버 번들과 바로 옆의 `.sha256`, 두 OS 자체 업데이트 ZIP과 각각의 `.release.json`을 운영 계정 홈의 `uedt-upload`에 올립니다. 운영 계정 {{SERVER_ACCOUNT}}으로 직접 접속하거나 계정 전환 시 {{SERVER_LOGIN}}을 실행합니다. 홈에서 진행하세요.

입력에 사용할 번들은 운영 계정만 쓸 수 있는 승인된 사본에 둡니다. 홈의 새 `uedt-tools` 폴더에 도구를 준비하세요. 출력에서 번들 해시가 OK인지 확인하세요.

```bash
mkdir -m 700 -- "$HOME/uedt-tools" && cp -- {{SERVER_ARCHIVE}} "$HOME/uedt-tools/ue-dt-server-rhel84.tar.gz" && (cd -- "$HOME/uedt-tools" && printf '%s  %s\n' '{{SERVER_SHA}}' 'ue-dt-server-rhel84.tar.gz' | sha256sum --strict --check && tar -xzf ue-dt-server-rhel84.tar.gz --strip-components=1 ue-dt-server-rhel84/update-site.py ue-dt-server-rhel84/site_values.py)
```

{{SERVER_VALUES}}

### 사전 확인

> ⚠️ 새 SSH 접속이면 값 블록부터 실행하거나 값 파일을 지정하세요.

```bash
python3 "$HOME/uedt-tools/update-site.py" preflight --site-values {{SERVER_FILE}}
```

등록 상태 표와 ✅ 및 로그 경로를 확인하세요. **관리자 검토 대상**에 나온 ID는 관리자에게 확인을 요청합니다. ❌이면 로그의 실패 단계를 확인하세요.

### 반영

> ⚠️ 새 SSH 접속이면 값 블록부터 실행하거나 값 파일을 지정하세요.

```bash
python3 "$HOME/uedt-tools/update-site.py" apply --site-values {{SERVER_FILE}}
```

미리보기에서 버전·SHA·대상을 확인한 뒤 승인하세요. 서명 키 백업 암호는 화면에 입력 요청이 나왔을 때 별도로 두 번 입력하세요. ✅와 로그 경로를 확인하세요. ❌이면 같은 값 파일을 보관하고 로그와 진행 기록을 확인하세요.

### 결과 확인

> ⚠️ 새 SSH 접속이면 값 블록부터 실행하거나 값 파일을 지정하세요.

```bash
python3 "$HOME/uedt-tools/update-site.py" verify --site-values {{SERVER_FILE}}
```

✅와 로그 경로가 나오면 활성 서버·두 OS 권장판·등록 PC 권한 점검을 통과했습니다. ❌이면 실패 단계를 확인하세요.

## Linux 일반용 PC

{{LINUX_ACCOUNT}}으로 직접 로그인하거나 {{LINUX_LOGIN}}을 실행하고 홈을 확인하세요. 승인된 Linux ZIP을 계정 홈의 새 `uedt-linux-release` 폴더에 풉니다.

{{LINUX_VALUES}}

```bash
"$HOME/uedt-linux-release/uedt-update" --apply --verify --site-values {{LINUX_FILE}}
```

`OK active=… doctor=ok log=…`에서 대상 버전을 확인하세요. `FAIL`이면 단계와 로그를 확인하세요.

## Windows 일반용 PC

{{WINDOWS_ACCOUNT}}으로 로그인하고 승인된 일반용 ZIP을 새 폴더에 풀어 Windows PowerShell 5.1을 그 폴더에서 엽니다. 트레이에서 새 판을 준비한 뒤 런처를 완전히 닫고 등록 바로가기로 다시 시작하세요.

```powershell
{{WINDOWS_COMMAND}}
```

`OK active=… doctor=ok log=…`에서 대상 버전을 확인하세요. `FAIL stage=acl`이면 관리자에게 승인 ZIP의 `prepare-launcher-folder.ps1` 준비 절차를 요청하세요. 그 외 실패는 표시된 단계와 로그를 확인하세요.
