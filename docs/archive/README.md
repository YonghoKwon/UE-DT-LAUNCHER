# 아카이브 색인

2026-09-28에 시작된 아카이브입니다. 문서 PR 2에서 검증·가이드·현황 파일을 이 경로로 이동했습니다. 현재 절차는 [역할별 문서 색인](../README.md), [제품 목표](PROJECT_GOALS.md)와 [개선 대장](IMPROVEMENTS.md)은 2026-12-02에 보관했습니다. 회사 적용 조건은 [운영 인수](../operations/operational-acceptance.md)를 따릅니다.

## 검증 이력 — 증거는 보존, 현재 절차와 구분

| 기록 | 내용 |
|---|---|
| [Windows GUI 수용 체크리스트](validation/gui-acceptance-checklist.md) | 후보별 수용 결과·잔여 검증 조건입니다. 이전 운영 경로에서도 연결됩니다. |
| [PROD-04B Docker SSH 업로드 상태](validation/prod-04b-ssh-status.md) · [정제 증거](validation/prod-04b-ssh-status-evidence.json) | 같은 업로드 ID 상태 전이, SSH 복구 전후 해시, jail과 서버 원본 UID 권한, Docker 정리 검증 |
| [PROD-03I 실제 SSH 업로드](validation/prod-03i-ssh-upload.md) | Windows에서 Rocky 8.4로 실제 전송 두 건, 승인 대기, 전송 중단·중복·키 불일치, Docker 정리 검증 |
| [fix-01 추가 검증](validation/sprint-01-quality-admin-validation.md) · [fix-01 정제 프로세스](validation/sprint-01-fix-01-process-evidence.json) · [자동화 입력](validation/sprint-01-fix-01-runtime.json) | 1차 리뷰35dde8a/926건 보존 후 2e4b8f9 제품 입력966건·readiness8/headless3. 사람용 출력·사전 점검·소유 사본 정리·번호 콘솔·내용 해시 없는 목록. 실제 SSH 성공/운영 인수 별도 |
| [SPRINT-01 품질·관리 편의](validation/sprint-01-quality-admin-validation.md) · [정제 프로세스](validation/sprint-01-process-evidence.json) · [당시 자동화 입력](validation/sprint-01-runtime.json) · [보관한 생성 진행표](validation/local-completion-progress.md) | 2026-11-12, e24aa93 Windows890·readiness8/headless3, 이전 후보의 인코딩 실패 보존. 실제 SSH/GUI/회사 인수 미실행 |
| [로컬 보완 스프린트](validation/local-completion-validation.md) · [당시 진행표](history/local-completion-progress-pre-sprint-01.json) · [정제 검증](validation/local-completion-runtime.json) · [성능 비교](validation/local-completion-performance.json) | 1a7740f·Windows849/WSL848+1 제외·양 OS 게시/HTTP/운영 CLI·새 GUI8/51. 43개 전수/WSL broker/회사 인수 미완료 |
| [클라이언트 수용 closure](validation/client-acceptance-closure-validation.md) · [정제 JSON](validation/client-acceptance-closure-results.json) | 75ea591·Windows789/WSL788+1Windows-only 제외·양 OS publish HTTP/HTTPS·새 cohort 네 GUI 초기 설정/재연결/v1 수명·관리형 일반v2 취소/Range·14/51사례. 전체 수용/회사 인수 미완료 |
| [클라이언트 에디션 분리](validation/client-editions-validation.md) | 일반/개발자 EXE·두 MSI·base/addon RPM·GUI 취소/재개·667개 양 OS·실제 마우스 환경 제약 |
| [운영 안전성 후속](validation/operations-closure-validation.md) · [정제 실행](validation/operations-closure-evidence.json) · [성능 비교](validation/operations-performance-comparison.json) | 양 OS664개·최신 headless3/readiness8·취소/캐시/정리/복원/인증·순번 병목·비설치 MSI/RPM·실환경 보류 |
| [이전 headless 통합](validation/headless-operations-validation.md) | 당시635개·기능 구현과 초기 성능 미달 이력. 현재 판정과 구분 |
| [빠른 비대화형 개선](validation/quick-wins-validation.md) · [정제 JSON](validation/quick-wins-evidence.json) | 양 OS601개·실제 IPC 근거 누락/구형·진단 합성·준비도 CI·양 OS 각8개·원격/GUI 보류 |
| [최초 연결 진단·오류 해결](validation/readiness-validation.md) · [정제 JSON](validation/readiness-evidence.json) | 양 OS587개·읽기 전용 doctor·선택/승격/구형 호환·게시 E2E·실제 양 모드 설치/복구/복원·게시본별 수용 구분·사용자 GUI 검증 중단 |
| [승인·승격 분리](validation/release-promotion-validation.md) · [정제 JSON](validation/release-promotion-evidence.json) | a8080ea·양 OS568개·권한별 추천·DB 이전·pending/running 불변·실제 지정 대기 GUI |
| [데이터 수용 후속](validation/runtime-data-acceptance-completion.md) | cf99ba1 보강·양 OS552개·scope별 비교·사용자 직접 GUI 조작 대기 |
| [UE 데이터 경로·수용 준비](validation/real-ue-data-safety-validation.md) · [정제 JSON](validation/real-ue-data-safety-evidence.json) | opt-in 경로 보호·Windows/WSL542개·게시 합성 host·HTTP/HTTPS, 실제 UE GUI 입력 제약과 재개 순서 |
| [실제 UE 패키지](validation/real-ue-package-validation.md) | ma0t10_dt Windows 패키징·실제 GUI 설치/실행·수명, 보호 경로와 회사 미검증 범위 |
| [배포 통합](validation/distribution-validation.md) | 초기 ZIP/JSON·권한·Windows/WSL 통합 시험 |
| [성능](validation/performance-validation.md) | PERF-01~04 측정 방법·결과·지연 미달 |
| [인증](validation/intranet-auth-validation.md) | 요청 서명·credential·HTTP/HTTPS·환경 제약 |
| [인증 부하 JSON](validation/intranet-auth-load-results.json) | 위 인증 시험의 구조화 측정 결과 |
| [배포 서명·runtime 1차](validation/deployment-safety-validation.md) | MSI 순서·native 후손·Agent·변경 차단 |
| [runtime 후속](validation/runtime-safety-completion-validation.md) | 상태 저장·서비스 전환·장애 주입 |
| [UI 최종 수용 진행](validation/ui-acceptance-finalization.md) · [정제 JSON](validation/ui-acceptance-finalization-evidence.json) | ab37 게시본 portable 설치/수명/복구·정상 백업, 이후 상태 결함 보완과 최종 재검증 대기 |
| [새 GUI 실제 수용 후속](validation/gui-validation-completion.md) | 이전 설치 표시·정확한 복원·실제 일반 업데이트/개발자 복원·조회 재시도·남은 OS 조합 |
| [포스코DX UI·접근성](validation/poscodx-ui-accessibility-validation.md) | 새 일반/개발자 화면·작업 피드백·설정/접근성·실제/미검증 구분 |
| [관리형 GUI](validation/managed-gui-safety-validation.md) | 일반 설치/실행·창 종료, 개발자 선택·취소·복구·rollback 실제 기록 |

