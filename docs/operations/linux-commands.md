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

1.2.2부터 사용할 수 있습니다. **등록 계정**으로 Bash에 로그인한 뒤 위의 Linux 값 세팅을 실행하세요. 회사 반영 가이드가 있으면 3장의 설치된 3D 앱 조회 블록을 사용하세요. 1.1.5 기본 실행 파일은 활성 경로 조회를 지원하지 않으므로, 3장 블록에서 승인된 실행 파일 해시로 슬롯을 확인합니다. 기타 장비에서는 아래 블록으로 검증된 활성 런처를 사용합니다.

```bash
(
  if ! [[ ${launcher:-} = /* && -x $launcher && ${cfg:-} = /* && -r $cfg ]]; then
    printf 'FAIL Linux 값 세팅에서 런처와 설정 경로를 확인하세요.\n' >&2; exit 2
  fi
  if active=$("$launcher" --active-launcher-path --config "$cfg" 2>&1); then
    :
  else
    rc=$?
    if [[ $rc == 8 && $active == launcher-slot-absent ]]; then active=$launcher
    else printf 'FAIL 활성 런처를 확인할 수 없습니다. 회사 반영 가이드의 3장을 사용하세요.\n' >&2; exit "$rc"; fi
  fi
  if ! [[ $active = /* && $active != *$'\n'* && -f $active && -x $active && ${active##*/} = "${launcher##*/}" ]]; then
    printf 'FAIL 검증된 활성 런처 경로를 찾지 못했습니다.\n' >&2; exit 1
  fi
  if [[ $active == "$launcher" ]] && ! "$active" installed-apps --help >/dev/null 2>&1; then
    printf 'FAIL 기본 런처가 설치 목록 조회를 지원하지 않습니다. 먼저 런처를 갱신하세요.\n' >&2; exit 1
  fi
  "$active" installed-apps --config "$cfg"
) && :
```

- 블록의 마지막 명령에 `--format json`을 붙이면 경로별 상태와 바이트를 표준 출력에 JSON으로 표시합니다.
- 합계는 확인된 설치의 파일 크기를 합산하며 이전 버전 보관 폴더도 포함합니다. 심볼릭 링크와 정션은 건너뜁니다. 설치 기록을 확인할 수 없는 폴더는 별도 용량으로 표시합니다.
- 선택한 설정의 앱 루트·상태 폴더·저장된 위치를 읽습니다. 여러 설정이 경로를 공유하면 같은 목록이 나올 수 있습니다. 위치 기록이 없는 사라진 앱이나 루트 밖의 예전 폴더는 목록에서 확인할 수 없습니다.
- 종료 코드 `0`은 조회 완료(설치 없음 포함), `3`은 폴더 없음·읽기 제한·설치 기록 확인 불가, `4`는 관리형 설치 미지원입니다. 설정을 읽을 수 없으면 `1`, 옵션이 잘못됐으면 `2`입니다. `3`이면 출력에 표시된 경로와 읽기 권한을 확인하세요.

## 휴대용 런처 제거

등록에 사용한 일반 계정의 Bash에서 위의 Linux 값 세팅을 실행하세요. 1.1.5 기본 파일을 쓰는 장비에서는 회사 반영 가이드 3장의 검증 결과에 표시된 활성 경로를 `verified_active`에 넣으세요. 그 파일의 승인된 실행 파일 SHA-256을 `verified_active_sha256`에 넣으세요. 1.2.1 기본 파일에서는 활성 경로를 자동으로 조회합니다.

