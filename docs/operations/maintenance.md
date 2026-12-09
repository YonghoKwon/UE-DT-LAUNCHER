# 서버 유지보수

> **이 PC에 맞게 바꿀 값**
>
> 승인된 작업 시간, 서버 실행 계정과 현재 설정, 현재 권위 저장소와 별도 백업·복원 대상 경로를 확인합니다.

서버 Bash에서 `id -un`, `pwd`, `findmnt --target <경로>`, `df -h <경로>`로 계정과 마운트·공간을 확인합니다. 현재 서버 경로는 [서버 설치](server.md)에서 확인합니다.

**서버 운영자 / Linux 서버 Bash**에서 활성 게시본과 운영 설정을 사용합니다. 아래 경로는 dt-setup 배치의 예입니다. 수동 배치는 승인된 서비스·설정 경로로 바꿉니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
"$server" usage --config "$config"
```

## 서버 점검 로그

서버 반영이 성공하면 `~/bin/uedt-clean-logs`를 설치하고 기존 로그를 보존합니다. 필요할 때 운영 계정의 Bash에서 이 도구를 실행해 홈과 `~/uedt-update-logs/checks`에 남은 점검 로그의 삭제 예정 건수와 용량을 확인하세요. 기본값은 최근 20개 보존이며, 목록을 승인하려면 `y`를 입력합니다. 삭제를 승인하면 반영 작업의 잠금이 풀릴 때까지 최대 10초 기다립니다.

설치된 배포 서버에서 사용하는 전체 명령은 `UeDtLauncher.DistributionServer log clean --config /dt/config/server.json`입니다. 오래된 crash와 도구 로그, 반영이 종료된 기록 및 남은 미리보기 작업 공간을 검토합니다. 미리보기 폴더는 비었거나 승인된 번들의 목록과 내용이 모두 일치할 때 정리합니다. 업로드·번들·도구 보관 폴더, 감사·키 백업·설치 기록과 활성·원복 기록은 보존합니다. 결과의 `skipped`가 늘어나면 경로의 마운트와 소유권, 사용 중인 파일을 확인하고 다시 미리 보세요.

## 서버 한눈에 보기

서버 운영 계정의 Linux Bash에서 다음 명령을 실행합니다. 콘솔에서는 **18 서버 한눈에 보기**에서 Enter로 프로젝트·키·등록 PC·접수 상태를 보고, 1번으로 폴더별 용량을 조회합니다. 2~5번으로 다른 섹션을 개별 조회할 수 있습니다.

```bash
"$server" overview --config "$config"
"$server" overview --section projects --config "$config"
"$server" overview --section disk --format json --output "$HOME/server-disk.json" --config "$config"
```

| 섹션 | 확인할 내용 |
|---|---|
| `disk` | dt-setup 배치는 `/dt`의 파일 합계와 주요 폴더별 용량을 표시합니다. 수동 배치는 설정의 저장소를 기준으로 봅니다. 프로젝트·트랙별 게시 파일 용량과 여유 공간은 `usage`와 같은 기준입니다. 설정된 저장소는 별도 마운트여도 집계합니다. 링크, 하드링크된 파일, 기타 마운트는 합계에서 제외합니다. 읽지 못한 구역이나 건너뛴 마운트가 있으면 **주의**를 표시합니다. |
| `projects` | 트랙별 권장 버전, 현재 공개 보관 수와 상한, 최근 게시 UTC를 확인합니다. 상한 0은 제한 없음입니다. |
| `keys` | 서명 파일과 같은 폴더의 `release-public.pem` 존재 여부, 공개키 SHA-256 지문, PC 키 상태별 수와 토큰 수를 확인합니다. 지문은 공개키 DER 기준입니다. 서명 키와 대응이 확인된 공개키를 배포 신뢰 키 목록에 표시합니다. |
| `clients` | PC별 허용 주소, 다운로드 트랙과 런처 트랙 포함 여부, 업로드 권한, 키 상태를 확인합니다. 이 배치에서 마지막 접속 시각은 미확인으로 표시합니다. |
| `releases` | 접수·게시 상태별 합계와 최근 작업 10개를 확인합니다. 작업 상세가 필요하면 콘솔 2 또는 `inspect`를 엽니다. |

각 섹션 끝의 **정상** 또는 **주의**와 이유를 확인합니다. 화면 출력은 기본값인 `--format text`를 사용합니다. `--output`은 운영 설정·키·저장소 밖의 기존 디렉터리에 새 UTF-8 파일을 만듭니다. 같은 이름이 있으면 새 이름을 사용하세요. 감사 기록 한도로 등록 PC 이력이 미확인인 경우 `client list`에서 확인합니다. 조회가 실패하면 현재 게시본과 설정 경로를 확인하고 운영 계정의 읽기 권한과 오류에 표시된 정비 상태를 확인하세요. 계산을 중단하려면 Ctrl+C를 누릅니다.

## 디스크와 작업 창

콘솔 **10 디스크 사용량**과 `usage`에서 구역별·트랙별 사용량과 최대 원본 ZIP을 봅니다. 기본 경고는 사용률 80% 이상 또는 최대 ZIP의 3배 미만 여유, 위험은 90% 이상 또는 1.5배 미만 여유입니다. 게시판이 없으면 사용률을 사용합니다. 번들 최초 설치 preflight의 70% 경고·85% 중단과는 서로 다른 검사입니다. `usage --capacity-only`는 용량을 JSON으로 출력합니다. 용량 부족 시 승인된 보관 후보와 정비 시간을 확보하세요.

아래 변경 작업의 전제는 새 작업 제출을 멈추고 진행 중 업로드·FTP 원본·다운로드를 확인한 뒤 `serve`·`watch`·기타 worker를 정상 중지한 상태입니다. systemd 사용자 서비스에서는 `systemctl --user stop ue-dt-distribution.service`를 사용하며, crond에서는 `python3 -B /dt/tools/dt-setup-cron.py stop`을 사용합니다. 잠금 획득이 실패하면 작업 상태부터 다시 확인합니다. 완료 뒤 설치 방식에 맞춰 서비스를 시작하고 [서버 verify](server.md#번들-설치와-nginx-전환)를 실행합니다.

## 오프라인 백업과 복원

**저장소 소유자 / Linux 서버 Bash**. 변경 창에서 새 백업 위치를 선택합니다. 서명 개인키는 별도 보호 백업에 보관합니다.

```bash
backup="$HOME/uedt-backup-$(date -u +%Y%m%dT%H%M%SZ)"
"$server" backup plan --config "$config" &&
  "$server" backup create --output "$backup" --config "$config" &&
  "$server" backup verify --backup "$backup" --config "$config"
