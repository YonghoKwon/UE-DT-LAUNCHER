# 구현 계약과 코드 지도

변경하는 영역의 계약과 관련 시험을 함께 확인합니다. 실행 절차는 [업무 문서](../README.md), 작업 승인과 Git 규칙은 [AGENTS.md](../../AGENTS.md)에 있습니다.

## 코드 지도

| 위치 | 책임 |
|---|---|
| src/UeDtLauncher/Program.cs | GUI/CLI 명령 |
| src/UeDtLauncher/Cli/ | 책임별 CLI handler·인수/도움말·upload 명령 |
| src/UeDtLauncher.Core/Distribution/ReleaseUploader.cs | 셸 없는 OpenSSH 전송·프로필·실패 단계·dry-run |
| src/UeDtLauncher.Core/Distribution/UploadPreflight.cs·UploadWork.cs·UploadPresentation.cs | 변경 없는 접속 점검·소유 작업 사본 정리·사람용 출력 |
| src/UeDtLauncher.DistributionServer/OperationsConsole.cs | 동작별 lease·확인 입력을 사용하는 서버 운영 콘솔 |
| src/UeDtLauncher/Gui/ | programmatic Avalonia View·ViewModel·시각 토큰 |
| src/UeDtLauncher.Core/ | 공용 assembly, Distribution 메타데이터·경로·이미지 |
| src/UeDtLauncher.Core/*.cs | 엔진·보안·transaction·IPC 소스. GUI는 Core project reference만 사용 |
| src/UeDtLauncher.Agent/ | Windows Service/Linux systemd Agent |
| src/UeDtLauncher.DistributionServer/ | 파일 권위 저장소 기반 접수·승인·서명 게시·인증 API |
| src/UeDtLauncher.Tests/, tools/test-distribution-e2e.sh | 자동화·실제 프로세스 E2E |
| tools/ConsoleStreamHarness/ | 테스트 전용 소유 콘솔/핸들 검증. 제품·공식 publish graph에는 포함하지 않음 |
| installer/windows/, packaging/linux/, .github/workflows/ | 설치본·nginx·서비스·CI |

## 보존할 경계

### 서버 접수·게시·승격

- 콘솔은 기존 명령과 같은 내부 경로·확인을 쓴다. 선택형 HTTP 쓰기는 등록키 서명·본문 결속·IP/CIDR·기존 정확 grant와 별도 upload grant가 적용되는 `/releases/_uploads/` 접수에만 허용한다. HTTP는 승인·승격을 수행하지 않는다.
- FTP는 같은 마운트의 완료 폴더를 원자 이동한다. 검증용 snapshot이 pending으로 확정된 뒤에만 승인된 원본 파일과 빈 폴더를 정리한다. 실패 자료는 작업 ID와 보존 경로를 표시하며 기존 retention 확인 절차를 사용한다. 참조와 파일 신원을 확인할 수 없으면 자료와 journal을 보존한다.
- 회사 서버 일괄 반영은 미리 본 런처 ID·메타데이터 SHA-256을 실제 게시와 대조하고 OS별 revision으로 승격한다. 기존 동일 게시본 확인에는 권위 카탈로그의 메타데이터 해시를 사용한다. 등록 PC 권한 변경은 같은 미리보기의 fingerprint를 쓰기 잠금 안에서 대조한다.
- ZIP + 외부 release.json을 비공개 snapshot으로 검사하고 관리자 승인 후 게시합니다. 업로드 프로그램을 서버에서 실행하지 않습니다.
- .uploading/한 파일만 도착한 상태를 게시하지 않습니다. 동일 릴리스 식별자 덮어쓰기를 허용하지 않습니다.
- `uedt-server app add`는 FTP 최상위의 `<id>-<version>-<os>.zip`과 같은 stem의 `.release.json` 또는 직계 완료 폴더의 기존 파일 짝을 읽습니다. 승인한 경로, 파일 신원, 릴리스 ID와 SHA-256을 비공개 작업에 기록합니다. 운영 계정이 소유한 파일만 권한을 조정하고 같은 저장소의 사본을 기존 FTP 저널로 접수합니다. 게시 Manifest의 서명과 실제 파일 크기를 확인한 뒤 일치하는 원본과 비어 있는 운영 계정 소유 완료 폴더를 정리합니다. FTP에 보존한 파일과 폴더는 백업과 반영 사전 점검 전에 확인할 경로로 표시합니다.
- `app status`는 권위 저장소의 한 세대에서 게시·권장·작업을 읽습니다. `app promote`와 `app rollback`은 번호 목록에서 선택한 릴리스 ID와 권장 revision으로 확인합니다. 기존 접수·승인 작업이 진행 중이면 기존 작업과 새 목록을 먼저 선택합니다. `--select`는 새 목록을 바로 열고 `--session`은 기존 확인 문구를 사용합니다. 첫 게시에서 PC를 선택하면 콘솔의 트랙 추가와 같은 정책 편집·확인 fingerprint·감사 경로를 사용합니다.
- approve는 게시만 한다. 첫 버전도 명시적 promote가 필요하며 PC별 추천은 현재 허용된 승격 이력의 마지막 판이다. 프로젝트/환경/채널/플랫폼을 섞거나 미승격판으로 fallback하지 않는다.
- 승격/감사 기록은 한 transaction, expected revision 재검사를 사용한다. same-target/current-revision은 no-op이며 승인/서버 재시작은 이력을 변경하지 않는다. 승격은 다운로드 grant·설치·실행 티켓을 변경하지 않는다.
- Catalog의 release/promotion은 동일한 authority HEAD 세대에서 읽는다. 새 selectionPolicy 요청은 전체 허용 목록, 구형 요청은 승격된 허용 목록만 제공한다. 인증·권한·fresh sequence·서명·요청 결속을 유지한다.
- 프로젝트 정보도 같은 HEAD에서 읽고 변경과 감사를 한 번에 게시한다. 첫 프로젝트 정보 변경의 서버 권위 형식은 3이며 기존 archive 기록을 보존한다. 형식 3의 후속 archive는 형식을 유지한다. 클라이언트 서명 Catalog 형식은 2를 유지한다. 프로젝트 이미지는 기존 릴리스 grant·인증·IP 검사 뒤 현재 해시만 제공한다. 오프라인 백업과 복원은 현재·직전 이미지의 inventory와 해시를 검사한다.
- 프로젝트 정보 적용과 dt-setup의 update·rollback은 같은 카탈로그 형식 배타 잠금을 사용한다. 설치기는 잠금 안에서 서비스 중지 전 호환성을 확정하고, 프로젝트 정보 적용은 dt-setup의 현행 게시본에서 수행한다. archive의 maintenance 잠금 계약을 유지한다.
- promotion migrate --dry-run/--apply는 현재 파일 형식에서 읽기 전용 no-op이다. 구형·혼합·손상 root는 변경 전 거부한다. 구형 저장소는 파일 이름으로만 판별하고 열지 않는다.
- Catalog sequence reservation은 exclusive 인증 서버 수명 안에서 최대64개 high-water를 commit한 뒤 발급한다. 실패/재시작으로 번호를 재사용하지 않고 overflow/잘못된 순번 문서은 차단한다. 정상 예약은 복원 순번 우회가 아니며 Catalog/권한 캐시와 혼용하지 않는다. 비교의 느려진1연결·누락 지표를 숨기지 않는다.

### 인증·권한·요청 한도

- 단일 PC 등록의 주소 확인은 기존 요청 서명 challenge 경로의 별도 미인증 조회다. loopback TCP peer에서만 nginx가 덮어쓴 단일 주소 헤더를 사용한다. 확인값은 요청이 서버에 도달한 주소의 참고 자료이며, 허용 IP/CIDR은 운영자가 별도로 확인해 명시하고 미리보기와 등록 확인을 거친다. 인증 challenge 한도와 주소 확인 한도는 분리한다.

- 실제 IP/CIDR + PC 인증키(기존 HTTPS/Bearer는 토큰)를 목록·Manifest·이미지·파일·Range 모두에 적용합니다. 공개 정적 경로 우회를 만들지 않습니다.
- 요청 서명은 schema 3·별도 .keycred만 사용합니다. 개인키를 GUI에 공유하거나 임의 URL 서명 IPC를 만들지 않습니다. challenge는 monotonic 만료·재시작 무효화, 살아 있는 nonce는 용량 확보를 위해 제거하지 않습니다.
- Catalog 요청 결속은 실제 성공한 송신 요청과 비교한 후 해석/sequence 저장합니다. nginx 이중 인증과 권한 허용 캐시는 금지합니다. 같은 root의 인증 서버는 하나만 실행합니다.
- 같은 Catalog 신뢰 파일을 쓰는 프로세스는 요청 전부터 서명·freshness 검증 및 순번 저장까지 `catalog-trust.lock`으로 직렬화합니다. 전송 상한은 429 대기 예산, 허용된 각 시도의 HTTP 시간, 최종 응답 본문 및 검증·저장 시간을 포함합니다. 요청 서명 방식은 challenge 조회와 만료된 challenge 갱신에 필요한 HTTP 시간도 포함합니다. 잠금 대기는 이 상한과 해제 여유를 포함하며 호출자 취소를 따릅니다. 별도로 도착한 오래된 순번은 계속 거부합니다.
- 기존 HTTPS/Bearer를 유지합니다. 사용자 승인한 schema 3 사내 HTTP는 요청 서명·재사용 차단·Catalog 요청 결속을 모두 요구하며 Bearer/무인증으로 후퇴하지 않습니다. Metadata 서명·해시·경로 검사를 완화하지 않습니다. 개인키·토큰·Authorization·Signature·challenge를 로그나 Git에 넣지 않습니다.
- token 관리 ID와 비밀을 분리한다. 명시된 만료 이후 최초 latch를 기록하며 무기한 자격은 null을 보존한다. 수명 변경·최초 만료 latch·audit은 함께 HEAD로 게시이며 시계 역행으로 latch를 풀지 않는다. 권한 허용 캐시는 금지한다. 요청 한도는 opt-in, 초과 시 메모리 큐 없이429다.
- limit 시간/HTTP file barrier는 내부 시험 seam만 사용한다. 정상 동시성·429·슬롯 반환·만료/audit 원자성을 actual HTTP로 검증하고 검사 우회 CLI를 만들지 않는다.

### 서버 저장·백업·복원·정리

- 복원 활성화는 원본 일치만으로 충분하지 않다. 릴리스 tuple·Manifest 서명 ID/알고리즘·전체 파일 hash/inventory를 별도 검사한다. 확인할 수 없는 이전 signing identity는 staged 점검 대상으로 남긴다.
- stage 전체 exclusive target reservation, live lease 이후 staged fence 검사, source/target canonical lock ordering을 유지한다. 필수 source/snapshot/active/release의 양방향 inventory/hash와 policy를 검증한다. incomplete retention backup·staged authority·기록 없는 누락은 거부하고 fence 제거는 마지막이다.
- incomplete legacy retention journal을 자동 채택하지 않는다. candidate directory identity와 durable move/delete intents를 유지하고 이동 후 source 재수집을 금지한다. 잔여 승인 파일만 검사·삭제하며 완료 삭제 ledger/audit를 보존한다.
- retention은 명시 선택 failed/rejected·참조 없는 processing 자식만 허용한다. public/모든 promotion/pending/active 보호, 고유 plan/fingerprint·참조·전체 hash 재검사, quarantine/journal을 유지한다. 완료 계획은 재생성 자료에 재사용하지 않는다. 링크/audit/history를 삭제 대상으로 확대하지 않는다.
- 공개 릴리스 버전 정리는 트랙별로 적용한다. 보호 대상은 현재 권장, 직전 권장, pending/processing이 참조하는 버전, 진행 중 다운로드다. 전체 serve/watch/worker가 멈춘 상태에서 HEAD·계획·전체 hash를 다시 검증하고 운영자가 확인한 대상만 archive한다. 보관 기간이 끝난 archive는 별도 확인된 계획으로 purge한다. 과거 승격 이력·감사·릴리스 ID는 보존하며 archive/purge 버전의 재승격·재게시는 거부한다.
- 첫 실제 archive 전에 오프라인 백업을 권고하고 이전 바이너리 rollback 제한을 알린다. 설치·미리보기·usage로 HEAD와 Catalog 형식을 올리지 않는다. 최초 archive에서 둘을 함께 올리며 구 설치 도구는 HEAD 사전 점검에서 차단한다. HEAD 상태와 journal을 복구할 때까지 live·backup·restore를 차단한다. archive 이후 복원 활성화는 현재 원본의 archive 상태가 담긴 백업을 요구한다.
- serve/watch/긴 파일 작업/권위 세대 변경과 offline backup/restore/정리는 동일 maintenance OS 잠금 계약을 따른다. 프로세스를 도구가 종료하지 않는다. 복원은 새 빈 root·같은 origin/signer·최신 생존 source 대조이며 staged fence 제거가 마지막이다. 순번을 임의로 올리거나 client trust 삭제, 과거 폐기/정책 재활성화는 금지한다. private key를 백업 번들에 넣지 않는다.
- RetentionPlan schema2의 승인 파일/빈 디렉터리 신원만 삭제한다. 마지막 폴더 제거는 nonrecursive이며 새 자료가 있으면 quarantine/journal을 보존한다. schema1 적용·재귀 삭제·원본 재수집은 거부하고 새 계획/수동 정비를 요구한다.
- 오프라인 백업은 같은 HEAD에서 권위 파일·이벤트·감사·payload를 검사합니다. 작업별 OS 잠금과 진행 중 작업 보호를 유지합니다. 잠금 파일을 삭제하거나 긴 ZIP I/O를 공용 잠금 안에 넣지 않습니다.

### 파일 권위 저장소 보장과 대체 시험

- 빈 root의 초기화 시 같은 root를 여는 프로세스는 예약 전에 직렬화합니다. 예약이 만들어진 뒤 writer를 획득하고 staging의 mount·소유 marker·generation 0 문서를 다시 확인한 후 같은 mount에서 덮어쓰기 없이 게시합니다. 초기화에 사용한 잠금은 첫 open의 검증과 복구가 끝날 때까지 유지합니다. 중단된 초기화는 소유 marker와 확인 가능한 파일만 이어받습니다. 읽기 전용 점검의 staging mount 확인도 초기화와 직렬화합니다.
- 접수 경로 준비는 open의 writer lease 안에서 끝냅니다. Windows 초기화 디렉터리 게시와 open의 저장소 검증·maintenance lock 획득에서 OS 공유 위반 또는 접근 거부가 발생하면 최대 6회, 예정 대기 합계 1,575ms로 다시 시도합니다. 재시도 횟수·대기·결과는 `AuthorityWindowsRetry`에 기록하며 지속 거부는 실패합니다.
- 백그라운드 접수의 작업 잠금 경합은 다음 스캔에서 다시 확인합니다. FTP 복구 목록 조회와 접수 작업의 저장소 I/O 실패는 `IntakeStorageIo`, 작업 단계, 지원 ID를 운영 로그에 남깁니다. 프로세스별로 같은 단계의 로그는 1분에 한 번까지 기록합니다.

| 기존 보장 | 파일 저장소 확인 |
|---|---|
| Catalog·promotion의 일관된 snapshot과 revision·감사 원자성 | `ReleasePromotionTests`와 `tools/test-release-promotion.py --catalog-proof`로 한 세대 조회, stale revision 거부, 동일 대상 no-op, 감사 검증 |
| 읽기 전용 이전 미리 보기, 구형 데이터 보존 | D-NB3 적용. `ReleasePromotionTests`와 `IntakeAuthorityTests`로 현재 root no-op과 구형·혼합·손상 root의 비영 종료 또는 예외, inventory·hash 무변경 검증 |
| 순번 예약의 원자성·재시작 내구성·소진 차단 | `CatalogSequenceAllocatorTests`와 `tools/test-catalog-sequence-restart.py`로 HEAD high-water·다음 블록 및 challenge 재시작 검증 |
| 자격 상태와 감사 원자성, 시계 역행과 동시 만료 | `CredentialLifecycleTests`의 쓰기 경계 고장 주입, actual HTTP와 시계 seam, 만료 이벤트 수 검증 |
| 일관된 오프라인 백업·복원, 최신 권위와 공개 펜스 | `DistributionBackupTests`와 `tools/test-distribution-maintenance.py`의 최신 source·양방향 inventory·payload 검증 및 활성화 |
| 작업 보호, 정리 journal·감사, 복구 후 남은 변경 | `IntakeAuthorityTests`와 `RetentionMaintenanceTests`의 작업 claim, 삭제 intent, ledger, HEAD 전후 실패 검증 |
| writer 중 snapshot 일관성 및 중단 후 복구 | `tools/AuthorityHarness`의 NTFS·ext4·XFS `platform-suite`에서 열린 독자와 저장 경계별 소유 프로세스 강제 종료 |

이전 SQLite 운용 계약과 검증 결과는 [결정 이력](../../AGENTS.md)과 [승격 검증 이력](../README.md)에 보존한다.

### 설치·transaction·runtime 실행

- 클라이언트 추가 패키지의 URL과 크기는 다운로드 전에 확인한다. 선택 패키지의 검증 실패는 개별 건너뛰기로 기록한다. ZIP·선택형 7z는 별도의 비공개 준비 폴더에서 처리하며 링크, 호스트 경로 규칙에 따른 충돌과 중복, 250,000개 초과와 500 GiB 초과 확장을 거부한다. ZIP은 기록된 파일 크기 안에서 스트리밍한다. 7z는 `security.sevenZipExecutablePath`의 검증된 절대 경로로 실행하고, 선언 항목 검사와 실제 추출 트리 검증을 거친다.
- Windows 패키지 적용은 백업과 `Applying` 기록이 디스크에 저장된 뒤 기록된 설치 경로에 파일을 생성한다. 복사 도중 중단되면 복구가 해당 경로의 부분 파일을 지우거나 백업을 복원한다.
- Windows에서 경로 길이 때문에 따로 저장한 새 설치의 첫 적용은 서명 Manifest의 파일 크기와 SHA-256을 저널에 함께 기록한다. `Applying` 중단을 복구할 때 현재 있는 대상 파일을 모두 대조한 뒤 일치한 파일만 지운다. 대상이 일반 파일이 아니거나 기록과 다르면 파일과 저널을 보존하고 다운로드 전에 중단한다.

- 설치·상태·잠금·PID는 프로젝트/환경/채널/버전/OS별 격리입니다. 기존 설치·사용자 데이터는 승인 없이 삭제하지 않습니다.
- 실행 시작과 모든 설치 변경은 InstallationMutationLease로 직렬화합니다. Prepare의 복구보다 먼저 검사하고 Running/LaunchPending/Unknown에서는 설치·state·backup·journal을 변경하지 않습니다.
- runtime 기록의 필수 필드·중복·상태별 관계를 검사합니다. 누락 필드를 enum 기본값 Quiescent로 인정하지 않습니다. inspect/dry-run과 거부된 복구 요청은 파일을 생성/변경하지 않습니다.
- 서비스 잠금 → 설치 ID 정렬 잠금 순서를 지킵니다. 단일 service snapshot에 시작 전 barrier를 기록하고 health 성공 기록 전에는 안전 상태로 풀지 않습니다. 기존 active/failure 기록은 명시적 확인 전 자동 통합하지 않습니다.
- 공유 InstallDir의 portable→관리형 migrate apply를 재활성화하지 않습니다. import는 잠금 후 metadata를 다시 읽고 staging을 재검증합니다. 중단 transaction이 있으면 직접 실행하지 않습니다.
- 테스트 전용 fault harness는 설치/공식 publish graph에 넣지 않습니다. 공개 CLI/환경변수로 장애 주입·가짜 종료·검사 우회를 제공하지 않습니다.
- 회사 반영 도구는 버전·승인 번들 해시를 개인 진행 기록에 결속한다. 서버 갱신과 원복은 `dt-setup` 잠금 안에서 후보 번들 및 직전 게시본을 대조하고 동일 반영의 미완료 transaction만 이어받는다. 성공한 백업의 해시와 설정 사본을 다시 확인한 뒤 서버를 갱신한다.
- 이름/PID만 보고 종료하거나 host 소멸/timeout을 Quiescent로 바꾸지 않습니다. runtime-host가 표준 후손 종료를 확인해야 하며 추적 불가 플랫폼에서 우회 실행하지 않습니다.
- 관리형 실행 기록은 Agent 소유입니다. 티켓은 private pipe로 전달하고 실제 OS peer/생성 식별자/시도에 결속합니다. GUI에 보호 state 쓰기 권한이나 임의 원격 실행 IPC를 추가하지 않습니다.
- service-run의 자동 kill·버전 handoff·health 실패 자동 rollback을 금지합니다. 수동 정지 확인은 관리자/portable 소유자 권한과 보존 기록을 요구하며 OS 종료 증거로 표시하지 않습니다.
- runtime-host는 악성 동일 사용자 격리 경계가 아닙니다. 외부 실행 broker·수동 EXE는 보장 범위 밖입니다. 테스트 정리는 직접 생성해 보유한 handle만 사용합니다.
- 병렬 작업 실패 시 형제 작업을 취소하고 모두 종료한 뒤 반환합니다. transaction 적용은 직렬로 유지합니다.
- 파일 재사용의 로컬 기록은 힌트이며, 인증된 대상 Manifest와 복사 결과 해시가 신뢰 기준입니다. 원본 수정·hard link를 금지합니다.
- IPC v1 framing·조회·streaming 의미를 보존합니다. runtime-supervision-v1 capability 없는 변경 요청은 업그레이드 안내로 거부합니다.
- launch-begin이 확정한 선택을 host session에 고정한다. 데이터 plan의 ReleaseId/설치 경로/attempt/owner 관계를 검사하며 rootDirectory 누락을 명시적 null(기본 루트)로 보충하지 않는다.

### 관리형·portable 클라이언트

- Windows portable은 위치 변경, 설치·업데이트, 단순 폴더 복원에서 앱이 사용할 최종 설치 경로에 259자, 상위 폴더에 247자 한도를 적용한다. 런처가 다루는 준비 파일에는 .NET의 긴 경로를 사용한다. 단순 폴더에서는 다운로드 임시 파일, 교체 준비 폴더, 직전 보관·보존 폴더와 잠금 파일 이름까지 검사한다. 준비 파일과 세대별 작업 기록은 기존 위치에 둔다.

- `upload`는 셸 없이 SSH 실행 파일을 호출하고 실패한 전송 뒤 이름을 바꾸지 않는다.
- 관리형 GUI/CLI는 ManagedClientContext의 selection-only 설정과 Agent IPC를 사용한다. 운영 URL 누락을 portable/legacy fallback으로 해석하지 않는다. 보호 설정·credential·Manifest·설치 상태 직접 읽기/열거로 Agent 응답 누락을 보충하지 않는다. 관리형 로그는 사용자 저장소다.
- CLI `list`·`status`는 허용 Catalog를 플랫폼·프로필로 필터링한다. 상태는 동일 트랙의 정확한 선택과 Agent 또는 portable 설치 검사 결과를 대조한다. 이전 설치 기록은 확인 중인 버전과 구분한다. 조회는 앱 파일 요청, 설치, 실행을 수행하지 않는다.
- 관리형 직접 복원은 ManagedClientContext.Bind로 정확한 선택만 묶는다. VersionedReleasePaths.Bind는 portable에만 적용하며 managed client의 로컬 install root를 요구하지 않는다. 구형 Agent의 ClientPresentation 누락은 보조 기능 갱신 안내이며 권한 우회가 아니다.
- 적용 완료/조회 필요/결과 불명을 구분한다. 완료 뒤 주/상태/재시도/F6는 조회만 하며 응답 유실을 자동 복원 재적용으로 처리하지 않는다. 설치 변경 성공은 오래된 재개 힌트를 해제한다.
- Portable 정리는 정확한 선택의 설치 lease→runtime→미완료 journal 검사 후 staging/기존 보관 정책 범위만 처리한다. resume cache·공개/다른 버전 파일을 임시 파일로 삭제하지 않는다. 폴더 열기는 존재 여부를 확인하며 폴더를 생성하지 않는다.
- Windows runtime 호스트 연결은 OS 프로세스 소유자와 생성 신원, 티켓을 대조한다. 시작 경로와 OS 이미지 경로가 다르면 양쪽의 열린 파일에서 같은 로컬 볼륨 GUID 경로와 파일 ID를 확인한다. 이 비교는 실행 파일 자체의 리파스 지점과 다중 하드링크를 거부한다.
- GUI 프로필은 화면 정책입니다. Agent의 보호된 운영 설정·credential·서버 권한과 분리합니다. 정확한 선택을 다른 버전으로 몰래 대체하지 않습니다.
- GUI 설정 탐색은 explicit --config → 실행 파일 옆 화면 설정입니다. 서비스 전용 관리 설정으로 자동 fallback하지 않습니다. 관리형 운영 값은 Agent 설정을 사용합니다. 구성이 없으면 화면 설정 생성/관리자 요청을 안내하며 기존 파일은 자동 이동·수정하지 않습니다.
- Windows portable 마법사는 실행 계정의 LocalAppData에 같은 SID의 키와 에디션·EXE 경로별 설정을 저장합니다. 공용 EXE는 사용자별 링크의 명시 설정으로 실행합니다. 자동 ACL 복구는 현재 계정이 소유하고 허용된 DACL만 가진 전용 저장소에 한정하며 다른 소유자, 명시적 거부, 링크와 관리형 자격 저장소를 보존합니다.
- Windows 등록 바로가기 이름은 바탕화면에서 `DT Launcher`로 고정하고 시작 메뉴에서는 에디션별 이름을 사용합니다. 기존 링크는 런처 설명·대상·인수·작업 폴더가 일치할 때 사용합니다. 새 링크를 게시한 뒤 같은 프로필로 확인된 이전 링크를 정리합니다.
- Windows·Linux portable 설치는 같은 설정 파일의 읽은 세대를 검증하고 작업 동안 제품의 설정 교체를 차단한다. Windows는 파일 공유 제한을, Linux는 실제 설정 파일의 inode 공유·배타 잠금과 현재 경로의 identity 대조를 사용한다. Linux는 실행과 설치 위치 변경의 상대 경로를 사용자가 지정한 설정 경로로 해석하고 실제 파일을 잠그고 교체한다. 첫 설치 위치 변경은 설정 파일별 저장 잠금, 기존 설치 잠금, 설정 원본 재검사를 사용한다. 선택한 배포의 실제 하위 경로에서 쓰기 검사를 하고 변경 범위를 확인한 뒤 저장한다.
- `install-location set --move-installed`는 GUI와 같은 서명 배포 재설치·활성화 경로를 사용한다. 기존 설치 lease와 별도 대상 상태 세대로 격리하고, 작업 표식과 서명 Manifest에 결속해 재개한다. 대상 파일 전체·새 런타임 신원·최신 권한을 검증한 뒤 설정을 교체한다. 원본 설치와 사용자 데이터를 보존한다. Linux 설정 교체는 기존 소유자·권한·ACL을 보존하고 상위 디렉터리를 동기화한다.
- Linux portable `install-location adopt`는 보관 안내 전에 서비스 구조 호환을 확인하고 수동 파일이 남은 경로를 변경하지 않는다. 호스트의 스트리밍 종료 확인을 요구하고, 읽을 수 있는 프로세스나 관리 실행 상태에서 실행이 감지되면 보류한다. 대상 옆의 비공개 작업 폴더에 기본 ACL·setgid 상속 규칙을 적용하고 생성 위치에 보관한다. 기존 파일을 덮어쓰지 않는다.
- Linux 채택 설정 전환은 계정 전용 폴더와 잠금을 사용한다. 교환 전에 원래 설정 내용·해시, 생성한 새 설정 바이트의 해시, 설치 신원과 미완료 기록을 내구성 있게 저장한다. 교환 전후에 설정 파일과 대상 경로를 대조하고, 교환 후에는 실제 설정이 가리키는 설치를 검증한다. 미완료 전환은 다음 설정 읽기에서 원래 inode로 복원하며, 서로 다른 파일이나 편집이 발견되면 보존한다. 복원 결과는 표준 오류 한 줄과 전환 폴더의 로그에 남긴다. 검증을 마친 완료 기록을 먼저 저장하고, 정리는 검증한 핸들의 신원과 고정된 디렉터리 엔트리를 다시 대조한 뒤 수행한다.
- Windows portable의 선택 업데이트를 새 위치에 설치할 때 이전 설치와 선택 버전의 기존 경로를 잠금 순서에 맞춰 확보한다. 이전 버전과 상태 세대는 보존하고, 새 버전의 서명된 파일과 현재 선택·권한을 확인한 뒤 새 버전의 경로와 상태만 게시한다. 설정과 메인 버튼은 같은 설치 위치 창을 사용한다.
- 단순 폴더는 `portableInstallLocations`의 프로젝트·플랫폼별 경로와 설정 세대, 공용 폴더 실행 잠금을 사용한다. 서명 Manifest를 옆 준비 폴더에 검증한 뒤 디렉터리 교체 의도를 기록한다. 재개 후 파일 복구는 실행 잠금 안에서 실제 설치 표식의 전체 배포 선택을 대조한다. 업데이트 재개는 기록의 전체 대상 선택·Manifest와 현재 설치 트랙에 결속한다. 중단 복구와 `.previous` 교체에서 파일과 설치 신원을 대조하고, 별도 파일이 있으면 목록을 보여 주고 확인을 받는다. Catalog anti-replay 상태는 디렉터리 교체 밖에 둔다.
- 관리형 진단은 표시 설정과 Agent 보호 설정의 주체를 구분하고 GUI가 credential/보호 state를 직접 읽지 않는다. portable은 Agent 요청을 하지 않는다. 진단 대상에는 모드·프로젝트·트랙·OS·정확한 버전 정책만 전달하며 임의 URL/경로는 받지 않는다.
- 관리형·portable의 작업 context/result는 같은 모드와 정확한 선택에 결속합니다. Portable은 실제 버전 경로와 로컬 runtime 상태를 표시하고 Agent 상태로 대체하지 않습니다. 문제 해결은 미설치/새 버전을 설치하지 않으며 정상 설치는 점검만, 설치된 손상 대상만 repair합니다. 복원 후 상태 재확인 실패를 복원 실패나 무조건 Ready로 오인하지 않습니다.
- 관리형 정리에 필요한 Agent 명령이 없으면 보호 디렉터리 직접 쓰기로 우회하지 않습니다. 기존 IPC와 신규 rollback-preview-v1 capability를 구분합니다.
- PreviousInstallation은 인증된 동일 track의 bounded 설치 기록 표시 힌트입니다. 현재 선택의 IsInstalled/InstalledVersion/HasBackup 의미, 실행 권한·실행 대상·백업 대상을 바꾸지 않습니다.

휴대용 런처 제거는 선택한 등록의 읽기 전용 계획과 사용자 승인에 결속합니다. 다른 등록이 쓰는 경로, UE 저장 데이터 및 소유를 확인할 수 없는 파일은 보존합니다. 3D 앱을 함께 지울 때는 확인된 설치의 manifest 관리 파일만 지웁니다. 기본 선택에서는 재인식에 필요한 기록도 보존합니다. 실행 직전에 기존 잠금과 실행 상태를 확인합니다. Windows 실행 파일의 인계 기록과 후속 프로세스의 최종 결과를 구분합니다.

### 작업 취소·재개·cache

- operation registration ACK 이전 취소 의도를 유실하지 않는다. commit 완료와 조회/실행 취소를 분리한다. launch-abort는 원래 OS requester/attempt/ticket·Host 미부착에만 허용하며 started/unknown을 해제하지 않는다. Backend token/result 계약을 실행/문제 해결에 동일 적용한다.
- 작업 control은 실제 OS owner/session 또는 관리자만 허용한다. IPC 단절은 취소가 아니다. OS 작업 잠금과 원자적 기록을 유지하며 active 작업을 discard하지 않는다. commit 이후 취소는 완료 상태이며 시작 전 launch만 생략한다. cache는 명시 예산·서명된 Manifest digest·정확한 release/owner에 결속하며 완료 파일도 재검증한다. 새 launch는 온라인 권한 확인 없이 runtime ticket을 만들지 않는다.
- operation의 bounded record 읽기는 atomic replace를 허용하고 기록 잠금 순서를 유지한다. Manifest digest 재결속을 금지한다. IPC correlation은 기존 arbitrary string 계약이며 internal operation ID를 분리해 구 클라이언트를 거부하지 않는다. cancel 이후 CLI는 아직 시작하지 않은 앱 실행을 생략한다. TLS/runtime fixture를 무인증으로 낮춰 제품 정책을 우회하지 않는다.
- resume cache는 신뢰된 실제 requester context를 사용한다. service identity로 보충하거나 클라이언트 owner 주장을 신뢰하지 않는다. content quota는 partial/verified/new 예약을 포함하고 owned temporary만 정리한다. discard는 비활성 기록의 `Discarded` 보관본을 먼저 쓴 다음 원본 이름을 제거한다. 원본 이름이 남아 있는 동안 원래 단계·시각이 조회와 재배치 차단의 기준이다. 보관본은 이전 런처도 재개할 수 없으며 ID 재사용을 거부하고 active lock inode를 삭제하지 않는다.
- Portable 캐시는 기본 4 GiB이고 명시 0은 비활성이다. 현재 OS 사용자·정확한 릴리스·서명 Manifest digest에 결속해 새 셸에서 재사용한다. 설치 성공 후 해당 캐시만 정리하며 실패·중단에는 보존한다. 작업 제어와 관리형 캐시는 실제 requester owner/session에 결속한다.
- 다운로드 GET/HEAD의 429 자동 대기는 작업 내에서 공유하며 요청당 재시도·대기 및 작업 진행 정체 한도를 적용한다. 대기 뒤 새 challenge와 요청별 nonce를 사용하고 429 응답의 Range 부분 파일을 보존한다.
- 재개 표시와 적용은 같은 선택·Manifest digest·재개 가능한 phase·runtime 상태 판정을 사용한다. operation-resume의 선택은 기존 서버의 exact 검증과 일치시키며 다른 operation 제어 명령에 임의 선택을 허용하지 않는다. 정상 Running은 안내 상태이고 변경은 차단하되 새 오류 지원 ID를 만들지 않는다.
- 재시도 context는 설정 준비 전에 결속한다. Catalog 갱신으로 effective selection이 달라지면 이전 설치/runtime 표시를 무효화하고 새 Check 결과만 적용한다. commit 뒤 비취소 실행/Integration 오류는 설치 Completed를 보존하며 원래 지원 ID의 Check-only 안내로 연결한다.

### 진단·예약 점검

- Doctor selected release는 target/권한 확인을 거친 optional 정보다. schedule 진단/설치 상태에 같은 선택을 사용하고 default config로 다시 선택하지 않는다. Healthy와 preparation/status를 혼동하지 않는다.
- scheduled-check는 기본 disabled/주기 명시/중복 skip이며 조회만 한다. SelfUpdateManager·service-run·engine apply·launch를 예약 경로에서 호출하지 않는다. template은 비활성이고 task/service/account를 현재 호스트에 등록하지 않는다. 신뢰 기록/진단 로그 외 payload/state/backup/runtime 변경을 금지한다.
- 오프라인 doctor는 읽기 전용으로 진단한다. Linux 채택의 미완료 설정 전환은 공통 설정 읽기 단계에서 먼저 복구하고 출력과 로그에 남긴다. 검사 전용 설정 로딩은 legacy migration을 수행하지 않으며 credential 경로 조회는 순수 계산이다.
- 온라인 점검은 기존 인증/서명/요청 결속/sequence 검증과 anti-replay 신뢰 기록을 유지한다. 점검과 조회 재시도가 설치·실행·복원으로 바뀌지 않게 한다.
- Portable 런처 업데이트 진단은 사용자·부트스트랩 폴더·설정 절대 경로·에디션에 결속한 최근 기록이다. Windows는 사용자 저장소 쓰기에 실패했을 때 경로 분리·소유권·ACL을 확인한 런처 폴더 아래 계정별 진단 폴더에만 대체 기록을 쓴다. 보호 경로를 확정할 수 없으면 대체 위치 쓰기도 차단한다.
- `doctor --online`과 `doctor --summary`는 최근 업데이트 진단을 읽고 현재 실패를 기록으로 확인할 수 없으면 같은 경로 검사를 읽기 전용으로 수행한다. 현재 검사 결과를 별도로 표시하며 준비도와 종료 판정을 변경하지 않는다. 슬롯 EXE는 기존 시작 확인 표식과 실행 파일 경로가 일치할 때 부트스트랩의 진단 범위를 사용한다. 로그는 단계·오류 유형과 코드·보호 항목·마스킹된 경로를 기록한다. 정상 종료는 진행 중인 런처 확인을 취소하고 최종 기록까지 최대 2초 기다린다.
- 설정·캐시·로그·런타임·임시 디렉터리가 환경 변수에서 오더라도 디렉터리나 파일을 만들기 전에 슬롯 보호를 적용한다. 슬롯을 가리키는 런처 기본 디렉터리는 프로세스 범위에서 안전한 위치로 돌리고, 명시적인 Agent 저장소와 Unix 소켓 위치는 거부한다. 런처가 시작하는 자식 프로세스도 안전한 환경을 상속한다. 외부에서 EXE를 직접 시작할 때의 .NET 번들 풀기와 진단 IPC는 관리 코드 진입 전의 호스트 작업이므로 외부 호출 환경에서 해당 경로를 슬롯 밖에 둔다.
- DoctorCheck의 passed/failed/waiting/deferred/not-applicable과 준비도 요약을 구분한다. Healthy/종료0을 설치 가능이나 사용자 쓰기 검증 성공으로 해석하지 않는다. 구형 상세 필드는 미검증이며 read-only-doctor-v1 없는 Agent에 기존 doctor를 우회 호출하지 않는다.
- 진단 결과와 재시도는 요청 당시 선택에 결속한다. 늦은 결과를 버리고 일반 오류에는 원인·다음 조치·지원 ID를 제공한다. Support ZIP의 JSON/로그에서 비밀과 사용자 경로를 제거한다.
- DoctorResponse의 envelope/검사/target 검증과 합성을 사용한다. 요청한 target은 Agent가 확인한 target이 아니다. 누락된 target/준비도/state 및 알 수 없는 state의 미검증 근거는 deferred 검사로 보존하고, 상위 Complete로 정상 승격하지 않는다. null 검사 목록/항목·대상 불일치·성공 모순은 정제된 진단 오류다.

### UE 사용자 데이터

- runtimeData는 opt-in schema 3·unreal-engine·per-user-per-release만 지원한다. GUI/IPC 입력으로 임의 경로/인수를 받지 않는다. Agent의 보호 설정으로 만든 plan을 실행 attempt·installation·실제 owner에 결속한다.
- 실행 사용자 host만 데이터 폴더를 준비한다. Agent 계정의 LocalAppData를 사용자 데이터로 쓰지 않는다. 링크·비보호 권한·설치/state/backup/credential 중첩과 기존 UserDir/abslog 충돌을 거부하며 오류 시 설치 경로로 fallback하지 않는다.
- 사용자 데이터는 payload backup/prune/rollback 대상이 아니다. 자동 버전 간 복사·공유·데이터 복원을 추가하지 않는다. 새 모드 capability 누락은 실행을 거부하고 구 설정은 그대로 유지한다.
- Linux sticky 예외는 root 소유 공용 상위 컨테이너에만 적용한다. 실제 사용자 데이터 namespace는 공용 쓰기를 거부하고 사용자 데이터/로그 양쪽의 write/flush를 확인한다.

### 에디션·설치본·CI

- Portable 자체 업데이트의 보호된 staging cache는 인증 origin·프로필·플랫폼·서명된 Manifest digest에 결속한다. `request-signature-v1`은 Range를 서명하고 HTTP 206의 범위·응답 길이·validator는 수신 후 대조한다. HTTP 200·416 또는 validator가 변경된 경우 처음부터 받는다. 429 대기와 본문 재시도는 같은 파일의 전송 예산을 공유한다. 같은 후보의 TLS·HTTP 인증 실패는 자동 재시도하지 않고 카탈로그의 다음 추천을 계속 확인한다. 슬롯과 cache는 같은 볼륨을 사용하고 실제 여유 공간과 제품 저장 한도를 검사한다. 가용 용량이 부족하거나 확인할 수 없으면 쓰기 전에 중단하고 DT 설치와 사용자 데이터를 보존한다.
- Windows portable의 **런처 업데이트 자동 적용**은 기본으로 꺼져 있다. 서명과 전체 파일 해시를 검증해 준비된 후보는 알림 영역의 유휴 세션에서만 적용한다. DT 런타임이 실행 중이거나 확인할 수 없는 경우 대기한다. 후보 확인 취소·시간 초과는 다음 확인에서 재시도하고, 후보 슬롯 손상이 확인되면 pending을 지우고 거부를 기록한다. 후보마다 자동 재시작을 한 번 기록하고 같은 설정을 가리키는 등록 바로가기를 사용한다. 기존 bootstrap의 시작 권한 조회와 trial 검증을 거친다.
- Windows portable의 수동 되돌리기는 확인된 활성 슬롯과 선택한 등록에서만 실행한다. 업데이트 잠금에서 상태를 다시 읽고 origin·버전·Manifest 해시가 일치하는 시작 실패만 원자적으로 해제한다. 정상 슬롯과 카탈로그 신뢰 기록을 보존하고, 시도 ID와 슬롯이 일치하며 두 에디션의 정상 상태가 참조하지 않는 확인 파일만 정리한다. 재적용은 기존 창의 종료와 프로필 세션 인수 뒤 확인된 1.2.4 이상 활성 슬롯이 제어한다. 등록, 권장판, 서명·파일·접근 권한과 실제 후보 프로세스의 peer·창·health 검증을 다시 확인한다. 시도 중 중단되면 다음 시작에서 실패로 복구한다.

- 일반/개발자 GUI는 LauncherBuildInfo의 컴파일 에디션으로 결정한다. config/env/실행 옵션/파일명으로 바꾸지 않는다. Core clientProfile는 CLI/legacy 선택 호환용이며 서버 권한과 혼용하지 않는다.
- General/Developer GUI의 obj/bin·assembly를 분리하고 아이콘 리소스 URI는 실제 assembly로 해석한다. 등록 프로필 role과 컴파일 에디션을 대조한다. 개발자 실행 파일은 조회·실행 전에 명시된 등록 설정의 프로필을 확인한다. 기존 역할 정보 없는 설정은 계속 사용하며 서버의 실제 grant를 따른다.
- 에디션별 portable ZIP에는 해당 실행 파일 한 개를 담고 SHA-256을 기록한다. portable 실행 파일은 자체 runtime-host 진입점을 사용한다. 관리형은 MSI에 동봉한 일반 runtime-host를 사용하며, 자동 업데이트 패키지는 두 에디션 파일을 유지한다.
- Windows x64 portable GUI와 Linux x64 portable CLI는 배포 프로젝트 `ue-dt-launcher`의 OS별 prod/stable 권장판을 인증·서명·전체 파일 해시 검증 후 자동 준비한다. 다음 시작에서 현재 권한을 조회한다. 후보의 준비 응답과 Windows 창 확인을 검증하고 시도별 확인 표식을 저장한 뒤에만 활성 슬롯을 게시한다. 재시작·빌드 정보도 확인 표식이 일치하는 활성판·이전판만 사용한다. 실패 시 직전 정상판을 시작하고 같은 판 재시도를 차단한다. 설정·credential·설치 상태·기존 self-update 입력과 pending을 보존한다. 관리형 런처는 설치본 경로를 사용하며 Agent·서비스는 자체 교체하지 않는다.
- 신규 Windows 일반 portable 첫 설정은 로컬 NTFS, 폴더·실행 파일 ACL, 경로 링크·상위 교체 가능성과 무슬롯 이력을 확인하고 등록을 시작한다. 등록 후 승인 배치 기록이 없으면 사용자에게 허용된 서명 카탈로그에서 현재 버전을 찾고 서명된 Manifest, 길이·해시가 맞는 빌드 기술자, 실행 파일 길이·SHA-256을 대조한다. 증거가 일치할 때만 기존 형식의 배치 승인 기록을 원자적으로 생성한다. 같은 기록은 재사용하고 불일치 기록은 보존한다. 등록과 요청을 재사용하여 재시도하고, 신규 설정의 기본 런처 온라인 확인이 끝날 때까지 런처 슬롯 준비를 보류한다.
- 자체 업데이트 슬롯은 서명 대상 파일과 Manifest·서명 파일을 보관한다. 슬롯으로 직접 시작해도 상위 업데이트 기록이 선택한 슬롯이고 서명된 Manifest의 다이제스트와 인벤토리·파일 해시가 맞을 때만 기본 런처를 기준으로 한다. 단순히 `launcher-versions` 아래에 설치한 portable은 EXE 옆 설정을 사용한다. 후보 경로가 불명확하면 해당 후보 내부 쓰기를 거부한다. 작업 디렉터리 기준의 기본 출력·임시 파일은 슬롯 밖의 기본 런처 폴더로 보내고 명시 출력·설치 경로가 슬롯을 가리키면 사용자에게 위치를 바꾸도록 안내한다. 파일 구성이 바뀌어 기본 런처로 돌아가면 온라인 확인 여부와 관계없이 복귀 이유를 표시한다.
- 일반 MSI는 일반/Agent, 개발자 MSI는 일반/개발자/Agent이며 같은 제품 계열의 동일 버전 중복을 차단한다. RPM developer addon은 exact base version 의존성과 별도 파일 소유권을 가진다. 실제 설치/계정은 별도 인수다.
- RPM은 고유 실행 폴더·정확한 파일 경로·data-only newc 검사·payload hash/권한 확인을 지킨다. stale wildcard/미검증 publish 생략을 금지한다. stable은 같은 commit functional gate와 signer/fingerprint 검증 후에만 공개하며 실제 인증서/설치 인수와 구분한다.
- 회사 인수 준비 도구는 미실행 계획만 생성한다. 현재 호스트의 install/service/account/reboot를 수행하지 않는다. Git 없는 mirror의 source 상태를 clean/0으로 보충하지 않으며 출처 hash·사후 copy 대조와 build attestation을 구분한다.
- 공식 MSI는 payload EXE 서명/검증 후 생성한다. 내장 CAB EXE hash/signer 검사 전 artifact를 공개하지 않는다. 실행별 WiX intermediate를 사용하고 stale MSI wildcard를 금지한다.
- headless CI는 고유 private fixture의 published 프로세스만 사용하고 allowlist summary JSON 하나를7일 보관한다. 실환경 권한 없는 테스트를 서비스/계정/인증서 인수로 바꾸지 않는다. 새 경로 보호·환경 검증이 빠진 checkpoint는 별도로 열린 상태를 유지한다.
- readiness CI는 고유한 임시 root/endpoint의 CLI·console Agent만 사용한다. 보관은 run-readiness-regression의 허용 필드 요약 JSON 한 파일·7일이며 private root/키/설정/원시 로그/예외 전문 업로드를 금지한다. 로컬 동일 명령 통과는 원격 CI 성공이 아니다.

### 성능 계측

- phase 계측의 일부 시간은 겹친다. 권위 읽기·커밋과 내부 writer 잠금 대기 등 합산 집계를 요청 latency 합계로 해석하지 않는다. 프로토콜/후보를 혼합하지 않으며 느려진 결과도 기록한다. 이번 PERF-03 미달과 unadopted signer pool을 실제 개선으로 보고하지 않는다.
- HTTP는 요청마다 HEAD 원문을 읽어 해당 경로·digest의 권위 영역을 선택하고 권한·서명을 처리한다. Catalog 응답은 색인 파일 원문을 확인한다. 자격 영역과 개별 다운로드의 색인은 검증된 경로·digest가 유지되면 파싱 결과를 재사용하고 파일 존재·링크를 점검한다. 새 참조는 원문 검증 뒤에 사용한다. 영역별 재사용 상한은 원문 16 MiB다.
- HTTP Catalog와 다운로드는 catalog 경로·digest에 결속해 처음 사용할 때 전수 검증한 release-meta 집합을 공유한다. 집합 하나를 최대 릴리스 1,024개·승격 1,024개 및 추정 4 MiB까지 보관한다. 다운로드는 선택한 릴리스·파일 경로를 다시 검사한다. jobs·sequence·events는 HTTP에서 새 HEAD를 선택할 때 확인하며 운영·백업·복구 읽기는 전체 원문을 확인한다.
- 순번 전용 커밋은 동일한 writer lease, 세대·HEAD flush, 이벤트와 감사 절차를 사용한다. release-meta 고아 정리는 게시와 시작 시 복구에서 수행한다.

## UI 규칙

- programmatic View와 LauncherVisualTokens·ViewModel을 사용합니다. 현행 레이아웃은 MainWindowEnterprise, 대화창은 MainWindowAccessibility, 피드백은 MainWindowFeedback입니다.
- 일반은 밝은 화면, 개발자는 다크 화면을 사용합니다. 창 상단과 Windows 실행 파일·작업 표시줄·트레이·바로가기는 런처의 모델 단면 아이콘을 사용합니다. 트레이 상태는 형태와 툴팁으로도 구분합니다. 런처 버전은 현재 실행 중인 빌드에서 읽고 지원 정보에 전체 버전과 에디션을 보존합니다.
- 글자 배율·앱 고대비는 사용자별 ui-preferences.json에만 저장합니다. UI 스레드에서 비동기 파일 저장을 동기 대기하지 않습니다. OS 고대비 요청을 우선합니다.
- 일반 화면은 한 버튼·친화적 오류, Agent 대신 업데이트 서비스로 표기합니다. 기술 예외·내부 경로·비밀정보를 기본 화면에 표시하지 않습니다.
- 개발자 명령을 보존하되 서버 권한을 확대하지 않습니다. Linux 패키징 배포 서버 모드 GUI는 현재 OS용 릴리스를 선택합니다.
- 이미지 누락·손상·과대 파일은 브랜드 fallback으로 처리합니다. 키보드·focus·스크린리더·DPI를 확인합니다.
- single-file 네이티브 라이브러리 포함 옵션과 XAML의 &amp; escaping을 유지합니다.
- DT 프로그램의 설치·업데이트·실행은 사용자 동작으로 시작하고, rollback은 확인 후 실행합니다. Windows 트레이의 새 버전 확인은 권장 버전과 설치 상태를 조회합니다. 런처 자체 업데이트는 에디션·설치본 정책을 적용합니다.
- 재시도 context는 첫 비동기 I/O 전에 현재 작업과 정확한 선택에 결속한다. 복원 preview 실패는 새 preview/확인으로, 정리 실패는 같은 정리로만 재시도한다. 확인 취소는 이전 presentation·선택·유효 resume를 보존한다.
- 복구 commit 뒤 mutation cancellation을 종료하고 읽기 전용 후속 조회 제목/단계를 사용한다. 관리형 preview의 응답 selection이 다르면 확인창을 열지 않는다. 완료 후 조회 실패는 재적용 근거가 아니다.
- 수동 정리의 삭제 성공/실패/실제 잔여 수를 반환하며 일부 실패를 보관 완료로 표시하지 않는다. 자동 엔진 prune 정책과 수동 결과를 구분하고 staging/backups 전용 경로만 정리한다.
- managed-client 설정 생성은 schema3 selection-only와 필수 projectId를 사용한다. no-force는 원자적 목적지 미존재 게시이며 실패 시 기존 파일을 보존한다. Linux의 새 설정 임시 파일 배타적 게시 fallback은 payload hard-link 재사용과 다르다.
- 복구/복원 적용 완료와 후속 조회 실패를 구분한다. 완료 후 조회 실패/파일 이상은 Check 재시도이며 복구 실패의 rollback 제안으로 되돌리지 않는다. 같은 선택의 재개 힌트는 적용 성공 시 해제하고 조회/확인 취소/적용 전 실패에는 유지한다. 복원 단계는 다운로드 취소 컨트롤을 종료한다.
- 작업 수명은 공통 start/finish 경계를 사용한다. 실제 시작 즉시 취소 표시, 취소 요청 중 중복 입력 차단, 종료 상태 해제 후 화면 갱신 순서를 지킨다. 진행 콜백 생성과 UI 큐 처리 양쪽에서 세대 ID를 검사해 종료/이전 작업 이벤트를 버린다.
- 빈 Catalog 종료에서는 이전 프로젝트/설치/재개 표시를 제거한다. 빈 화면의 다시 확인도 Catalog만 갱신하지 않고 정확한 선택의 설치 상태까지 읽기 전용으로 확인한다.
- 조회 오류의 재시도를 설치/실행으로 바꾸지 않습니다. IPC 연결 대기와 연결 후 작업 제한을 분리하고 외부 취소를 서비스 장애로 바꾸지 않습니다. 작업·릴리스 snapshot이 달라지면 조회하고 rollback은 새 preview/확인을 받습니다. backup ID/fingerprint를 설치 lease 안에서 재검증합니다.
- 관리형 실행 성공을 Ready로 단정하지 않습니다. runtime 관측의 Running/Pending/Unknown/누락은 차단 상태이며, 문제 해결에서 typed runtime 실패를 일반 예외로 잃거나 rollback 제안으로 바꾸지 않습니다.

## 시험·증거 규칙

- 새 GUI 근거는 현재 fixture/run/session/process/제품 hash와 연결한다. 최초 설치 수명에는 실제 GUI 설치·정확한 attempt·requested 종료가 필수다. watchdog 종료·schema1 이력·다른 게시본 성공을 새 통과로 합산하지 않는다.
- Fixture는 고유 UUID IPC endpoint를 사용한다. 관리형 operation registry는 실제 Agent 데이터 root의 state/operations다. 장애는 작업ID/릴리스/Manifest digest에 결속하고, 오래된 marker·watchdog 종료·다른 비교 scope를 통과 증거로 합산하지 않는다.
- 후속 fixture는 새 비공개 root의 owner/ACL·containment·config/binary hash를 검증한다. 디렉터리 이름만으로 시험 대상을 승인하지 않는다. 비밀 provisioning stdout은 비보관이며 incomplete/failed/timeout 결과도 atomic summary로 보존한다.
- GUI 입력 도구의 캐시/캡처 오류는 제품 실패와 구분한다. 창을 새로 선택·활성화하고 화면과 대상이 일치한 뒤 조작한다. 다른 프로그램의 화면이 캡처되면 그 좌표를 사용하지 않는다.
- 자동 GUI 입력이 막히면 합의한 사용자 직접 조작 협업을 사용한다. 버튼/정확한 fixture를 안내하고 결과를 파일·runtime 증거로 확인하며 사용자 조작임을 기록한다. 적용 결과가 없으면 미실행으로 유지한다.
- snapshot protected는 Manifest 관리 파일과 metadata/backup/journal을 비교하고 runtime-state/update.lock은 별도 관측한다. data는 선택 버전 UserDir만 비교하고 실행 로그는 따로 기록한다. all은 원시 전체 inventory다. scope가 다른 snapshot은 성공 비교로 합산하지 않는다.
- 실제 UE 포함 파일-delta fixture는 UE 바이너리가 동일한 두 릴리스다. 별도 UE 빌드 간 호환성으로 보고하지 않는다. 원본 inventory 전후와 ZIP member hash를 확인하고 시험 비실행 파일만 변경한다.
- 정상 backup 증거는 정상 상태에서 force repair 후 모든 Manifest 파일 hash로 확인한다. subset/빈 backup을 전체 정상 복원 증거로 사용하지 않는다. 알려진 비Manifest CustomLogs는 별도 기록하고 Logs/Saved 전체 해시 제외를 금지한다.
- 고정 cohort의 제품 출처와 시험 도구 출처를 분리한다. GUI 입력/캡처 오류는 미실행으로 기록하고 설치를 CLI로 대신해 GUI 통과 처리하지 않는다.
- GUI 근거 JSON과 ledger는 UTF-8/BOM을 명시하고 실제 stream 읽기를1MiB로 제한한다. 한글 proof를 OS 기본 cp949로 읽지 않는다. 다른 앱이 겹친 캡처는 입력/증거에 사용하지 않으며 보안 앱을 조작하지 않고 사용자 정리 후 대상 창을 다시 확인한다.
- 최종 GUI cohort는 성공한 커밋 snapshot publication을 명시한다. 제품/합성 앱/현재 harness 출처를 분리하고 서로 다른 후보의 성공을 합산하지 않는다. 복원 후 조회 fault는 file-transition 증거이며 rollback operation ID 또는 Agent ACK 관측이라고 기록하지 않는다.
- 실제 화면 캡처는 native PNG/JPEG 형식을 유지한다. 문서 링크 검사는 한글 heading과 explicit anchor/중복 heading을 확인한다.
- fixture 변경은 기존 설치 잠금과 제품의 엄격한 runtime/operation 관측으로 보호한다. payload/backup의 *.lock도 비교하고 이미 끝난 synthetic 시도를 release 성공으로 인정하지 않는다. 프록시 세션별 계측을 보존하며 도구 preflight는 인증 not-checked를 정상으로 보충하지 않는다.
- 실제 GUI 입력은 시험 동안 활성·잠금 해제된 데스크톱 연결이 필요하다. 완료 후 cancel 버튼 잔존은 별도 결함이며 수정 후 영향 시험을 다시 수행한다. 관측1440×900/scale1을1920×1080 시험으로 계산하지 않는다.
- 최신 GUI 수용의 남은 목록은 [GUI 수용 이력](../operations/operational-acceptance.md#gui-수용-체크리스트)의 단일 체크리스트를 정본으로 사용한다. readiness final/final-02 및 이전8ce5060 이력을 섞지 않으며 현재 요약/항목표/체크포인트는 최신 검증 범위를 함께 반영한다.
- GUI 시험은 새 fixture에 같은 소스의 GUI/Agent/서버/합성 앱을 게시하고 바이너리 hash·HEAD·소스 diff hash를 기록합니다. 기존 fixture와 설치를 덮어쓰지 않습니다.
- console Agent의 합성 시험 성공은 실제 Windows 서비스 설치·서비스 계정 권한 검증이 아닙니다. 두 검증 범위를 별도로 기록합니다.
- 최종 수용은 고정된 같은 게시본 묶음으로 수행합니다. 수정 후에는 영향받는 시험을 새 게시본에서 다시 실행하고 이전 후보 성공을 합산하지 않습니다. Portable fixture는 Agent 없이 별도 credential/설치/state를 사용합니다. 준비·재개·제어 도구에서 게시본 해시와 실제 readiness를 확인합니다.
- 실행 중 차단 시험은 살아 있는 합성 marker와 Running을 먼저 확인하고 종료 전에 보호 snapshot을 비교합니다. 정상 종료가 기록하는 runtime 변경을 설치 변경으로 오인하거나, 제한시간 종료 뒤 비활성 버튼을 실행 중 차단 증거로 사용하지 않습니다.
- 손상 repair 직전 파일은 손상 상태로 백업될 수 있습니다. 정상 rollback 시험은 repair 성공 후 정상 상태에서 다시 repair하여 최신 backup 전체 hash를 확인합니다.
- OS 해상도·배율·고대비는 사용자 협업으로 변경/원복하고 앱 진단의 screen/work area·RenderScaling·DIP·글자 배율로 대조합니다. 사용자 prefs는 원본을 보존하고 중간 사용자 변경이 감지되면 복원 덮어쓰기를 거부합니다.
- headless DIP viewport/UIA 이름은 실제 DPI·내레이터 음성 증거가 아닙니다. 기본 GUI 시험은 합성 앱에 한정하고 적용 직전 필요한 확인을 받습니다. 개별 승인된 실제 UE 패키지는 별도 격리 fixture에서만 예외적으로 시험하며, 원본 프로젝트 보호·로컬 통신/저장 경로 확인·실행 직전 확인을 유지합니다. 다른 실제 프로그램이나 회사 서버로 범위를 자동 확대하지 않습니다.
- GUI 조작 주체를 구분합니다. 사용자 조작 후 결과만 관측했다면 에이전트가 버튼을 눌렀다고 기록하지 않습니다. 원래 OS 설정/원복을 확인하지 못했다면 미확인으로 남깁니다. 다른 해상도 및 미시험 DPI/큰 글자/고대비 조건은 ‘추가 테스트 필요’ 주석으로 유지하며 통과했다고 기록하지 않습니다.
- GUI 시험용 앱은 셸 없이 자기 자식·marker만 사용하며 공식 배포물에 포함하지 않습니다. 미설치 GUI 시험을 CLI 선설치로 대체하지 않습니다. 실제 버튼 조작과 단위/CLI 검증을 별도로 기록합니다. 일반 설치/실행·창 종료 통과를 모든 개발자 경로 통과로 확대하지 않습니다. rollback 증거는 실제 정상 backup과 복원 후 hash로 확인하며, 같은 설치의 backup 복원을 다른 버전 경로로의 전환이라고 표현하지 않습니다.

### 현장 수용의 증거 경계

- 같은 후보의 실제 Windows 화면 입력과 headless 렌더 결과를 구분합니다. 이전 게시본과 다른 화면 배율의 통과를 새 후보에 합산하지 않습니다. 잠금·중단 신호가 있으면 실제 화면 조작을 멈춥니다.
- 요청 서명과 파일 무결성은 전송 암호화를 대신하지 않습니다. 등록 파일, 시드, 보호 키, 인증 헤더 원문과 원시 로그는 비공개 시험 공간에 둡니다. HTTP 도청·실시간 중계와 실제 서비스 계정의 ACL은 운영 수용 항목입니다.
- 실행 기록이 누락되거나 알 수 없는 상태이면 설치·복구와 직접 실행을 차단하는 보호를 유지합니다. 불명확한 파일의 자동 종료·삭제·이전 대신 명시적인 확인과 복구를 제공합니다. 테스트 전용 fault harness는 공개 설치본과 분리합니다.
- Windows 공식 MSI는 서명된 EXE를 넣어 만든 뒤 MSI와 내장 파일의 서명·해시를 비교합니다. 실제 서명 자격과 현장 설치 제거 시험은 합성 패키지와 별도입니다.
