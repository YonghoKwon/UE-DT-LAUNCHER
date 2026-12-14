# Linux 운영 명령

패키징 서버는 **서버 운영 계정**, 사용자 PC는 **해당 PC를 등록한 계정**으로 Bash에 로그인하세요. 설치·복구 창에서 별도 관리자 작업이 필요한 경우에는 해당 절차에서 인계할 지점을 확인하세요. 제품 명령은 root로 실행하지 않습니다.

## 자주 쓰는 명령

<!-- rollout-linux-commands:start -->
예시 경로와 ID는 실제 배치의 값으로 바꾸세요. 경로 점검의 종료 코드를 바로 다음 명령 `printf '%s\n' "$?"`로 확인하세요. 0이면 같은 Bash에서 명령을 실행하고, 그 외에는 실행 파일과 설정 경로·권한을 확인하세요.

### 1단계 · 패키징 서버 Bash 값 세팅

<!-- guide-role:server -->

서버 운영 계정으로 실행합니다.

```bash
server=/opt/uedt/current/UeDtLauncher.DistributionServer
cfg=/etc/ue-dt-distribution/server.json
test -x "$server" && test -r "$cfg"
```

### 2단계 · Linux PC Bash 값 세팅

<!-- guide-role:linux -->

PC를 등록한 계정으로 실행합니다. 신규 등록 전에는 런처를 실행할 계정에서 `cfg`를 새 설정을 저장할 경로로 지정하세요. 등록 확인으로 설정을 저장한 뒤 같은 경로를 점검하세요.

```bash
launcher="$HOME/uedt/launcher/UeDtLauncher"
cfg="$HOME/uedt/launcher/launcher.config.json"
test -x "$launcher" && test -r "$cfg"
```

### 3단계 · 용도별 명령 찾기

<!-- guide-role:both -->

입력을 묻는 명령은 한 줄씩 실행하고 미리보기 내용을 확인한 뒤 입력하세요. **삭제·원복** 표시가 있는 명령은 해당 작업을 승인받은 경우에 실행하세요.