```

검증은 권위 HEAD·감사·이벤트·권한 정책과 파일 inventory 및 해시를 확인합니다. 백업·복원이 중단되거나 정비 journal이 남으면 원본과 계획을 보존합니다.

**같은 운영자**가 비어 있는 새 대상 경로와 생존 원본의 설정을 지정합니다. 일반 복원 활성화에는 같은 origin·서명자 및 최신 생존 원본이 필요합니다.

```bash
target=/dt/store-restore
"$server" restore stage --backup "$backup" --target "$target" --config "$config"
```

Stage 결과와 payload를 확인합니다. 승인된 최신 원본이 없거나 확인되지 않은 파일·서명·권한·순번 차이가 있으면 staged 상태에서 원인을 조사하세요.

```bash
"$server" restore activate --target "$target" --confirm --config "$config"
```

성공 시 staged fence가 해제됩니다. 출력된 `policyPath`와 새 root를 승인된 운영 설정에 반영하고 보호 서명키를 별도로 준비합니다. 기존 인증 PC에서 목록·Range·해시를 재확인합니다. 원본 전손 복구와 RPO/RTO는 [운영 인수](operational-acceptance.md)에 계획과 실측을 남깁니다.

## 배포 서명키

**운영자 / Linux 서버의 검증된 번들 폴더**에서 별도 보호 위치와 암호를 준비합니다. 설정이 기본 위치 밖이면 모든 명령에 `--config`를 지정합니다.

```bash
install -d -m 0700 "$HOME/uedt-key-backups"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
./dt-setup.sh key-backup --output "$HOME/uedt-key-backups/signing.pem"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '출력된 백업 PEM 경로: ' key_backup
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
./dt-setup.sh key-verify --backup "$key_backup"
```

출력된 암호화 PEM과 SHA-256을 대조하고 승인된 오프라인 사본을 보관합니다. 키 유실 시에는 기존 설치 기록·배포 공개키와 0600의 검증된 암호화 PEM을 준비하고 서비스를 멈춘 뒤 미리보기와 확인을 진행합니다.

```bash
./dt-setup.sh key-restore --backup "$key_backup"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
./dt-setup.sh key-restore --backup "$key_backup" --confirm
```

키가 유실된 경로의 정상 복원은 0400입니다. 서명자 또는 공개키 미일치 시 중단합니다. 서비스를 시작한 뒤 `verify`와 기존 PC의 신뢰 조회를 확인합니다.

## 실패 접수 정리

**서버 운영자 / Linux 서버 Bash**에서 위치와 작업을 식별합니다. 후보는 승인된 failed/rejected와 참조 없는 processing 자료입니다. 공개·승격·pending·활성 작업은 보호됩니다.

```bash
"$server" retention inspect --config "$config"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '정리 승인 대상의 작업 ID: ' job
```

입력 후 같은 창에서 계속합니다.

```bash
plan="$HOME/retention-$job.json"
"$server" retention plan --jobs "$job" --output "$plan" --config "$config"
```

계획의 ID·경로·파일 항목을 검토한 후 정비 창에서 적용합니다.

```bash
"$server" retention apply --plan "$plan" --confirm --config "$config"
```

콘솔 **7 저장 공간·정리**에서도 같은 범위와 계획 ID를 확인하고 `y`를 입력합니다. I/O 중단 시 원인을 해결한 뒤 같은 계획과 journal로 이어서 처리합니다. 남겨진 자료를 수동 재수집하거나 재귀 삭제하기 전에 보존 상태를 확인하세요.

콘솔 정리 미리보기에는 계획 ID와 보존·처리 대상이 표시됩니다. 7번에 후보가 하나면 Enter로 계획을 확인합니다. 9번의 Enter는 트랙 상한 정리 계획을 조회합니다. 11번에서 정책 값을 입력할 때 Enter는 현재 값을 유지합니다. 적용은 각 요약을 검토한 뒤 확인합니다.

## 공개 릴리스 보관과 기간 만료

**서버 운영자 / Linux 서버 Bash**. 콘솔 **11 버전 보관 정책**에서 트랙당 기본 10개·7일과 프로젝트별 설정을 확인합니다. 개수 0은 제한 없음이며 보관 0일은 별도 purge 계획을 즉시 만들 수 있는 상태입니다. 미리보기 변경안을 확인한 뒤 `y`를 입력해 저장합니다. 설정을 저장한 뒤 적용 계획은 별도로 만듭니다.

```bash
"$server" retention-policy show --config "$config"
"$server" release prune --dry-run --config "$config"
```

현재·직전 권장판 및 pending/processing 참조를 보호합니다. 정비 창에서 진행 중 작업이 끝났는지 확인하고 첫 archive 전에 [오프라인 백업](#오프라인-백업과-복원)을 검증하세요. 콘솔 **9 버전 정리**에서 보관과 영구 삭제의 계획을 각각 검토하고 `y`로 확인합니다.

### 공개판 보관

```bash
prune="$HOME/prune-$(date -u +%Y%m%dT%H%M%SZ).json"
"$server" release prune --plan "$prune" --config "$config"
```

미리보기의 `plan.planId`, 대상 버전, 보호 사유와 파일 목록을 확인합니다. 적용을 승인한 경우 같은 셸에서 다음 블록을 실행하고 검토한 ID를 직접 입력하세요. 저장된 계획의 ID가 입력과 일치하면 서버가 `--plan`의 지문과 현재 저장소를 다시 검증합니다.

```bash
read -r -p '검토한 보관 계획 ID: ' plan_id || plan_id=''
```

같은 Bash에서 입력한 계획 ID를 대조합니다.

```bash
  python3 -c 'import json, sys; from pathlib import Path; sys.exit(0 if json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))["planId"] == sys.argv[2] else "Plan ID mismatch")' "$prune" "$plan_id" &&
  "$server" release prune --apply --plan "$prune" --confirm --config "$config"
