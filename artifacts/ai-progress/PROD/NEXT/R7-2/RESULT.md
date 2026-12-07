# R7-2 서버 운영 도구 및 등록 폐기 조사

## 현장에서 바로 할 일

1. 서버 운영 계정의 SSH Bash에서 활성 게시본과 서버 JSON을 확인합니다. 다음 변수는 기존 값 블록에서 설정합니다. 1.1.4에서는 아래 읽기 전용 명령으로 정확한 등록 ID, 사용 중 여부와 접근 정책을 먼저 확인합니다.

   ```bash
   server="$SITE_ACTIVE/server-linux-x64/UeDtLauncher.DistributionServer"
   "$server" client list --config "$SITE_CONFIG"
   "$server" overview --section clients --config "$SITE_CONFIG"
   "$server" overview --section keys --config "$SITE_CONFIG"
   ```

2. 정확한 ID를 실제 PC의 등록 설정과 대조합니다. 다른 운영자가 PC 정책을 적용 중이지 않은지 확인한 뒤 읽기 전용 미리보기를 실행합니다. 1.1.4의 stderr에는 예외 형식이 기본으로 출력됩니다. 1.1.4의 이 하위 명령에서는 `--error-details`도 옵션 오류가 됩니다. 지원 요청에는 명령의 종료 코드, 오류 분류, 예외 형식과 지원 ID만 전달합니다.

   ```bash
   id='<폐기 승인을 받은 정확한 등록 ID>'
   "$server" client revoke --client "$id" --dry-run --config "$SITE_CONFIG"
   ```

3. 미리보기에서 승인받은 ID와 권한이 맞고 해당 PC가 운영 중이 아님을 확인하면 같은 설정의 1.1.4에서 폐기를 한 번 실행합니다. 이후 목록과 대상의 상태를 다시 확인합니다. 미리보기가 실패하거나 정책 변경 진행 중이라고 나오면 반복 실행을 멈추고 원래 승인·명령·ID를 확인합니다. 해당 작업이 같은 ID의 폐기임이 확인된 경우에만 원래 명령으로 진행 중인 작업을 완료합니다. 저장소 HEAD·정책·저널·서명 검증은 수동 변경하지 않습니다.

   ```bash
   "$server" client revoke --client "$id" --confirm --config "$SITE_CONFIG"
   "$server" client list --config "$SITE_CONFIG"
   ```

## 현장 증상 조사

- 1.1.4의 `Program.cs`는 등록 명령 오류를 `CliErrors.Write(server: true)`로 전달합니다. `LauncherFailure.Code`는 `InvalidDataException`을 `integrity-failed`로 분류합니다. 서버 재정의에서 이 형식을 따로 처리하지 않아 `LauncherGuidance`의 업데이트 보안 검증 문구가 표시됩니다. 폐기에서 이 문구만으로 서명 검증 실패를 판단할 수 없습니다.
- `ClientEnrollment.ClientManagement`의 단일 폐기는 정책·HEAD·이벤트·등록키·토큰을 읽어 대상을 찾습니다. 정확한 ID를 찾지 못하면 `InvalidDataException`을 던집니다. 등록 형식 자체가 유효하면 정책과 자격이 함께 있는 ID, 정책만 있는 ID와 자격만 있는 ID도 폐기 대상이 될 수 있습니다.
- 첫 폐기의 권위 커밋은 대상 자격과 이벤트를 새 HEAD로 기록합니다. 이어 같은 writer 아래 접근 정책을 교체하고 저널을 제거합니다. 정상 종료 뒤 별도 프로세스인 다음 명령은 현재 HEAD와 정책을 다시 엽니다. 권위/정책이 별도 조작·손상되었거나 저널이 남은 경우에는 추가 확인이 필요합니다. 다른 PC 변경 저널이 남으면 보통 `ClientPolicyPendingException` 경로로 차단됩니다.
- 유효하지 않은 등록 ID, 조회한 설정이 다른 설치를 가리키는 경우, 권위 문서의 인증 자격 형식 또는 접근 정책 데이터 오류가 원인 후보입니다. 등록 대기 요청은 등록 목록으로 집계되지 않으며 요청서 이름만 사용한 경우 등록 ID 조회에서 누락될 수 있습니다. 릴리스 서명 개인키는 폐기 검증 입력이 아닙니다. `overview --section keys`는 독립 확인입니다. 회사 접속과 로그 확보 없이 현장의 원인은 미확정입니다.

## 문서 반영 메모

