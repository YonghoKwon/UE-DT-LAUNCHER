# 개선 진행 현황과 보완 필요 사항

**이 파일은 남은 일만 적은 목록이 아닙니다. 완료 이력도 삭제하지 않고 함께 관리합니다.**

P0=회사 투입 전 검증 조건, P1=초기 운영 안정성, P2=후속 개선. 우선순위는 제안이며 일정·수치 목표는 미정입니다. 미검증과 미구현을 구분합니다.

날짜·후보별 이전 검증 기록은 [현황 이력](docs/reference/archive/history/status-log.md)으로 옮겼습니다. 현재 수치는 [자동 생성 진행표](docs/reference/archive/validation/local-completion-progress.md)를 따릅니다.

## 먼저 확인할 진행 현황

| 완료 | 부분 진행 | 대기 | 전체 |
|---:|---:|---:|---:|
| 6개 | 21개 | 2개 | 29개 |

완료를 제외하면 열린 항목은 **23개**입니다. 각 분야 표에서 `진행률`과 `상태`를 먼저 보면 됩니다.

회사 UE/RHEL/서비스 계정·실제 인증서·내레이터 음성과 이번 스프린트 커밋의 원격 CI는 별도 미검증입니다. 기준 cef9f53의 과거 원격 build 성공은 이번에 조회했습니다. 대부분의 headless 기능은 구현돼 있지만 열린 항목이 전부 미구현이라는 뜻은 아닙니다.

### 현재 진행 상태 요약