```bash
(
  if ! [[ ${launcher:-} = /* && -x $launcher && ${cfg:-} = /* && -r $cfg ]]; then
    printf 'FAIL Linux 값 세팅에서 런처와 설정 경로를 확인하세요.\n' >&2; exit 2
  fi
  if active=$("$launcher" --active-launcher-path --config "$cfg" 2>&1); then
    :
  else
    rc=$?
    if [[ $rc == 8 && $active == launcher-slot-absent ]]; then
      active=$launcher
    elif [[ $rc == 1 && $active == *'Unknown command. Use --help to list supported commands.'* &&
            ${verified_active:-} = "${launcher%/*}"/launcher-versions/*/"${launcher##*/}" &&
            ${verified_active_sha256:-} =~ ^[a-fA-F0-9]{64}$ ]]; then
      if ! approved=$(sha256sum -- "$verified_active") ||
          [[ ${approved%% *} != "${verified_active_sha256,,}" ]]; then
        printf 'FAIL 회사 반영 가이드 3장의 활성 경로와 승인 해시를 확인하세요.\n' >&2; exit 4
      fi
      active=$verified_active
    else
      printf 'FAIL 활성 런처를 확인할 수 없습니다. 회사 반영 가이드 3장을 확인하세요.\n' >&2; exit "$rc"
    fi
  fi
  if ! [[ $active = /* && $active != *$'\n'* && -f $active && -x $active &&
          ${active##*/} = "${launcher##*/}" ]]; then
    printf 'FAIL 검증된 활성 런처 경로를 찾지 못했습니다.\n' >&2; exit 1
  fi
  if ! "$active" uninstall --help 2>/dev/null | grep -q '^uninstall \[--plan\]'; then
    printf 'FAIL 먼저 1.2.2로 갱신하세요.\n' >&2; exit 4
  fi
  "$active" uninstall --plan --config "$cfg" &&
    "$active" uninstall --config "$cfg"
) && :
```

- 설치 기록으로 이전 기본 실행 파일을 확인할 수 없으면 그 파일의 절대 경로를 표시하고 남깁니다.
- 계획에는 지울 절대 경로와 남길 경로, 확인할 수 있는 크기, 서버 등록 정리에 필요한 PC 이름이 표시됩니다. 실행할 때 같은 계획을 보고 `제거`를 입력하세요.
- 설치한 3D 앱 및 확인·지원 로그는 기본으로 남습니다. 함께 지울 경우 계획과 실행 양쪽에 `--remove-apps`, `--remove-support-logs` 중 원하는 옵션을 붙이세요. 앱의 사용자 파일과 UE 저장 데이터는 남습니다.
- 제거에 필요한 잠금 파일의 권한이나 사용 상태를 확인할 수 없으면 삭제 전에 멈춥니다. 표시된 파일을 쓰는 작업을 종료하고 권한을 확인한 뒤 계획부터 다시 실행하세요.
- 비대화형 실행은 `--plan --format json`의 `plan.confirmation` 값을 검토한 뒤 같은 옵션의 `uninstall --confirmation <확인값>`에 전달하세요. 대상이 바뀌면 새 계획이 필요합니다.
- 종료 코드 `0`은 완료, `3`은 일부 남음, `4`는 시작 거부, `130`은 취소, `2`는 옵션 오류입니다. Windows 설치 EXE로 직접 실행할 때의 `5`는 제거 프로세스에 인계했다는 뜻입니다. 표시된 기록에서 최종 결과를 확인하세요.
- 일부 남으면 결과에 표시된 파일을 사용하는 작업을 닫고 같은 설정으로 다시 계획을 확인하세요. 서버 등록은 그대로 유지되며 정리가 필요하면 표시된 PC 이름을 운영 관리자에게 전달하세요. [등록 관리](client-registration-admin.md)

## 명령 확인과 서비스

