# 문서 이동 · 런처 설정·사용

현재 절차는 [새 안내](../clients/windows.md)에서 확인하세요.

<a id="portable-런처-자체-업데이트"></a>
<a id="기존-pc의-최초-한-번"></a>
- [런처 업데이트](../clients/windows.md#런처-업데이트)

<a id="windows-powershell-파이프와-파일-출력"></a>
- [PowerShell 출력](../clients/windows.md#powershell-출력)

<a id="기존-httpsbearer-관리-설정-예시"></a>
<a id="설정-파일의-역할"></a>
- [보호 설정과 연결 확인](../clients/managed.md#보호-설정과-연결-확인)

<a id="런처-설정cli-레퍼런스"></a>
<a id="레거시-호환과-검증-범위"></a>
<a id="업데이트실행"></a>
- [Windows 일반 런처](../clients/windows.md)

<a id="런처-판-발행"></a>
- [런처 업데이트 발행](../operations/release.md#런처-업데이트-발행)

<a id="선택적-ue-데이터-경로-2026-10-02"></a>
<a id="성능-옵션"></a>
- [설치와 실행 상태](../troubleshooting.md#설치와-실행-상태)

<a id="실행-안전성"></a>
<a id="실행-차단과-이전-제한-안내"></a>
- [실행 상태 수동 확인](../troubleshooting.md#실행-상태-수동-확인)

<a id="알림-영역에서-계속-실행"></a>
- [알림 영역](../clients/windows.md#알림-영역)

<a id="업로드와-플랫폼별-안내"></a>
- [릴리스 준비·반입·승격](../operations/release.md)

<a id="윈도우-바로가기와-시작-진단"></a>
- [시작과 바로가기](../clients/windows.md#시작과-바로가기)

<a id="인증정보와-점검"></a>
<a id="최초-연결-준비도와-오류-조치-2026-10-03"></a>
- [연결과 권한](../troubleshooting.md#연결과-권한)

### 현재 GUI 수용 체크리스트

2026-11-27 PROD-25 [로컬]. 09L의 소스 `0703ce0` 고정 게시본 파일 372개 해시를 대조했습니다. Windows RDP 1920×1080, OS 배율 100%에서 필수 97개 중 **96 PASS·0 FAIL·1 NOT_RUN**입니다.

| 조합 | PASS | FAIL | NOT_RUN |
|---|---:|---:|---|
| 일반 portable | 26 | 0 | 0 |
| 일반 관리형 | 26 | 0 | 0 |
| 개발자 portable | 22 | 0 | 1 · `B-repair-followup` 부분 관측 |
| 개발자 관리형 | 22 | 0 | 0 |

계속 확인할 개발자 portable 사례는 정상 설치의 조회, 미설치 안내, 설치된 대상의 손상 복구와 commit 뒤 조회 오류에서 재적용 0회를 한 후보에서 확인합니다. OS 배율 125/150%는 RDP 제약으로 사용자가 생략했습니다. 실환경 T16·LocalService 인증과 PR #42 병합 후보의 직접 GUI 시험은 미실행입니다. [회사 이관](commercial-deployment.md#실환경-이관-체크리스트)

2026-11-12 SPRINT-01의 새 제품 게시본은 실제 GUI를 실행하지 않았습니다. 아래 고정 게시본의 8/51 이력은 [이전 생성 진행표](archive/history/local-completion-progress-pre-sprint-01.json)에 보존하며 새 게시본의 통과로 합산하지 않습니다. 당시 Windows 전체 자동화890건(일부 headless UI 검사 포함)과 게시 CLI readiness8/headless3는 [별도 기록](archive/validation/sprint-01-quality-admin-validation.md)을 따릅니다. 이 체크리스트의 남은 직접 수용 조건은 그대로 유지합니다.

이전 후보의 사례별 판정은 [로컬 보완 스프린트 검증](archive/validation/local-completion-validation.md#현재-새-gui-수용과-미완료)과 [생성 진행표](archive/validation/local-completion-progress.md)에 보존합니다. 한 사례의 전체 조건을 동일 게시본에서 충족할 때 통과입니다.

동일 제품 snapshot/cohort에서 accept-mg(관리형 일반), accept-md(관리형 개발자), accept-pg(portable 일반), accept-pd(portable 개발자)를 순차 준비했습니다. CLI 선설치가 없고 각 root/IPC가 독립적입니다. 제품을 다시 수정하면 영향받는 실제 GUI 수용을 새 게시본으로 수행합니다.

| 사례 | 확인 기준 |
|---|---|
| 초기 설정·연결 | 수정 후 조회만·에디션 고정·서비스/서버 재연결·파일 불변 |
| 빈 목록·승격 | 이전 카드 제거·추천 대기→promote 후 조회만 |
| 설치·실행·수명 | v1→v2 정확한 실행, v1 보존·GUI 종료 후 자식 유지 |
| 트레이 상주·종료 | 실제 Windows 알림 영역에 아이콘 표시·메뉴 열기·열기 후 같은 창 표시·종료 후 합성 앱 생존 |
| 개발자 exact 확인 | 취소 불변·승인 대상만 실행 |
| 취소·재개 | 실제 수신 중 취소·즉시 재개·Range·hash·완료 버튼 정리 |
| 실행 중 보호 | 생존 전후·변경 차단·보호 hash 동일 |
| 문제 해결 | 정상은 조회만·손상은 복구·commit 후 조회 오류에서 재적용0회 |
| 정상 backup/복원 | 정상 추가 repair·전체 backup hash·취소/변경preview 거부/새 확인/적용 |
| 복원 후 조회 | file-transition 뒤 실제 Catalog 오류1회·조회만 재시도 |
| 정리·진단·인증 오류 | partial failure/잔여 수·정리만 재시도·ZIP·401/403/서명/지원ID |

지원 해상도 추가 조건·내레이터·실제 UE 데이터·회사 계정은 각각 UI-01/03·USER-01·운영 인수 항목에서 별도 관리합니다.

이전 후보의 사례별 판정은 [현황 이력](archive/history/status-log.md), 단계별 근거는 [클라이언트 closure 검증](archive/validation/client-acceptance-closure-validation.md)과 [클라이언트 작업 흐름 검증](archive/validation/client-workflow-validation.md)에 이력으로 남아 있습니다. GUI 설치를 CLI 선설치로 대체하지 않습니다.