| 구분 | 확인된 상태 | 아직 남은 조건 |
|---|---|---|
| 기본 배포 흐름 | ZIP+외부 JSON → 검사/승인 → 권한 확인 → 설치/실행·repair 구현, 합성 E2E 통과 | 로컬 Windows 실제 UE 최초 흐름 확인. 회사 UE 업데이트/복구·RHEL·규모별 인수는 별도 |
| 성능 | PERF-01/02/04 재현 범위 완료 | PERF-03의 10개 연결 지연 기준 미달 유지 |
| 인증·초기 설정 | USER-05 완료, SEC-03/04 각각 75% | Windows 서비스 계정·WSL proxy/계측 제약·회사 HTTP 위험 수용 |
| 서명·실행 안전성 | OPS-08 50%, OPS-09 75%; 서명 순서·실행 중 변경 차단·장애 시험 구현 | 실제 인증서/설치본, 회사 계정·UE, 남은 GUI 직접 시험 |
| 새 UI | 포스코DX/에디션 고정·재시도/정리 결과/설정 재읽기 보완 | UI-01은1920×1080 합의 범위 완료. 최신 후보 네 조합 전체 수용·다른 해상도/DPI·음성 별도 |
| GUI 직접 확인 | 기존 고정 게시본 네 조합의 초기 설정·v1 설치/실행/수명, 관리형 일반의 v2 취소/Range 재개·실행 보호·복원 핵심 흐름 통과. 사례 수는 [보존한 진행표](docs/reference/archive/history/local-completion-progress-pre-sprint-01.json) | SPRINT-01 실제 GUI 미실행; 기존 게시본 GUI 사례 전수 미완료([체크리스트](docs/reference/guide-03-launcher-usage.md#현재-gui-수용-체크리스트)). 이전 후보 성공을 합산하지 않음 |
| 운영 인수 | 현재는 제한된 테스트 활용 단계 | MSI/RPM 설치 수명주기·데이터 보존·백업 복원·운영 정책·G1~G6 |

가까운 다음 작업은 **남은 로컬 GUI 확인 → 회사 자료/권한이 필요한 검증 준비 → 데이터/운영 정책 확정**입니다. 새 기능을 한꺼번에 추가하거나 인증서·회사 계정 미준비 항목을 완료로 올리지 않습니다. 검증 문서가 archive로 이동해도 위 근거와 진행률은 바뀌지 않습니다.

WO-NEXT-07에 Windows portable GUI와 Linux portable CLI의 런처 교체 및 복귀 경로를 추가합니다. [기존 설치 전환과 서버 반입 절차](docs/reference/guide-03-launcher-usage.md#portable-런처-자체-업데이트)를 기준으로 검증하며 회사 운영 수명주기 인수는 기존 조건을 따릅니다.

WO-NEXT-18은 프로젝트 이름·이미지의 독립 변경과 되돌리기, 권한별 서명 목록·이미지 전송, Windows 표시 캐시를 추가합니다. 로컬 합성 자동 검증과 같은 후보의 게시본 수용, 회사 운영 인수는 각각의 증거에 따릅니다. 기존 항목의 단계 집계는 유지합니다. [프로젝트 정보 변경 절차](docs/reference/distribution-workflow.md#버전과-별도로-프로젝트-이름이미지-바꾸기)

### 최근 스프린트 추가 체크포인트 — 2026-10-06 `1a7740f`

현재 자동화와 실제 GUI 미실행은 [자동 생성 전체 진행표](docs/reference/archive/validation/local-completion-progress.md)와 [SPRINT-01 정제 근거](docs/reference/archive/validation/sprint-01-runtime.json)에서 확인합니다. 기존 고정 게시본의 GUI8/51은 [보존한 진행표](docs/reference/archive/history/local-completion-progress-pre-sprint-01.json)에 남기며 아래18/51은 그 이전 게시본 이력입니다. 숫자만 합산하지 않습니다.

| 항목 | 이번 추가 구현/검증 | 항목 진행률 | 남은 수용 |
|---|---|---:|---|
| USER-02·UI-02 | 준비 전 retry 결속·Catalog 새 선택·commit 후 오류·실제 복구/복원 조회 재시도 | 각75% | 새 네 조합43개 전수 |
| OPS-04·05 | schema2 승인 디렉터리·새 자료 보존·복원5개 저장 경계와 양 OS 게시 CLI | 각50% | 전체 종료/경합·실제 업로드 계정·복구 훈련 |
| OPS-07 | 오류별 제한 재시도·취소·lease 반환·조회 전용 게시 실행 | 50% | 실제 예약/서비스 계정 |
| SEC-01·02 | 제한을 켠 HEAD/Range/만료/폐기/취소/handler 실패 슬롯 회귀 | 각50% | 운영 수명·endpoint/부하 전수·회사 프록시 |
| USER-04 | 게시 IP/exact 누락/만료 거부에서 설치/runtime 불변 | 50% | 단절/폐기 중 기존 실행 자식 유지 전수 |
| PERF-03 | 현행 인증 별 준비1/측정3·1/10/30 비교 | 75% | 10연결 개선 미달,새 Linux 비교/실환경 |

이 표는 과거 추가 체크포인트이며 현재 아래29개 항목의 완료 기준과 퍼센트는 낮추지 않습니다.

### 퍼센트의 의미

아래 숫자는 **해당 추가 보완 작업의 증거 기반 단계 환산값**입니다. 실제 개발 공수·코드 커버리지·제품 완성도를 측정한 값이 아니며, 75%라고 남은 일이 전체 작업량의 25%라는 뜻은 아닙니다.

| 진행률 | 인정할 증거 |
|---:|---|
| 0% | 그 항목의 추가 보완에 대해 완료로 인정할 체크포인트가 아직 기록되지 않음 |
| 25% | 해당 보완 구현·설정·절차 마련 |
| 50% | 관련 자동화/로컬 검사를 통한 확인까지 완료 |
| 75% | 요구한 실행 환경에서 재현·측정하고 결과를 기록함. 수용 기준 미달은 별도로 유지 |
| 100% | 해당 항목에서 합의한 범위의 수용 기준까지 충족 |

단계는 순서대로 누적합니다. 필요한 증거가 빠지거나 미달 조건이 있으면 100%로 올리지 않습니다. 검증만 필요한 항목도 **그 항목의 환경·자료·검사·수용 조건**에 맞춰 적용합니다.

- 0%는 기존 기능과 별도로 추가 보완에 대해 확인된 체크포인트가 없는 상태입니다.
- PERF-01/02/04의 100%는 **합의한 재현 환경 범위**입니다. 실제 회사 UE/RHEL 검증과 운영 승인은 OPS-01 및 [목표 문서의 G1~G6](PROJECT_GOALS.md)에 남아 있습니다.
- UI-01의100%는 사용자와 합의한1920×1080·OS 배율100%·앱 글자100%·고대비 끔 범위입니다. 다른 해상도/DPI를 시험했다고 뜻하지 않습니다.
- 항목마다 범위·위험·공수가 다르므로 퍼센트를 단순 평균해 회사용 제품의 전체 완료율로 쓰지 않습니다.

### 완료·부분 진행 항목의 체크포인트

`확인`은 증거가 있는 단계, `미달/미확인`은 아직 완료로 인정하지 않은 단계입니다.

| 항목 | ① 구현/절차 | ② 로컬 검사 | ③ 요구 환경 실행/측정 | ④ 수용 기준 | 진행률 |
|---|---|---|---|---|---:|
| OPS-10 | 한국어 upload/진행·read-only check·소유 사본 정리, 번호/짧은 확인 콘솔·공통 정리 보호 | fix-01 Windows 전체966건·기존 보안/확인/무변경 회귀 | PROD-03I 실제 격리 SSH 및 PROD-04B 게시·승격 상태 조회. 제품 입력2e4b8f9의 게시 HTTP 회귀는 별도 이력 | 운영 터미널 수용·회사 SSH 인수 전 50% 유지 | 50% |
| OPS-07 | disabled check-only·정확한 selected/preparation·명시 주기 | 양 OS 회귀·조회 불변 | default1/exact2 게시 점검·준비도 보류 구분 | 실제 OS 예약/서비스 계정 별도 | 50% |
| OPS-04 | durable intent·directory identity·private quarantine·schema6 ledger | 재생성/부분 삭제·중단 회귀 | 양 OS 게시 정리/stale 거부·복원 연결 확인 | 열린 writer/모든 경합·실제 업로드 계정 인수 | 50% |
| OPS-05 | exclusive stage/fence·latest graph·policy·독립 Manifest 서명 | 누락/추가/동일 손상 서명·보호 회귀 | 양 OS 게시 backup/restore→인증된 설치 | 장애 전수·과거 키/회사 RPO/RTO·완전 유실 별도 | 50% |
| SEC-01 | 개별 만료/폐기·durable latch/audit | audit 실패·동시 만료·시계 역행 회귀 | 양 OS 게시 만료/폐기·HTTPS 토큰 | 실제 운영 교체·서명키 수명/회사 정책 수용 | 50% |
| SEC-02 | canonical IP·opt-in 한도·bounded memory·읽기 429 자동 대기 | actual HTTP429/슬롯 반환/시간 창과 auth-capacity 대기 헤더 회귀 | 양 OS 게시 권한/위조 헤더 회귀 | 모든 HEAD/image/Range 경계·회사 proxy 인수 | 50% |
| DEV-01 | 기존 Core/Backend 경계 + CLI handler/parser·오류 정제·View partial 분리 | SPRINT-01 Windows890건·기본 build·신규/이동 파일 서식 검사 | 같은 게시본 HTTP readiness8/headless3·CLI dry-run 확인 | 새 게시본 실제 GUI 수용·동기 I/O 경계 후속 | 50% |
| UI-04 | 창 리소스 해제·로고 DPI별 로드·트레이 메뉴·단일 인스턴스·추천 조회 주기 설정 | Windows PROD-19 자동 회귀, 격리 prefs·조회 전용 호출·작업 수명 검사 | Windows 알림 영역 직접 관측은 후보별 수용 기록에 따름 | 최종 동일 게시본 네 조합 확인 | 50% |
| USER-03 | 등록 ACK/commit 결과·owner cache 예약·discard archive·portable 기본 캐시 | 양 OS753개와 취소·재개/저장 경계 회귀 | final-win2 네 조합 실제 수신 취소·즉시 재개·Range·해시·v1 보존·자동 실행0건 | 회사 계정·적용/부분 파일 전체 장애 인수 별도 | 75% |
| USER-04 | 새 launch 온라인 권한 재확인·기존 앱 미종료 정책 | Windows 회귀/HTTP 게시 실행 | 합성 온라인 실행 통과 | 폐기/단절 실행 전수·회사 인수 대기 | 50% |
| PERF-01 | 병렬 다운로드·해시·상태 검사 확인 | 상한·취소·재시도 회귀 확인 | publish 실행·반복 측정 확인 | 재현 범위 충족 | 100% |
| PERF-02 | 검증 후 독립 복사 확인 | 원본 독립·손상 fallback 회귀 확인 | 실제 설치·전송량 측정 확인 | 90% 절감 재현 조건 충족 | 100% |
| PERF-04 | 작업 잠금·큐·진행·공간 점검 확인 | 복구·충돌·cleanup 회귀 확인 | worker1/2 및 API 동시 측정 확인 | 기본1 유지, 선택2의 재현 범위 충족 | 100% |
| PERF-03 | 권한 유지·durable64 sequence 예약·계측 | 동시/저장/재시작·권한/서명 회귀 | 양 OS10/30연결 개선·실패0, Windows3개 데이터 비교 | 직전Windows1연결10.6% 악화·통제 반복 필요 | 75% |
| OPS-01 | 실제 UE 패키징/접수 준비 | 관련 Editor29건/도구6건·Manifest328파일 검증 | 로컬 Windows GUI 설치/실행·UE 수명/정상 종료 확인 | 회사망·Linux/RHEL·업데이트/복구 gate 미완료 | 50% |
| OPS-03 | approve/promote·revision·감사·기준선 이전·권한별 Catalog/클라이언트 선택 | Windows/WSL 각568개, 동시/저장 실패/구형/명시적 추천 회귀 | 양 OS 게시 CLI/API·HTTP 서명·HTTPS/Bearer·pending/running 불변·실제 GUI 대기 안내 확인 | 합의한 로컬 승격 범위 충족. 회사 인수는 별도 | 100% |
| USER-01 | schema3 opt-in·릴리스/설치/owner 결속·host 경로/권한/write 보강 | 후속 Windows/WSL 각552개·Root 누락/다른 릴리스/로그 접근 거부 회귀 | 게시 runtime-host 합성 v1/v2·HTTP/HTTPS 확인, 새 실제 UE fixture 사용자 조작 대기 | 실제 UE GUI 보존·앱 CustomLogs·명시적 이전·회사 계정은 미완료 | 50% |
| OPS-06 | HTTPS 및 양 OS readiness CI·정제 요약7일 보관 연결 | 기존 양 OS 로컬 증거 보존 | cef9f53의 build run38359989748(2026-10-13 UTC), Windows/Ubuntu success 조회 | 이번 스프린트 커밋의 원격 CI 미실행·회사 인수 필요 | 50% |
| USER-05 | schema 3 생성기·doctor·설치 예제 확인 | 관련 자동화 통과 | Windows/Linux 생성 설정 연결·실제 MSI/RPM 내용 확인 | 설정 예제 보완 범위 충족, 회사 설치 승인은 별도 | 100% |
| USER-02 | 진단/조치·selection-only generator·양 에디션 설정 재읽기 | Windows789/WSL788+1 제외·최소 설정 publish proof | 최종 네 조합 초기 설정/재조회·서비스/서버 재연결 무변경 직접 확인 | 나머지 인증/승격/오류 조치 전수·회사 새 PC 인수 별도 | 75% |
| SEC-03 | 생성 시 ACL/mode/owner·명시적 repair | Windows/WSL 권한 회귀 통과 | uedt 읽기 성공·nobody 거부 확인 | Windows LocalService 실제 실행 미확인 | 75% |
| SEC-04 | 요청 서명·nonce·Catalog 결속·Agent 이미지 | 변조/replay/재시작/만료 회귀 | 양 OS 게시 HTTP/HTTPS·자원 샘플 및 부하 | 과거 공백은 이력, 실제 nginx 대용량/회사 위험 수용 남음 | 75% |
| OPS-08 | 공식 preflight·EXE 선서명·MSI payload gate | 계약 11개·개발 MSI 추출/hash 확인 | 실제 회사 서명 인증서 미확인 | 인증서·설치본 서명 검증 대기 | 50% |
| OPS-09 | 엄격 runtime 기록·서비스 snapshot/barrier·공통 변경 조정기 | 기존 안전성 Windows/WSL 회귀 각 393개·집계 검사 | 저장 경계 강제 종료 각 36개·health 실패·정확한 서비스 대상·CLI E2E 및 게시본별 GUI 이력 | 이번 portable 실행 중 버튼 차단/수명 확인을 추가. 모든 변경 진입점의 실제 전수 검증과 회사 UE/계정은 남음 | 75% |
| UI-01 | 포스코DX·반응형·주 버튼 고정·제목 배율 | 작은 DIP/200%·포커스 회귀 | 고정8ce5060,1920×1080·OS100%·글자100%·고대비 끔, 양 모드/두 프로필 실제 관측 | 2026-09-29 사용자 합의의 제한 범위 충족. 다른 해상도/DPI 후속 | 100% |
| UI-02 | 재시도 정확한 작업/선택·commit 뒤 조회/취소 종료·정리 부분 결과 | Windows789/WSL788+1 제외·Button.ClickEvent/F6·지연 Check·delete-sharing 경계 | 최종 네 조합 초기 설정/재연결, 관리형 일반의 설치/수명 일부 통과. 이전 복원 근거는 이력 | 최종 후보 네 조합 잔여 수용·복원 file-witness 조회 장애·정리 직접 적용 필요 | 75% |
| UI-03 | 제목 배율·Local Tab·대화창 고대비/focus·실제 framework peer | 관련 headless 72개, 연결된 peer의 이름 변경·byte tick 억제 | 사전 게시본 Windows 글자200%/Tab 관측, 사용자 prefs 원복 확인 | 최종 키보드/OS 고대비 전체 흐름 대기. 내레이터 음성 후속 보류로 75% 유지 | 75% |

근거: [성능 검증 기록](docs/reference/archive/validation/performance-validation.md), [CI 구성](.github/workflows/build.yml), 각 항목의 커밋·미완료 조건. 다른 항목의 기존 기반 기능이나 문서 작성만으로 추가 보완 진척을 자동 가산하지 않았습니다.

## 확정 목표에 따른 진행 순서

목표는 [회사에서 활용 가능한 DT 배포 시스템](PROJECT_GOALS.md)입니다. 아래는 개발·도입 우선순위이며, 새 패키지를 배포하는 명령 순서는 [기능 지도·실행 안내](docs/reference/feature-workflow.md)에서 확인합니다.

| 순서 | 우선 처리 | 다음 단계로 가는 조건 |
|---:|---|---|
| 1 | SEC-03·04 잔여 확인, USER-05 완료 유지 | HTTP 인증·credential·초기 설정 1차 작업. 남은 환경 제약은 별도 기록 |
| 2 | OPS-08·09, USER-01 | MSI payload 서명·프로세스 오인·사용자 데이터 보존 보완 |
| 3 | PERF-03, UI-01~03, USER-02 | 회사 규모 성능·화면·오류 대응 기준 통과 |
| 4 | OPS-03~07, SEC-01·02 | 승인/최신판·보관·복원·토큰·무인 운영 기준과 절차 확보 |
| 5 | OPS-01·02, 제한된 시범 운영·인수 | 실제 UE/RHEL·설치본 수명주기·G1~G6 결과와 담당자 확인 후 확대 |

## 운영·배포

2026-11-27 PROD-10 [로컬]. 25는 09L 고정 게시본에서 96/97 PASS이며 개발자 portable 복구 후속 한 건과 RDP 125/150% 배율을 남겼습니다. 07M은 MSI 4종을 준비했으며 실제 MSI 수명주기·07A LocalService 인증·회사 이관은 미실행입니다. [GUI 수용](docs/reference/guide-03-launcher-usage.md#현재-gui-수용-체크리스트) · [T1~T19 이관](docs/reference/commercial-deployment.md#실환경-이관-체크리스트)

| ID/우선 | 진행률 | 상태 | 현재 근거·영향 | 보완 방향·완료 조건 |
|---|---:|---|---|---|
| OPS-01/P0 | 50% | 부분 · 로컬 Windows UE 확인 | 실제ma0t10_dt UE5.3 Development 328파일 패키징·ZIP/외부 JSON 서명 게시·GUI 설치/실행·수명/종료, Manifest 해시 확인. [실제 UE 기록](docs/reference/archive/validation/real-ue-package-validation.md) | 실제 UE 업데이트/복구·Shipping/Linux/RHEL·회사 TLS/CA·IP·서비스 계정 검증은 남음. 로컬 성공은 회사 승인 아님 |
| OPS-02/P0 | 0% | 대기 · 실설치 인수 | MSI/RPM 생성·비설치 payload/권한 검증, 미실행 VM 인수 계획 준비 | 실제 install/upgrade/repair/uninstall·재부팅/서비스·credential·데이터 보존. 계획 생성은 실설치 증거가 아님 |
| OPS-03/P1 | 100% | 완료 · 로컬 승격 범위 | `cbb5ba7`·`9350e57`·`a8080ea`: 승인/승격 분리, revision/감사/legacy-baseline, 권한별 추천·구형 목록 제한·Core/GUI fallback 차단. 양 OS568개·게시 프로세스/서명/이전·티켓/Running 불변 통과. [증거](docs/reference/archive/validation/release-promotion-validation.md) | 회사 인수·예약 공개·삭제·자동 앱 전환은 별도. 현재 파일 저장소에서 migrate는 읽기 전용 no-op이며 구형·혼합·손상 root는 거부 |
| OPS-04/P1 | 50% | 부분 진행 · 확인형 비공개 정리와 공개 버전 보관 | 비공개 정리의 durable intent·directory identity·quarantine·삭제 ledger·재생성 보호. WO-NEXT-02에서 트랙별 공개 버전 보관·삭제와 별도 백업 복원 검증 경로를 추가. [공개 릴리스 버전 정리](docs/reference/distribution-workflow.md#공개-릴리스-버전-정리) | 열린 writer/모든 경합·실제 업로드 계정·회사 환경 인수 |
| OPS-05/P1 | 50% | 부분 진행 · 통제된 복원 | exclusive stage/live fence·최신 권위 세대·정책·전체 graph/hash·독립 Manifest 서명, 양 OS 인증된 복원 설치 | 장애 전수·과거 signing key·회사 RPO/RTO/복구훈련 및 완전 유실 별도 |
| OPS-06/P1 | 50% | 부분 · 현재 후보 원격 검증 대기 | 기존 HTTPS/양 OS readiness CI와 로컬 증거 보존. 이번 조회: [build38359989748](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/38359989748), cef9f53c04bebf14f7aa633de6dbed1da733b9da, 2026-10-13 UTC, Windows/Ubuntu success | 이번 스프린트 커밋의 원격 CI는 push/실행하지 않았음. 회사 인수 별도; 공유 runner 시간을 성능 gate로 쓰지 않음 |
| OPS-07/P1 | 50% | 부분 진행 · 조회 전용 | opt-in scheduled-check·명시 주기·중복 skip·비활성 외부 template | 실제 OS 예약/서비스 계정 인수 별도. 자동 설치/전환 제외 |
| OPS-08/P0 | 50% | 부분 · 실제 인증서 대기 | 공식 사전 gate·EXE 선서명·MSI 내장 payload 검증·실행별 WiX intermediate 구현. 계약 11개 및 개발 MSI 추출/hash 비교 통과 | 실제 회사 인증서와 설치된 EXE 서명 검증은 미완료. [기록](docs/reference/archive/validation/deployment-safety-validation.md) |
| OPS-09/P0 | 75% | 부분 · GUI/현장 검증 대기 | 누락 기록 fail-closed, 서비스 snapshot/barrier·이전/대상 잠금, 위험 migration apply 차단. 기존 각 393개·저장 경계 종료·health/대상 분리·CLI E2E 통과. 이번 portable 자식 수명·실행 중 변경 버튼 차단 추가 | 이전 관리형 복구/rollback과 이번 portable 증거는 게시본별 이력. 새 후보 양 모드 전체 GUI 수용, 모든 진입점/상태 조합의 실제 전수 검증과 회사 UE/계정·원격 CI는 미완료. [기존 기록](docs/reference/archive/validation/managed-gui-safety-validation.md), [이번 기록](docs/reference/archive/validation/ui-acceptance-finalization.md) |
| OPS-10/P1 | 50% | 부분 진행 · 격리 SSH와 업로드 상태 확인 | PROD-03I의 두 업로드 SHA-256 4/4 일치 및 `pending`, PROD-04B의 동일 ID 상태 전이 5/5와 격리 권한 거부 확인. fix-01 한국어 출력·조회 전용 사전 점검·확인형 콘솔의 [이전 검증](docs/reference/archive/validation/sprint-01-quality-admin-validation.md) | 회사 SSH 계정·known-host·서비스 읽기 ACL, 실제 운영 터미널 및 동일 후보 리허설이 남음. [PROD-03I](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/39) · [PROD-04B](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/41) |

WO-NEXT-06에서 회사 기본 FTP 접수·원본 정리와 선택형 서명 HTTP 업로드를 추가했습니다. 회사 FTP 접근과 실제 운영 터미널 인수는 남아 있습니다. [업로드 운영 절차](docs/reference/distribution-workflow.md#선택형-서명-http-업로드)

WO-NEXT-13에서 FTP용 로컬 패키지 준비와 Shipping/Development 판별·갈래 연결을 추가했습니다. 회사 ZIP 및 실제 UE 수용은 OPS-01과 OPS-10의 현장 검증 범위입니다. [패키지 준비 절차](docs/reference/distribution-workflow.md#ftp용-ue-패키지-준비)

WO-NEXT-14의 대화형 FTP 경로는 완료 폴더에서 검사·게시·승격을 연결합니다. 동일 폴더 또는 FTP 업로드 ID로 이어서 확인할 수 있습니다. 회사 운영 터미널 인수는 OPS-10/P1의 남은 조건입니다. [FTP 운영 절차](docs/reference/distribution-workflow.md#linux-접수결과-확인)

## 성능·저장 공간

PROD-02D [로컬] 대용량 측정에서 환경 적합 M2 동시 10의 최종 실패는 0/30이었고 M0 대비 총 처리량은 9.53~10.04%로 T13-2 발동선 50% 미만이었습니다. 기존 PERF-03 체크포인트는 유지하며 PROD-13 착수 결정과 회사망 인수를 남깁니다. PROD-01D-r2 및 PROD-02D의 용량 측정과 보관 환산은 [운영 가이드](docs/reference/distribution-workflow.md#서버-용량과-보관)에 기록했습니다. [PROD-01D-r2](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/35) · [PROD-02D](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/38)

| ID/우선 | 진행률 | 상태 | 현재 근거·영향 | 보완 방향·완료 조건 |
|---|---:|---|---|---|
| PERF-01/P1 | 100% | 완료 · 재현 범위 | 재현 환경 완료: bounded 다운로드/해시, 관리형 상태 검사, 실제 네트워크 속도·논리 진행률 구분. 작은 파일 설치 10.96초→5.98초 | `94a4f9e`, `1e29454`; 실제 UE·회사 PC 기준선은 OPS-01에서 계속 확인 |
| PERF-02/P1 | 100% | 완료 · 재현 범위 | 재현 환경 완료: 인증된 대상 기준 최근 3개 설치에서 독립 복사. 90% 동일 데이터의 전송량 90% 절감 | `417b9ec`, `638028a`; 원본 독립성·손상 fallback·repair 재다운로드 검증. 공용 캐시는 범위 밖 |
| PERF-03/P1 | 75% | 부분 · 추가 수용 필요 | 권한 유지·durable64 순번 예약. 이번 Windows10/30 p95 26.20/109.92→11.47/30.24ms, WSL29.25/90.41→10.21/26.40ms·실패0, 90% 재사용 | 이전 수치는 과거 이력. 직전Windows1연결10.6% 악화·통제된 반복/작업 간섭·회사 성능 인수는 남음. [최신 비교](docs/reference/archive/validation/operations-closure-validation.md) |
| PERF-04/P2 | 100% | 완료 · 재현 범위 | 재현 환경 완료: 진행/공간 점검, schema 백업, OS 작업 잠금·cleanup 보호·공정 큐. 동시 HTTP 중 4개 ZIP 접수 중앙값 1 worker 5.02초 / 2 workers 2.59초 | `d3f8d68`, `f12a861`, `d152477`; 2 worker 편차·응답 지연도 보고. 기본1 유지, 실환경 자원 기준선 별도 |

상세 조건·반복 횟수·부분 미달 항목은 [성능 검증 기록](docs/reference/archive/validation/performance-validation.md)을 따릅니다. WSL1 nginx의 큰 파일 중단은 직접 API 정상/프록시 경유 실패로 분리 관측했고, 실제 RHEL nginx 대용량 검증은 미완료입니다. 이 제한을 작은 파일 E2E 통과로 대체하지 않습니다.

## 사용자 관점

| ID/우선 | 진행률 | 상태 | 현재 근거·영향 | 보완 방향·완료 조건 |
|---|---:|---|---|---|
| USER-01/P1 | 50% | 부분 · GUI 협업 대기 | `cf99ba1`: 릴리스/설치 결속·명시적 root·user host credential 보호·Linux 권한·UserDir/log write 보강. Windows/WSL 각552개·게시 합성 host 통과. [후속 증거](docs/reference/archive/validation/runtime-data-acceptance-completion.md) | 실제 UE GUI 설치/업데이트/복원·SaveGame 보존 사용자 직접 조작 대기. CustomLogs·데이터 이전·회사 계정 미완료. 실제 수용 전75%로 올리지 않음 |
| USER-02/P1 | 75% | 부분 · 최종 GUI 수용 진행 중 | 읽기 전용 진단/준비도·화면 설정 생성·에디션별 재조회, 최종 양 OS 회귀/게시 인증 및 네 조합 초기 설정·재연결. [현재 증거](docs/reference/archive/validation/client-acceptance-closure-validation.md) | 최신 게시본의 네 조합 잔여 오류별 조치/재시도. 실제 회사 새 PC 인수는 별도 |
| USER-03/P2 | 75% | 부분 진행 · 로컬 GUI 취소/재개 확인 | 네 조합 실제 수신 중 취소·즉시 재개·Range·hash·v1 보존·자동 실행0건과 양 OS753개/게시 회귀. WO-NEXT-12에서 portable 기본 캐시·새 셸 재사용·성공 후 캐시 정리 적용. [기존 근거](docs/reference/archive/validation/client-usability-validation.md) · [현재 사용법](docs/reference/guide-03-launcher-usage.md) | 회사 계정·적용/복구/부분 파일 전체 장애 인수는 별도 |
| USER-04/P2 | 50% | 부분 진행 · headless | 새 실행 온라인 인증/권한 필수, 기존 실행 앱 미종료 | 폐기/네트워크 단절/정확한 선택의 전수 실행과 회사 정책 인수 |
| USER-05/P1 | 100% | 완료 · 설정 보완 범위 | schema 3 생성기·doctor·MSI 예제/RPM 설정, Windows/Linux publish 생성 설정 E2E와 실제 artifact 내용 확인 | `24cc451` 및 최종 검증. MSI/RPM 실제 설치 수명주기는 OPS-02로 유지. [기록](docs/reference/archive/validation/intranet-auth-validation.md) |

## UI·접근성

| ID/우선 | 진행률 | 상태 | 현재 상태·영향 | 보완 방향·완료 조건 |
|---|---:|---|---|---|
| UI-01/P1 | 100% | 완료 · 1920×1080 범위 한정 | 고정8ce5060 양 모드/두 프로필 실제 GUI 및 화면 진단 확인:1920×1080·OS100%·글자100%·고대비 끔. 2026-09-29 사용자 합의로 수용 범위 조정 | **추가 테스트 필요:**1366×768·1280×720 등 다른 해상도, OS125/150%·큰 글자/고대비 최악 조건. 미검증을 지원 보장으로 표현하지 않음. [증거·범위 변경](docs/reference/archive/validation/ui-acceptance-finalization.md) |
| UI-02/P1 | 75% | 부분 · 최종 GUI 수용 진행 중 | 재시도·완료 후 조회·정리 결과·설정 재읽기 구현, 후보별 실제 수용은 [현재 증거](docs/reference/archive/validation/client-acceptance-closure-validation.md) | 네 조합 잔여 수용은 [단일 체크리스트](docs/reference/guide-03-launcher-usage.md#현재-gui-수용-체크리스트) 참조. 이전 후보 합산 금지 |
| UI-03/P2 | 75% | 부분 · 음성 보류/OS 대기 | 제목 배율·Tab/focus·대화창 고대비, 연결된 framework peer 이름 변경·byte tick 억제 회귀. 사전 게시본 실제 글자200%/Tab·prefs 원복 확인 | 새 후보 키보드 전체 흐름·OS 고대비 확인. 내레이터 실행/녹음/청취는 후속 보류하며 코드/UIA 통과로 대체하지 않음 |
| UI-04/P1 | 50% | 부분 · 09L 후보 로컬 수용 | PROD-25 트레이 20/20 PASS. 사용자 네이티브 트레이 조작과 게시본의 네 조합 조회·배지를 관측 | 회사 PC 알림 영역 및 제품 변경 시 해당 흐름 재검증. [Windows 트레이 수용 범위](docs/reference/guide-03-launcher-usage.md#현재-gui-수용-체크리스트) |

## 보안·확장·유지보수

| ID/우선 | 진행률 | 상태 | 현재 근거·영향 | 보완 방향·완료 조건 |
|---|---:|---|---|---|
| SEC-01/P1 | 50% | 부분 진행 · headless | 관리 ID·개별 폐기·명시 만료·durable latch/audit, 양 OS 게시 만료/폐기와 실패/동시 회귀 | 운영 교체·서명키 수명·회사 정책/계정 인수 |
| SEC-02/P1 | 50% | 부분 진행 · headless | canonical IP·opt-in 제한, actual HTTP429·슬롯 반환·clock window 회복 및 양 OS 권한 회귀. WO-NEXT-12에서 다운로드 429 자동 대기·재서명 및 auth-capacity의 Retry-After 적용. [운영 안내](docs/reference/intranet-auth.md#d-문제-해결키-교체) | 모든 endpoint/부하 장애와 회사 프록시 인수 |
| SEC-03/P0 | 75% | 부분 · Windows 서비스 실행 대기 | `e22a908` 이후 생성 시 ACL/mode/owner 검증. Linux uedt 실제 읽기·nobody 거부 통과 | Windows LocalService 실제 설치 계정 읽기와 기존 credential 이전 현장 확인 남음. [기록](docs/reference/archive/validation/intranet-auth-validation.md) |
| SEC-04/P0 | 75% | 부분 · 환경 제약 남음 | `babb88e`, `10d4063`: 요청 서명·challenge/nonce·Catalog 결속·Agent 이미지, Windows/Linux E2E·1/10/30 연결 실패 0 | WSL proxy의 간헐 handshake/startup timeout과 메모리 지표 미수집을 보존. 실제 RHEL 대용량·회사 HTTP 위험 수용 별도. [기록](docs/reference/archive/validation/intranet-auth-validation.md) |
| EXT-01/P2 | 0% | 대기 · 추가 보완 | IAccessPolicyProvider 파일 구현만 존재 | 회사 API 합의 후 timeout/cache TTL/기본 거부. 장애·취소·오래된 응답에서 권한 확대 없음 |
| DEV-01/P2 | 50% | 부분 진행 · 책임 분리 확인 | SPRINT-01 CLI handler/parser·오류 정제·HTTP 안내, MainWindow 책임별 이동(본문 재구성 일치·최대364줄), 신규/이동 파일 서식. 초기 Windows890건·e24aa93 게시 근거는 보존. fix-01 전체966건 및 CLI/콘솔 사용성 보완 확인. [근거](docs/reference/archive/validation/sprint-01-quality-admin-validation.md) | 새 게시본 실제 GUI 수용·동기 I/O 경계 후속. 이번 headless 통과만으로 진행률을 올리지 않음 |

근거 소스: [서버 API](src/UeDtLauncher.DistributionServer/DistributionHttp.cs), [저장 관리](src/UeDtLauncher.DistributionServer/StorageMaintenance.cs), [권한](src/UeDtLauncher.DistributionServer/AccessPolicy.cs), [엔진](src/UeDtLauncher.Core/LauncherEngine.cs), [버전 경로](src/UeDtLauncher.Core/Distribution/VersionedReleasePaths.cs), [CI](.github/workflows/build.yml).

추가 교차 확인: [AgentWorker](src/UeDtLauncher.Agent/Program.cs), [Agent 작업](src/UeDtLauncher.Agent/AgentIpcHostedService.cs), [서명 순서](.github/workflows/release.yml), [MSI CAB](installer/windows/Product.wxs), [RPM 설정](scripts/build-rpm.sh), [credential 저장](src/UeDtLauncher.Core/CommercialSecurity.cs), [프로세스 식별](src/UeDtLauncher.Core/ServiceRunner.cs). 위 링크는 점검 출처입니다. 이후 실제 수정과 검증은 각 항목의 최신 기록을 따르며 과거 문서 전용 점검과 구분합니다.

## 처리 제안과 상태 관리

1. OPS-08/09·SEC-03: 설치 payload 서명·프로세스 오인·credential 접근 문제 우선 보완. 이어 OPS-01/02·USER-01의 회사 환경·실제 패키지·데이터 보존 검증.
2. OPS-03/04/05·SEC-01: 최신판·보관·복원·토큰 운영 사고 예방.
3. PERF 기준선·OPS-06: 측정 후 개선, 자동 회귀 검증.
4. USER/UI·API 범위는 [목표 문서](PROJECT_GOALS.md)에서 확정 후 진행.

PERF-01/02/04·USER-05·UI-01·OPS-03은 100%(UI-01은1920×1080 한정, OPS-03은로컬 승격 범위), PERF-03·SEC-03·SEC-04·OPS-09·UI-02·UI-03·USER-02·USER-03은 75%, OPS-01·OPS-06·OPS-08·USER-01·USER-04·DEV-01·SEC-01·SEC-02·OPS-05·OPS-04·OPS-07·OPS-10·UI-04는 50%(각 남은 조건 참조)입니다. 나머지 2개는 0%이며 기존 기능 부재를 의미하지 않습니다.

진행률을 변경할 때는 상태·체크포인트·커밋/검증 링크·남은 조건·상단 집계를 함께 갱신합니다. 100% 항목은 완료 이력으로 남기고, 새 미달 조건이나 범위 변경이 확인되면 이유를 기록해 다시 열 수 있습니다. 빌드 성공만으로 완료하지 않습니다.