아래 표는 상단 Bash 변수와 같은 계정·실행 위치를 사용합니다. `--help`는 설정을 읽기 전에 명령 목록을 표시합니다. 실패한 명령의 종료 코드는 바로 다음 명령에서 `printf '%s\n' "$?"`로 확인하고 표에 지정된 출력이나 로그를 확인하세요.

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| 서버 도움말·`--error-details` | 운영 · `"$server" --help` · `"$server" log clean --help` | 일반 도움말과 로그 정리 전용 사용법을 확인합니다. 지원 담당자가 예외 유형을 요청하면 해당 명령의 도움말에서 `--error-details` 지원을 확인합니다. |
| 서버 상세 상태 | 운영 · `"$server" overview --section disk --config "$cfg"` | `projects`, `keys`, `clients`, `releases`, `disk` 중 필요한 단면을 선택합니다. `--format json` 또는 보호 폴더 밖의 새 파일에 `--output` 사용이 가능합니다. |
| 서버 반영 진단 | 운영 · `"$server" overview --rollout-check --expect 1.2.0 --config "$cfg"` | 표시된 버전·서비스·등록 결과를 확인합니다. 필요하면 가이드에 따라 `--clients` 및 `--active`를 지정합니다. |
| 서버 제공 경로 확인 | 운영 · `"$server" overview --service-check --active "$publish" --config "$cfg"` | `publish`에 번들의 활성 게시 디렉터리를 지정하고 실행 서비스와 활성 게시본의 일치를 확인합니다. |
| 서버 전체 사용량·형식 | 운영 · `"$server" usage --config "$cfg"` · `"$server" release format --config "$cfg"` | 저장량과 릴리스 수, 현재 저장소 스키마 번호를 확인합니다. 서버가 지원하는 형식은 `--help`에 표시됩니다. |
| 서버 `serve` · `watch` | 운영 · `"$server" serve --config "$cfg"` · `"$server" watch --config "$cfg"` | 각각 HTTP 서버, incoming 감시를 실행합니다. 수동 배치에서만 사용하고 기존 서비스와 중복 기동하지 마세요. |
| crond 상태·로그 | 운영 · `python3 -B "$tools/dt-setup-cron.py" status` · `tail -n 100 "$cron_log"` | `tools`와 `cron_log`에 설치 가이드의 도구 폴더 및 로그 경로를 사용합니다. 상태가 0이면 실행 중, 1이면 확인이 필요합니다. |
| 서비스 기동·중지 | 운영 · `systemctl --user start ue-dt-distribution.service` 또는 `python3 -B "$tools/dt-setup-cron.py" start` | 승인된 작업 창에서 설치 방식의 명령 하나를 사용합니다. `stop`으로 정상 종료, `status`로 확인합니다. crond의 `boot`는 등록된 부팅 작업의 진입점입니다. |
| 파일 시스템 | 운영 · `findmnt -T "$store"` · `df -h "$store"` | `store`에 저장소 절대 경로를 지정하고 실제 마운트와 여유 공간을 확인합니다. |

## 3D 앱 접수·게시·권장판