- 새 SSH에서는 값 블록을 먼저 입력하고 검증된 서버 번들에서 `source "<번들>/tools/uedt-check-env"`를 실행합니다. `V`, `SHA`, `SITE_UPLOAD`, `SITE_ACTIVE`, `SITE_CONFIG` 누락과 잘못된 경로를 한 번에 출력합니다. `SITE_HEAD`가 비었으면 서버 JSON의 저장소 경로에서 계산해 현재 Bash 세션에 채웁니다. `PC_IDS`는 선택이며 이 경우 사용자 승인된 정확한 등록 ID만 쉼표로 지정합니다.
- 반영 전·후 Bash의 긴 블록을 아래 한 줄로 바꿉니다. 검증된 1.1.5 후보 서버를 홈에 풀어 그 실행 파일을 첫 반영 전의 `server`로 사용할 수 있습니다. `--active`가 실제 활성 게시본의 서버 DLL 버전을 읽습니다. 반영 전의 `Expected`는 현재 기준 버전, 후에는 반영한 버전입니다. `PC_IDS`가 비어 있지 않을 때만 해당 PC를 검사합니다. 기본은 폐기되지 않은 전체 등록입니다. 확인 로그에는 서버 버전, 두 OS 권장판, 각 PC의 런처 권한과 대상 버전 허용 여부가 나옵니다. 30일 이상 미접속은 경고입니다.

  ```bash
  "$server" overview --rollout-check --expect "$Expected" --active "$SITE_ACTIVE" --config "$SITE_CONFIG" ${PC_IDS:+--clients} ${PC_IDS:+"$PC_IDS"}
  ```
- 서버 등록 목록은 `client list` 간단 표, `client list --details` 키·주소·권한 상세, `client list --json` 자동화용입니다. `client stale`은 30일 이상 미접속, 기록 미확인 및 동일 단일 IP의 등록 후보를 표시합니다. 공용/NAT 주소에서 같은 IP는 같은 PC를 입증하지 않습니다. 접속은 1.1.5 서버의 인증 성공 Catalog를 기준으로 최대 10분 단위로 관측합니다. 버전은 런처가 보낸 값을 표시합니다. 이전 런처의 고정 `1.0` User-Agent와 이력 없는 PC는 버전을 미확인으로 표기합니다.
- `client revoke --client id-a,id-b --dry-run`으로 미리 보고, `client revoke --client id-a,id-b`나 `uedt-revoke-pc id-a id-b`로 폐기합니다. 세 명령 모두 서버 설정 위치를 사용합니다. 짧은 명령은 설치형 기본 경로를 쓰며 수동 배치에서는 `SITE_ACTIVE`와 `SITE_CONFIG`를 환경 변수로 넘깁니다. 미리보기에서 접속·버전, 최근 7일과 이력 미확인 경고를 확인합니다. 화면에 표시한 ID를 다시 한 번 정확히 입력합니다. 콘솔 22에도 같은 흐름이 있으며 13 → 4 단일 폐기도 같은 확인을 씁니다.
- 성공한 `update-site apply`는 `~/bin/uedt-clean-logs`를 자동 설치·갱신하고 기존 다른 파일은 같은 폴더에 고유 백업으로 보관해 결과 화면에 경로를 표시합니다. 기본 20개를 남기며 `~/bin/uedt-clean-logs --keep 30`으로 직접 조정할 수 있습니다. 서버 경로 찾기의 새 로그도 `~/uedt-update-logs/checks/uedt-server-paths.<고유값>.log`로 보냅니다. 이전 홈의 개별 overview·서버 경로 찾기 로그는 자동 수집합니다. 반영 로그, 번들, 키 백업은 독립된 보호 경로입니다. 마지막 줄에 나온 암호화 키 백업을 서버 밖 승인 저장소에 별도 보관합니다.
- Linux 값 블록은 `linux_user`와 `id -un` 일치, `launcher`의 일반 실행 파일 및 실행 가능, `client_conf`의 일반 파일·읽기 가능·실제 등록 사용자 소유를 한 번에 점검합니다. `Test-Path -LiteralPath -PathType Leaf`를 사용한 Windows 점검은 현재 실행 계정, `$Launcher`, `$Config`의 값과 파일을 모두 표시하고 누락을 모아 출력합니다. 포터블 Windows 설치 루트가 기존 폴더를 가리키면 `doctor --update-folder` 결과도 확인합니다.

## 리뷰 및 검증 근거