결과와 미완료 항목은 각 검증 당시 환경과 후보 기준입니다. 현행 성능 옵션은 [설정 레퍼런스](../reference/configuration.md#클라이언트-키)를 따릅니다.

클라이언트 closure의 개발자 [관리형](validation/client-acceptance-closure-screens/managed-developer/missing-configuration.jpg)·[portable](validation/client-acceptance-closure-screens/portable-developer/missing-configuration.jpg) 설정 누락 캡처는 기존 화면의 홈 경로 표시 부분을 불투명하게 가린 JPEG 사본입니다. 캡처의 시험 판정과 후보 기록은 원래 결과를 따릅니다.

## 루트 정본에서 이동한 현황 이력

| 기록 | 내용 |
|---|---|
| [현황 이력](history/status-log.md) | 2026-10-12 문서 정리 1단계에서 README·PROJECT_GOALS·IMPROVEMENTS의 날짜·후보별 현황 문단을 원문 그대로 이동. 문장의 “현재/최신”은 당시 기준 |
| [AGENTS 결정 이력·규칙 대응표](history/agents-decisions-log.md) | 2026-10-12 AGENTS 구조 정리에서 옮긴 날짜별 승인·시험 회차 기록(원문)과 원래 규칙 줄별 새 위치 |
| [SPRINT-01 이전 고정 GUI 진행표](history/local-completion-progress-pre-sprint-01.json) | 이전 sourceHash의 GUI8/51·양 OS 자동화와 당시 4종 정본 hash를 그대로 보존. 새 제품 후보 수용과 합산하지 않음 |
| [fix-01 이전 진행표](history/local-completion-progress-pre-fix-01.json) | e24aa93/전체890건·GUI미실행·당시 정본 hash/대장29항목을 보존. fix-01의966건과 혼합하지 않음 |

## 현재 문서에 통합한 입문 가이드

| 입문 주제 | 현행 절차 |
|---|---|
| 서버 준비 입문 | [서버 운영](../reference/distribution-workflow.md), [요청 서명](../reference/intranet-auth.md) |
| ZIP 게시 입문 | [기능 지도 B: 새 버전 배포](../reference/feature-workflow.md) |

## 초기/구 운영 자료

아래의 공개 static 경로·Basic Auth·직접 압축 해제 게시 절차는 신규 운영 구성에 적용하지 않습니다.

| 자료 | 현재 대신 확인 |
|---|---|
| [RHEL 정적 배포·오프라인 반입 이력](redhat-distribution-server.md) | [서버 운영](../reference/distribution-workflow.md) |
| [회사 RHEL 8.4 이전 기록](company-rhel84-dt-update-server.md) | [설치본·운영 인수](../reference/commercial-deployment.md); 회사 검증 완료의 근거 아님 |
| [구 게시 스크립트](release-publish-scripts.md) | [현행 배포 명령](../reference/feature-workflow.md) |
| [구 일반/개발자 사용법](developer-and-general-launcher-usage.md) | [GUI 안내](../reference/launcher-user-guide.md) |
| [초기 개선 노트](launcher-refinement-notes.md) | [개선 대장](IMPROVEMENTS.md) |
| [초기 외부 런처 분석](netmarble-launcher-analysis.md) | 설계 참고 전용 |

원문은 역사 자료로 보존하고 링크와 보관 안내만 관리합니다. 완료 여부를 변경하려면 새로운 실행 증거와 정본 업데이트가 필요합니다.