| 위치·용도 | 명령 예시 | 결과 확인과 주의 |
|---|---|---|
| 서버 · 전체 상태 | `"$server" overview --config "$cfg"` | 프로젝트·자격·등록 PC·접수 상태를 확인합니다. |
| 서버 · 디스크 여유 | `"$server" usage --capacity-only --config "$cfg"` | 여유 공간과 권장 여유 공간을 확인합니다. |
| 서버 · 서비스와 로그 | `systemctl --user status ue-dt-distribution.service` · `journalctl --user -u ue-dt-distribution.service -n 100 --no-pager` | 사용자 unit의 실행 상태와 최근 오류를 확인합니다. crond 방식은 아래 전체 설명서의 서비스 항목을 따릅니다. |
| 서버 · 운영 메뉴 | `"$server" console --config "$cfg"` | 대화형 터미널에서 16 현재 상태, 14 신규 PC 등록, 18 서버 한눈에 보기를 선택합니다. |
| 서버 · 접수 목록 | `"$server" list --config "$cfg"` | 작업 ID와 접수 상태를 확인합니다. |
| 서버 · 접수 상세 | `"$server" inspect "$job" --config "$cfg"` | `job`에 목록의 전체 작업 ID를 넣고 검사 결과와 게시 후보를 확인합니다. |
| 서버 · FTP 게시 **접수 원본 삭제** | `"$server" release accept --source "$folder" --no-promote --config "$cfg"` | 실행 전에 완료 폴더의 절대 경로, ZIP과 `release.json`, 대상 프로젝트·트랙·버전을 대조하고 두 파일의 독립 사본을 FTP 폴더 밖에 보관합니다. 접수가 확정되면 게시 질문 전에 검증한 FTP 원본을 삭제합니다. `y`는 게시만 승인하며, 게시를 취소해도 FTP 원본은 돌아오지 않습니다. |
| 서버 · 권장판 | `"$server" promotion inspect --project-id demo-city --environment prod --channel stable --platform linux-x64 --config "$cfg"` | 권장판과 현재 리비전을 확인합니다. 프로젝트·트랙은 실제 값으로 바꿉니다. |
| 서버 · 등록 PC | `"$server" client list --details --config "$cfg"` | 등록 ID·트랙·허용 주소를 확인합니다. 화면이나 출력을 외부에 전달하기 전에 등록 정보를 검토하세요. |
| 서버 · 제품 로그 정리 **삭제** | `"$server" log clean --config "$cfg"` | 대상과 용량을 확인하고 별도 `y` 입력 뒤 삭제 결과를 확인합니다. 서버 제품 crash 로그용입니다. |
| PC · 등록 요청 | `"$launcher" enroll prepare --profile ./company-enrollment.json --name demo-pc --output ./enroll-request` | 승인된 프로필을 사용합니다. 나온 요청 파일을 운영자에게 전달하고 로컬 세션은 보관합니다. |
| PC · 등록 확인 | `"$launcher" enroll finish --profile ./company-enrollment.json --session ./enroll-request/enrollment-session.json --output "$cfg"` | 서버 승인 뒤 같은 프로필과 세션을 사용합니다. 저장된 새 설정과 진단 결과를 확인합니다. |
| PC · 허용 배포 | `"$launcher" list --config "$cfg"` | 프로젝트·트랙별 허용 버전과 권장 버전을 확인합니다. |
| PC · 설치 상태 | `"$launcher" status --config "$cfg"` | 선택 버전과 설치 상태를 확인합니다. |
| PC · 설치·실행 | `"$launcher" run --config "$cfg"` | `OK`와 실제 앱 준비 화면을 확인합니다. 설치까지만 하려면 `--no-launch`를 붙입니다. |
| PC · 연결 진단 | `"$launcher" doctor --online --format text --config "$cfg"` | 연결·인증·서명 검사 결과와 표시된 조치를 확인합니다. |
| PC · 런처 갱신 확인 | 새 등록 계정 Bash에서 [Linux 값 세팅][linux-slot-values]을 실행한 뒤 [업데이트 및 확인 블록][linux-slot-update]을 실행합니다. | 이 블록은 앱을 시작하지 않고 설치·갱신할 수 있습니다. 승인 버전·커밋·해시로 검증한 활성 런처의 `OK active=… doctor=ok log=…`를 확인합니다. |
| PC · 설치 위치 | `"$launcher" install-location show --config "$cfg"` | portable 기본 설치 경로와 선택 앱 경로를 확인합니다. |
| PC · 로그 정리 **삭제** | 새 등록 계정 Bash에서는 [Linux 값 세팅][linux-slot-values]부터 실행하고, 같은 Bash에서 [로그 정리 블록][linux-slot-cleanup]을 실행합니다. | 블록이 등록 경로를 읽고 활성 슬롯을 검증한 뒤 로그 미리보기를 표시합니다. 미리보기만 하려면 Enter로 종료합니다. 대상과 용량을 승인한 경우에만 별도 `y`를 입력합니다. |
<!-- rollout-linux-commands:end -->

[linux-slot-values]: company-update-guide.md#linux와-windows-런처-확인
[linux-slot-update]: company-update-guide.md#linux와-windows-런처-확인
[linux-slot-cleanup]: company-update-guide.md#linux-런처-로그-정리


## 설치된 3D 앱 조회

등록한 Linux PC에서는 uedt-linux disk status를 사용합니다. [조회와 판정](../clients/linux.md#허용-배포와-설치-상태-조회)

## 휴대용 런처 제거

등록한 Linux PC에서는 uedt-linux uninstall --plan으로 보존 항목과 경로를 확인합니다. [계획과 적용](../clients/linux.md#제거와-로그-정리)

## 그 밖의 운영 명령

- [서버 반영·복구·등록·게시·로그](server.md)
- [사용자 접속·설치 및 문제 해결](../clients/linux.md)
- [짧은 명령, 서버 CLI와 런처 CLI 옵션](../reference/cli.md)