전송 완료·원본 보유를 확인하고 **접수 → 게시 → 클라이언트 검증 → 승격** 순서로 진행하세요. [릴리스 절차](release.md)

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| `release intake-ftp` · FTP 접수 **접수 원본 삭제** | 운영 · `"$server" release intake-ftp --source "$folder" --config "$cfg"` 또는 설치된 서버 번들의 `"$tools/uedt-intake.sh" "$folder"` | 실행 전에 완료 폴더·ZIP·`release.json`과 대상 프로젝트·트랙·버전을 대조하고, FTP 폴더 밖에 두 파일의 독립 사본을 보관합니다. 설치된 서버에서 두 명령 모두 별도 질문 없이 접수 확정 뒤 검증한 FTP 원본 ZIP과 `release.json`을 삭제합니다. FTP 접수 ID를 기록합니다. |
| `release accept` · 기존 접수 게시 | 운영 · `"$server" release accept --ftp-upload-id "$ftp_id" --no-promote --config "$cfg"` | FTP ID 대신 정확한 `--incoming-name` 또는 충돌 없는 `--upload-id`를 사용할 수 있습니다. `--reason`을 사용하는 게시·승격은 권장판도 바꾸므로 가이드에서 정한 승인 흐름을 따르세요. |
| `ingest` · 준비된 작업 폴더 접수 | 운영 · `"$server" ingest "$incoming" --config "$cfg"` | 서버가 처리할 권한과 준비가 된 폴더를 지정합니다. 출력의 접수 ID와 상태를 확인합니다. |
| `approve` · 검사 통과 작업 게시 | 운영 · `"$server" approve "$job" --config "$cfg"` | 게시 결과 확인 후 검증부터 진행합니다. 권장판은 승격에서 바뀝니다. |
| `reject` · 접수 거절 | 운영 · `"$server" reject "$job" --config "$cfg"` | ID를 확인하고 실행한 뒤 `inspect`에서 거절 상태를 확인합니다. |
| `retry` · 실패한 접수 재시도 | 운영 · `"$server" retry "$job" --config "$cfg"` | 오류의 원인을 해소한 뒤 실행하고 작업 상태를 재조회합니다. |
| `promote` · 권장판 변경 **원복 포함** | 운영 · `"$server" promote --project-id demo-city --environment prod --channel stable --platform linux-x64 --version "$approved_version" --expected-revision "$revision" --reason "$reason" --config "$cfg"` | 검증한 버전·사유·현재 리비전을 입력하고 `promotion inspect`에서 새 리비전을 확인합니다. 원복은 확인된 직전 정상판을 새 리비전으로 승인합니다. 충돌 시 다시 조회하세요. |
| `promotion migrate` · 승격 저장 형식 이관 | 운영 · `"$server" promotion migrate --dry-run --config "$cfg"` | 계획을 검토하고 작업 창에서 `--apply`를 사용합니다. [저장소 형식](maintenance.md#저장소-형식-조회) |
| `project-info show/set/unset/rollback` · 이름·이미지 관리 **원복 포함** | 운영 · `"$server" project-info show --project demo-city --config "$cfg"` | 현재 표시 정보와 리비전을 확인합니다. 변경·필드 해제·원복은 별도 입력이 필요한 대화형 절차입니다. [프로젝트 표시](project-appearance.md) |

## PC 등록과 접근 권한

PC 등록 계정이 만든 요청의 ID·지문·허용 주소·트랙을 운영자가 대조하세요. 주소 확인과 권한 승인은 [PC 등록 절차](../enrollment.md)를 따릅니다.

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| `enrollment-profile` · 등록 프로필 발행 | 운영 · `"$server" enrollment-profile --project-id demo-city --output "$HOME/company-enrollment.json" --config "$cfg"` | 새 파일에 프로젝트·origin·공개 서명키가 맞는지 확인합니다. 개발자용이면 승인된 `--role developer`와 트랙을 지정합니다. |
| `enroll prepare` · 등록 요청 | 등록 · `"$launcher" enroll prepare --profile ./company-enrollment.json --name demo-pc --output ./enroll-request` | 요청 파일과 로컬 세션 경로를 확인합니다. PC의 개인 키 및 세션은 보관하고 공개 요청만 전달합니다. |
| `client-enroll` · 단일 등록 승인 | 운영 · `"$server" client-enroll --request "$request" --address "$address" --dry-run --config "$cfg"` | 요청 파일과 확인한 주소를 지정합니다. 미리보기 지문을 대조하고 같은 입력으로 `--dry-run`을 `--confirm "$fingerprint"`로 바꿉니다. 목록에서 등록을 재확인합니다. |
| `client-enroll --from` · 일괄 등록 | 운영 · `"$server" client-enroll --from "$requests" --dry-run --config "$cfg"` | 승인된 주소 원천·트랙·업로드 권한을 검토합니다. `--dry-run` 없는 실행은 대화형 승인을 사용합니다. [일괄 등록](../enrollment.md#일괄-등록) |
| `enroll finish` · 등록 확인·설정 저장 | 등록 · `"$launcher" enroll finish --profile ./company-enrollment.json --session ./enroll-request/enrollment-session.json --output "$cfg"` | 새 설정과 `<설정>.doctor.json`을 확인합니다. 요청 때의 프로필·세션을 사용하고 승인 뒤 실행하세요. |
| `enroll reset` · 요청 재준비 **로컬 자격 제거** | 등록 · `"$launcher" enroll reset --profile ./company-enrollment.json --session ./enroll-request/enrollment-session.json --output "$cfg"` | 재준비 안내를 확인합니다. 공개된 요청은 서버 거절 결과가 필요합니다. [요청 다시 만들기](../enrollment.md#요청-다시-만들기) |
| 직접 `enroll prepare` · portable 공개 요청 생성 | 등록 · `"$launcher" enroll prepare --storage portable --name demo-pc --key-id demo-pc-key --client demo-pc --output ./enroll-request` | 같은 등록 계정에서 `credential keygen --storage portable`로 먼저 만든 자격의 이름·키 ID를 지정합니다. 요청 파일만 서버 운영자에게 전달합니다. |
| 직접 `enroll finish` · portable 사용자 설정 저장 | 등록 · `"$launcher" enroll finish --storage portable --server-url https://updates.example.com --project-id demo-city --platform linux-x64 --credential-name demo-pc --signing-key-id demo-release --public-key ./release-public.pem --output "$cfg"` | 서버 승인 뒤 실제 origin·프로젝트·공개 서명키를 대조하고, prepare와 같은 자격 이름을 지정합니다. 설정과 진단 결과를 확인합니다. |
| `client stale` · 이전 등록 후보 조회 | 운영 · `"$server" client stale --config "$cfg"` | 후보를 실제 PC와 대조합니다. 조회만 수행합니다. |
| `client set-address` · 허용 주소 변경 | 운영 · `"$server" client set-address --client demo-pc --address 192.0.2.10 --dry-run --config "$cfg"` | 주소와 대상 확인 뒤 [주소 변경](../enrollment.md#주소-변경) 절차로 적용합니다. |
| `client add-launcher-track` · 기존 PC에 런처 트랙 추가 | 운영 · `"$server" client add-launcher-track --dry-run --config "$cfg"` | 계획에서 대상과 변경 트랙을 대조합니다. [일괄 적용과 지문 확인](../enrollment.md#기존-pc에-런처-트랙-추가) |
| `client-key add/list` · 직접 키 등록·조회 | 운영 · `"$server" client-key list --config "$cfg"` | ID·유효기한을 확인합니다. `add --client demo-pc --public-key ./device-public.json`은 직접 등록 절차에서 키 파일을 검증한 뒤 실행합니다. |
| `client-upload list/grant` · 개발자 업로드 권한 | 운영 · `"$server" client-upload list --config "$cfg"` | 권한이 필요한 경우 `grant --client demo-pc --dry-run`의 지문을 대조한 뒤 승인합니다. |
| `token-issue/token-list` · 호환 토큰 발급·조회 | 운영 · `"$server" token-list --config "$cfg"` | 관리 ID·만료·폐기 상태를 확인합니다. `token-issue` 출력은 비밀입니다. [CLI 레퍼런스](../reference/cli.md#배포-서버) |
| 등록·키·토큰·업로드 권한 폐기 **폐기** | 등록 관리자 · [등록 PC 관리](client-registration-admin.md) | 대상을 확인한 뒤 승인된 관리자 작업에서 처리합니다. |

Linux 관리형의 직접 등록은 PC 관리자가 설치한 Agent와 관리자용 보호 설정·키 경로를 사용합니다. PC 관리자가 승인된 관리자 권한으로 `--storage managed`를 지정해 자격을 생성·확인하고 등록 설정을 적용합니다. Agent 반영 후 서비스 계정의 인증과 등록 사용자의 연결을 확인하세요. [관리형 직접 등록과 키 교체](../enrollment.md#직접-등록과-키-교체)

## 로그·저장소 정비

제품 `log clean`과 운영 점검 기록 정리는 범위가 다릅니다. 상태·설치/백업 journal·키 백업·감사 기록과 UE 앱 로그를 별도 보존하세요. [서버 점검 로그와 작업 창](maintenance.md#서버-점검-로그)

제품 로그 정리는 기본 20개를 보존하며 `--keep`으로 보존 개수를 지정할 수 있습니다. 도움말에 있는 `--yes`는 대화형 확인을 생략합니다. 일상 정리에서는 위 예시의 미리보기와 별도 확인을 사용하세요.

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| `uedt-clean-logs` · 운영 점검 기록 정리 안내 | 운영 · `"$HOME/bin/uedt-clean-logs"` | 호환 명령이 안내하는 점검 기록과 보존 범위를 확인합니다. |
| `cleanup` · scratch 현황 | 운영 · `"$server" cleanup --config "$cfg"` | 보고된 후보의 경로·상태를 확인합니다. |
| `retention inspect/plan/apply` · 실패 접수·임시 자료 정리 **삭제** | 운영 · `"$server" retention inspect --config "$cfg"` | 대상 검토 → 새 계획 → 서비스 정지·승인 → 같은 계획 적용 순으로 진행합니다. [실패 접수 정리](maintenance.md#실패-접수-정리) |
| `retention-policy show/set/unset` · 보관 정책 | 운영 · `"$server" retention-policy show --config "$cfg"` | 전역·프로젝트 정책을 확인합니다. 변경은 미리보기 지문으로 승인합니다. 정책 저장은 정리 작업을 시작하지 않습니다. |
| `release prune/delete/purge` · 보관·기간 만료 처리 **삭제** | 운영 · `"$server" release prune --dry-run --config "$cfg"` | `prune`은 정책에 따른 보관, `delete`는 지정 판 보관, `purge`는 만료 자료의 영구 삭제입니다. 작업 창에서 계획과 ID를 승인합니다. [릴리스 보관·삭제](maintenance.md#공개-릴리스-보관과-기간-만료) |
| `backup plan/create/verify` · 오프라인 백업 | 운영 · `"$server" backup plan --config "$cfg"` | 백업 대상과 필요 공간을 확인합니다. 지정 작업 창에 새 경로로 생성하고 verify 결과를 보존합니다. [백업·복원](maintenance.md#오프라인-백업과-복원) |
| `restore plan/stage/activate` · 백업 복원 **원복** | 운영 · `"$server" restore plan --backup "$backup" --target "$restore" --config "$cfg"` | 빈 대상·백업·계획을 검증한 다음 stage와 별도 활성 승인을 거칩니다. [백업·복원](maintenance.md#오프라인-백업과-복원) |

### 서버 콘솔과 번들 도구

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| 콘솔 1–6·12 · 접수 및 승격 | 운영 · `"$server" console --config "$cfg"` | 각각 목록, 상세, 승인, 거절, 재시도, 승격, 접수 승인·승격입니다. 선택한 ID와 최종 결과를 확인합니다. [릴리스](release.md) |
| 콘솔 16·18 · 현황 | 운영 · 같은 콘솔에서 `16` 또는 `18` | 현재 트랙 상태와 서버 개요를 확인합니다. [유지보수](maintenance.md#서버-한눈에-보기) |
| 콘솔 8·13·14·17·19·20·21·22 · PC 및 자격 | 운영 · 같은 콘솔에서 `13`으로 등록 목록 확인 | 메뉴는 자격 현황, 등록 관리, 신규 등록, 런처 트랙 추가, 프로필 저장, 대기 요청 **삭제**, 이름 확인, 옛 등록 관리 순입니다. **폐기**는 등록 관리자가 승인된 절차에서 진행합니다. [PC 등록](../enrollment.md) · [등록 PC 관리](client-registration-admin.md) |
| 콘솔 7·9·10·11·15·0 · 저장소·표시·종료 | 운영 · 같은 콘솔에서 `10`으로 디스크 조회 | 저장 공간 정리, 버전 정리, 사용량, 보관 정책, 프로젝트 정보, 종료입니다. **삭제·원복**은 계획 검토 후 승인합니다. [유지보수](maintenance.md) |
| `dt-setup.sh check/install/admin-request/verify` · 설치 점검·인계 | 운영 · 검증한 번들 폴더에서 `./dt-setup.sh verify --quick --config "$setup_conf"` | 환경, 승인 파일·서비스와 HTTPS 결과를 확인합니다. 설치·관리자 인계 시 승인된 설정을 사용합니다. [서버 설치](server.md#번들-설치와-nginx-전환) |
| `dt-setup.sh update/rollback` · 번들 반영 **원복 포함** | 운영 · 승인 가이드 블록에서 실행 | 대상 inode·해시·버전·이전 경로와 상태를 확인합니다. [서버 반영](company-update-guide.md) |
| `dt-setup.sh key-backup/key-verify/key-restore` · 서명키 비상 복구 **원복 포함** | 운영 · 승인 번들의 키 복구 절차에서 실행 | 백업의 fingerprint와 설정·권한을 대조합니다. [배포 서명키](maintenance.md#배포-서명키) |
| `update-site.py preflight/apply/verify/rollback` · 승인 가이드 반영 **원복 포함** | 운영 · 해당 버전과 해시로 준비한 홈 도구의 가이드 블록에서 실행 | 사전 점검, 반영, 운영 확인, 원복의 종료 코드와 로그를 확인합니다. [서버 반영](company-update-guide.md) |
| `uedt-check-env` · 배치 값 검사 | 운영 · 검증한 번들 폴더에서 `source ./tools/uedt-check-env && :` | 점검 통과와 `SITE_HEAD`를 확인합니다. 승인 값을 같은 Bash에 설정합니다. |
| `nginx -t/-T` · 프록시 진단 | 운영 · 접근 가능한 구성에서 `nginx -t` | 구문과 파일 접근 오류를 확인합니다. `-T`는 설정 전문을 보여 줍니다. 시스템 설정 변경·재적용은 [설치 절차](server.md#번들-설치와-nginx-전환)의 관리자에게 인계합니다. |

## Linux 런처 진단·설치·복구

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| 도움말·`--error-details` | 등록 · `"$launcher" --help` · `"$launcher" install-location --help` | `run`, `list`, `status`, `doctor`, `update-check`, `log clean`도 명령별 도움말을 확인합니다. `--error-details`는 예외 타입으로 지원 진단을 돕습니다. |
| `--version` · `--build-info` · `--active-launcher-path` | 등록 · `"$launcher" --version` · `"$launcher" --build-info` · `"$launcher" --active-launcher-path --config "$cfg"` | 호출한 기본판의 버전, 선택된 빌드, 검증한 활성 경로를 구별합니다. 슬롯 이력이 없으면 경로 조회는 종료 8입니다. 1.1.5 기본판이면 생성 가이드의 슬롯 검증을 따릅니다. |
| `update-check --slot-only` · 지원용 활성 슬롯 점검 | 등록 · `"$active" update-check --slot-only --expect "$version" --commit "$commit" --config "$cfg"` | 지원 담당자가 검증한 활성 실행 파일의 절대 경로를 `active`에, 승인 버전·전체 SHA를 `version`·`commit`에 직접 설정합니다. `OK active=… doctor=skipped log=…`를 확인합니다. 일반 갱신 확인은 [가이드 블록][linux-slot-update]을 사용하세요. |
| `--cli`, `gui`, `--gui` · 진입 모드 | 등록 · `"$launcher" --cli run --config "$cfg"` | `--cli`만 사용하면 기본 동작은 run입니다. GUI 지원 게시본과 그래픽 세션에서 `gui --config "$cfg"` 또는 `--gui --config "$cfg"`를 사용합니다. |
| `run --repair` · 파일 검사·복구 | 등록 · `"$launcher" run --repair --no-launch --config "$cfg"` | 앱을 종료한 뒤 파일 복구 결과를 확인합니다. portable 작업에서 지정한 `--operation-id`에는 32자리 16진수 ID를 사용합니다. |
| `doctor --summary` · 최근 상태 | 등록 · `"$launcher" doctor --summary --config "$cfg"` | 서버에 연결하지 않고 설정·갱신 결과·미완료 작업을 확인합니다. |
| `doctor --verify-install` · 설치 대조 | 등록 · `"$launcher" doctor --verify-install --config "$cfg"` | 실제 설치 파일과 서버 서명 배포의 해시·실행 권한을 확인합니다. |
| `diagnostics export` · 지원 자료 | 등록 · `"$launcher" diagnostics export --config "$cfg" --output "$HOME/diagnostics.zip"` | 새 ZIP 위치를 확인한 뒤 전달할 자료를 검토합니다. |
| `install-location set/adopt` · 위치 변경·전환 | 등록 · `"$launcher" install-location adopt "$app_root" --config "$cfg"` | 미리보기를 확인합니다. set의 `--move-installed`와 adopt 적용은 [설치 위치 절차](../clients/linux.md#설치-위치-변경)에서 경로·중지 조건을 확인하세요. |
| `operation status/cancel/resume/discard` · 작업 상태·재개 **작업 사본 삭제 포함** | 등록 · `"$launcher" operation status --id "$operation_id" --config "$cfg"` | ID·작업 상태·실행 계정을 확인한 뒤 필요한 조치를 선택합니다. 관리형은 Agent의 `--endpoint`를 사용합니다. |
| `runtime inspect/recover` · 실행 기록 복구 | 등록 · `"$launcher" runtime recover --config "$cfg" --dry-run` | 기록과 실행 여부를 확인합니다. `--confirm-stopped`는 실제 앱·스트리밍 중지를 확인한 뒤 사용합니다. [실행 상태](../troubleshooting.md#실행-상태-수동-확인) |
| `rollback` · 동일 설치 백업 복원 **원복** | 등록 · `"$launcher" rollback --list --config "$cfg"` | 시각과 대상 버전을 확인합니다. `--backup "$timestamp"`로 검토한 백업을 선택할 수 있습니다. |
| `import-install` · 레거시 설치 복사 | 등록 · `"$launcher" import-install --config "$legacy_cfg" --destination-root "$app_root"` | 새 루트와 미리보기 결과를 확인합니다. 승인 후 `--apply`로 복사합니다. |
| `agent status/check/update/repair` · 관리형 Agent | 등록 · `"$launcher" agent status --project demo-city` | Agent 연결과 설치 상태를 확인합니다. exact 선택·권한은 [관리형 운영](../clients/managed.md#보호-설정과-연결-확인)의 계약을 따릅니다. |
| `service` · `scheduled-check` · 운영 모드 | 등록 · `"$launcher" scheduled-check --config "$cfg"` | 예약 점검은 설정이 허용하는 조회 한 회입니다. `service --once` 또는 portable `service --interval`의 설치·실행 범위는 [운영 모드](../clients/managed.md#서비스-실행과-예약-점검)를 확인합니다. |
| portable 설치·시작 보조 | 등록 · `python3 ./install-linux-portable.py --help` · `sh ./run-linux-portable.sh "$launcher" --config "$cfg"` | 신규 설치·복구에서 승인 ZIP 또는 설치 자료의 해시를 확인합니다. 기존판 갱신은 생성 가이드의 승인 슬롯 점검 블록을 따릅니다. [설치와 실행](../clients/linux.md#설치와-실행) |

`list`·`status`의 기본 출력은 text, `doctor`의 기본 출력은 JSON이며 `doctor --summary`는 text입니다. 조회에 `--format text` 또는 `--format json`을 사용할 수 있습니다. `--output`을 지원하는 조회는 보호 경로 밖에 저장할 새 파일을 지정하세요. [조회 및 결과 저장 옵션](../reference/cli.md#런처와-agent)

## 구성·개발자·호환 명령

| 명령·용도 | 실행 계정과 예시 | 결과 확인과 주의 |
|---|---|---|
| `sample-config` · 설정 예시 생성 | 등록 · `"$launcher" sample-config --output ./sample.config.json --mode distribution` | 새 파일과 선택 모드를 확인합니다. 실제 등록 설정은 등록 절차에서 만듭니다. |
| `credential keygen/set/status/delete/repair-permissions` · 로컬 자격 관리 **삭제 포함** | 등록 · `"$launcher" credential keygen --name demo-pc --key-id demo-pc-key --public-out ./device-public.json --storage portable` · `"$launcher" credential status --name demo-pc --storage portable` | 직접 요청 준비에 사용한 계정과 자격 이름으로 `ready: true`를 확인합니다. 권한 복구는 `--dry-run`으로 먼저 확인합니다. [직접 등록과 키 교체](../enrollment.md#직접-등록과-키-교체) |
| `generate-signing-key` · 릴리스 서명키 생성 | 배포 서명키 담당 운영 · `"$launcher" generate-signing-key --private-key ./release-private.pem --public-key ./release-public.pem` | 권한이 제한된 새 경로를 사용하고 키 쌍과 백업을 확인합니다. [배포 서명키](maintenance.md#배포-서명키) |
| `prepare-package` · 검토용 패키지 준비 | 개발자 등록 · `"$launcher" prepare-package --project-profile ./project.json --source ./package --version 1.2.0 --dry-run` | 감지 결과와 진입점을 확인합니다. 실제 생성 위치는 [패키지 준비](release.md#패키지-준비)를 따릅니다. |
| `release-metadata` · 완성 ZIP의 sidecar 생성 | 개발자 등록 · `"$launcher" release-metadata --zip ./app.zip --project-id demo-city --version 1.2.0 --platform linux-x64 --entry-point DemoCity.sh --output ./release.json` | ZIP과 sidecar의 버전·플랫폼·진입점을 대조합니다. 기존 ZIP을 쓸 때 진입점을 명시합니다. |
| `upload init/project-init/check/status`, `upload` · SSH 프로필·조회·전송 | 개발자 등록 · `"$launcher" upload check --profile ./upload.profile.json` | 키 연결·대상 경로를 확인합니다. 상태 조회는 전송의 upload ID를 사용합니다. [SSH 전송](release.md#ssh-전송) |
| `publish-package` · 서명 HTTP 준비·전송·재개 | 개발자 등록 · `"$launcher" publish-package --project-profile ./project.json --version 1.2.0 --source ./package --dry-run` | 계획과 대상 origin을 대조합니다. 실패 시 보존된 작업 경로가 `--resume`의 입력입니다. [서명 HTTP](release.md#선택형-서명-http-업로드) |
| `list-releases` · 정적 Catalog 조회 | 개발자·운영 · `"$launcher" list-releases --catalog ./catalog.json --project demo-city` | 정적 Catalog의 프로젝트·버전을 확인합니다. |
| `generate-manifest`, `sign-manifest`, `update-catalog`, `publish-release`, `generate-nginx-acl` · 정적 배포 호환 | 배포 승인 계정 · `"$launcher" publish-release --package-dir ./payload --server-root ./staging --base-url-root https://updates.example.com --project-id demo-city --version 1.2.0 --platform linux-x64 --entry-point DemoCity.sh --private-key ./release-private.pem --key-id demo-release --dry-run` | 레거시 배치의 계획과 정적 Manifest·서명·Catalog를 대조합니다. Catalog 삭제 옵션을 쓰기 전에 대상을 승인받으세요. 전체 인수는 런처 `--help`에서 확인합니다. |