| 점검 | 확인한 경계 |
|---|---|
| 경로와 링크 | 환경 점검은 서버 JSON에서 계산한 HEAD와 입력 경로를 대조합니다. 로그 정리는 운영자 소유의 실제 디렉터리와 단일 링크인 일반 파일을 사용합니다. 심볼릭 링크 뒤의 파일은 열지 않습니다. |
| 경합과 실패 복구 | 일괄 폐기는 기존 writer 잠금 안에서 미리보기와 자격·정책·접속 관측을 재검사합니다. 저널로 자격 커밋과 정책 저장 사이의 중단을 이어받습니다. 적용 중 일괄 폐기의 모든 대상은 HTTP에서 차단됩니다. |
| 권한과 비밀 | 폐기 권한은 기존 운영 계정 범위입니다. 접속 기록에는 시각과 런처가 보낸 버전만 저장합니다. 베어러 토큰, 인증 서명과 사설 키는 운영 출력으로 전달하지 않습니다. |
| 구버전 상태 | 1.1.3 등록의 기존 자격과 1.1.4 단일 폐기 저널 형식을 지원합니다. 기존 JSON 목록 필드를 보존했습니다. 1.1.5부터 실제 폐기에는 터미널의 정확한 ID 재입력이 필요합니다. |

기존 단위 시험의 기대값은 변경하지 않았습니다. 새 단위 시험은 잘못된 확인과 누락 ID에서 무변경을 검사하고, 자격 커밋 직후 중단과 재개에서 대상 차단·정책 제거·감사 중복 방지를 확인합니다. Docker 재현 도구는 1.1.3 태그 빌드로 일곱 등록을 만들고, 사전 배포된 1.1.4 번들로 연속 폐기 두 건이 성공하는지 확인합니다. 누락된 ID에서 같은 문구와 1.1.4 폐기 하위 명령의 상세 옵션 거부를 상태 변경 없이 재현했습니다.

| 시험 | 추가한 판정 |
|---|---|
| 단위 시험 | 미리보기와 확인 취소 시 무변경, 두 등록의 원자적 권위 커밋, 경계에서 중단 후 재개와 감사 중복 방지 |
| Rocky CLI·콘솔 | 실제 인증 Catalog의 관측, 최근 접속 경고, 잘못된 입력 시 무변경, 일괄 폐기, 단일 IP와 /32가 같은 후보로 표시, 반영 점검의 대상 및 버전 판정 |
| Rocky systemd 반영 | 기존 사용자 스크립트 백업, 점검 로그 기본 20개, 기존 반영 기록·번들·키 백업 보존, 키 백업 경로가 결과의 마지막 줄에 표시 |

2026-12-07 Rocky 8.4, Docker ext4 볼륨, UID 1000, `/tmp` `noexec` 환경에서 후보 CLI·콘솔을 실행했습니다. 인증 성공 Catalog의 시각·버전 관측, 최근 접속 경고, 두 ID의 일괄 폐기, 잘못된 입력·비대화형 실행의 무변경, 실제 양 OS 게시·승격 뒤 전체 및 선택 PC 점검을 확인했습니다. 이전 활성 DLL의 제품 버전을 따로 읽는 경로도 확인했습니다. 현장 등록이나 회사 계정은 사용하지 않았습니다.

1.1.4 비교 번들 SHA-256은 `29be700cdd5c6a483420da24d6b4766aeb3a4c8642449dfe3b54275f6c299ad2`입니다. 첫 로컬 전체 시험의 Docker `overlayfs`는 권위 저장소에서 거부되었습니다. 검증 기준과 기존 테스트를 유지하고 ext4 및 보호된 임시 폴더로 옮겨 재검증했습니다.

- 구현 커밋 `26c5d7ea6ec7da058d22814dd563dedc01fd00ac` 기준 Linux 전체 시험은 2,331개 통과, 1개 Windows 전용 제외, 실패 0이며 Release 빌드의 경고와 오류는 각각 0입니다. 재시도 전 로그는 overlayfs 시험 1,032개 실패와 공유 쓰기 가능한 임시 경로를 사용한 ext4 시험 40개 실패로 각각 남겼습니다.
- Rocky 8.4 systemd·XFS, 비root UID 301, noexec /tmp에서 1.1.4 → 1.1.5 적용·재실행·1.1.4 원복을 시험했습니다. 적용 결과의 키 백업 경로, 외부 보관 안내, 사용자 스크립트 백업 1개, 점검 로그 20개 및 원래 자료 보존을 확인했습니다. 장애 주입 단계 이후 재개와 서명 키 검증, 양 OS 승격, 권한 확인, 암호가 로그에 남지 않는 조건도 통과했습니다. 이 반영 스크립트의 첫 합성 1.1.5 후보 번들 SHA-256은 `4e2a0cdc056047cdcf6189a5057c5ffc54373aebdbf7c2fd1decbc41c366d2ce`입니다.
- 최신 정확한 PR head의 Windows·Ubuntu CI 판정은 [PR #124 체크](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/124/checks)에서 확인합니다. 회사 서버와 실제 등록 PC는 이번 검증에서 사용하지 않았습니다.