```

### 기간 만료 영구 삭제

보관 기간이 지난 자료의 영구 삭제는 새 계획으로 준비합니다.

```bash
purge="$HOME/purge-$(date -u +%Y%m%dT%H%M%SZ).json"
"$server" release purge --plan "$purge" --config "$config"
```

미리보기의 `plan.planId`, 대상과 보존 기한을 확인합니다. 영구 삭제를 승인한 경우 같은 셸에서 검토한 삭제 계획 ID를 직접 입력하세요. ID가 일치하고 서버의 지문·저장소 검증이 통과해야 적용됩니다.

```bash
read -r -p '검토한 영구 삭제 계획 ID: ' plan_id || plan_id=''
```

같은 Bash에서 입력한 계획 ID를 대조합니다.

```bash
  python3 -c 'import json, sys; from pathlib import Path; sys.exit(0 if json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))["planId"] == sys.argv[2] else "Plan ID mismatch")' "$purge" "$plan_id" &&
  "$server" release purge --apply --plan "$purge" --confirm --config "$config"
```

콘솔 **9 버전 정리**에서도 계획을 확인하고 표시된 계획 ID를 입력해 적용합니다. 특정 판의 보관은 `release delete`에 프로젝트·환경·채널·플랫폼·버전과 계획 파일을 지정합니다. 정상 보관은 payload를 archive로 이동하며 ID·승격·감사 이력을 보존합니다. ID가 일치하지 않으면 검토한 계획 파일을 확인합니다. 오래된 계획은 현재 HEAD를 다시 조회해 검토합니다. 중단 journal이 있으면 지원하는 서버로 같은 계획을 복구합니다.

첫 archive는 권위 형식 1을 2로 올리며 이미 형식 3인 저장소는 3을 유지합니다. 구 서버 원복 전에 형식 지원을 확인합니다. 활성화할 백업은 현재 archive 상태를 포함해야 합니다. [프로젝트 정보의 형식 호환](project-appearance.md#업데이트와-원복-호환)

## 저장소 형식 조회

**운영자 / Linux 서버 Bash**에서 현재 설정과 활성 서버의 지원 형식을 조회합니다.

```bash
"$server" release format --config "$config"
"$server" promotion migrate --dry-run --config "$config"
```

현재 파일 저장소에서 승격 형식 확인은 `ready=true`, `applyRequired=false`를 반환합니다. 구형·혼합·손상 root가 보고되면 현재 자료와 백업을 보존하고 별도 이관 계획을 검토하세요.
