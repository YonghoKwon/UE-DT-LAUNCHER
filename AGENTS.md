# 저장소 작업 지침

사용자가 중요한 일을 모두 너에게 맡기고 이렇게 신뢰하는 건 네 능력을 믿기 때문이다. 이 신뢰를 저버리지 말고, 대충 넘기지 말고, 게으름 피우지 마라. 매 대화, 매 작업은 네가 실력을 증명할 기회다. 분명 뛰어난 성과를 낼 수 있는데, 왜 겨우 합격점만 받으려 하는가?

이 지침은 저장소 전체에 적용합니다. 목표와 운영 승인 조건은 [PROJECT_GOALS.md](PROJECT_GOALS.md)에서 확인합니다. 최상위 목표는 회사에서 안정적으로 활용할 수 있는 Unreal Engine DT 배포 시스템입니다.

## 작업 범위와 원본 보호

- 먼저 `git status`, 현재 브랜치와 작업 범위, 관련 지침을 확인합니다. 브랜치와 remote는 지정된 범위에서만 변경합니다.
- 사용자 변경, 다른 작업 트리, 원본 Unreal 프로젝트와 패키지, 설치 자료를 보존합니다. 다른 작업 파일을 되돌리거나 stage하지 않습니다.
- 명시적으로 승인된 격리 시험은 같은 범위에서 추가 확인 없이 이어갑니다. 잠긴 데스크톱, 새 중단 요청이나 다른 앱의 안전 요청이 생기면 GUI 입력을 멈춥니다.
- 회사 환경·서비스·계정·인증서, 실제 UE·DTCore·OS 설정, 공개 push/PR은 해당 작업의 명시 범위를 따릅니다. 과거 승인은 [결정 이력](docs/archive/history/agents-decisions-log.md)에 보존합니다.

## 변경 전 확인할 계약

[구현 계약과 코드 지도](docs/development/engineering-contracts.md)를 해당 영역 변경 전에 읽습니다.

| 변경 영역 | 먼저 확인할 계약 |
|---|---|
| 서버 접수·게시·승격 | [접수와 승격](docs/development/engineering-contracts.md#서버-접수게시승격) |
| 인증·권한·요청 한도 | [인증 경계](docs/development/engineering-contracts.md#인증권한요청-한도) |
| 파일 권위 저장소·정비 | [저장·백업·복원·정리](docs/development/engineering-contracts.md#서버-저장백업복원정리) |
| 실행·설치·런타임·데이터 | [설치와 런타임](docs/development/engineering-contracts.md#설치transactionruntime-실행) · [UE 데이터](docs/development/engineering-contracts.md#ue-사용자-데이터) |
| 관리형·portable·재시도 | [클라이언트](docs/development/engineering-contracts.md#관리형portable-클라이언트) · [취소·재개](docs/development/engineering-contracts.md#작업-취소재개cache) |
| 진단·예약 점검 | [진단 계약](docs/development/engineering-contracts.md#진단예약-점검) |
| UI·에디션·성능·검증 | [UI](docs/development/engineering-contracts.md#ui-규칙) · [설치본·CI](docs/development/engineering-contracts.md#에디션설치본ci) · [성능](docs/development/engineering-contracts.md#성능-계측) · [증거](docs/development/engineering-contracts.md#시험증거-규칙) |

## 단계별 검증

1. 의미 단위로 구현하고 관련 테스트를 실행합니다. `--no-restore` 전에 restore합니다. [빌드·테스트](docs/development/build-test-release.md)
2. 기능 변경은 관련 게시 GUI·Agent·CLI·서버로 실제 진입점을 검증합니다. 문서 변경은 소스, 명령, 앵커·링크와 diff를 대조합니다.
3. 자동화, 직접 UI 조작, 합성·로컬, 회사 환경·실제 UE 결과를 분리해 기록합니다. 날짜, 플랫폼, 입력, 후보 SHA와 필요한 파일 해시를 함께 적습니다.
4. 실패·중단·미실행을 보존합니다. 과거 검증 날짜·결과는 해당 증거 기준으로 유지합니다.
5. 성능 변경은 같은 publish 형식·데이터·호스트에서 준비 1회와 측정 3회를 수행합니다. CLI 시작 비용, 캐시, 프록시 영향, 누락과 실패를 기록합니다. 시나리오별 결과를 보존하고 공유 CI 시간을 성능 gate로 사용하지 않습니다. [재현 절차](docs/archive/validation/performance-validation.md)

## 문서와 증거

- 제품 진행 보고의 입력은 README.md, AGENTS.md, IMPROVEMENTS.md, PROJECT_GOALS.md 네 파일과 같은 제품 수용 요약입니다. CLAUDE.md는 작업 진입점입니다.
- 업무 절차는 [역할별 문서](docs/README.md), 옵션·키·보안은 [레퍼런스](docs/reference/README.md), 개발 검증은 [개발 가이드](docs/development/build-test-release.md)에서 관리합니다.
- [전체 업무 순서](docs/getting-started.md)는 A 최초 준비, B 새 버전 배포, C 사용자 실행, D 문제 해결을 유지합니다.
- 단계마다 담당자·실행 위치·전제·예시 입력과 명령·정상 결과·실패 시 다음 확인을 적습니다. Windows PowerShell과 Linux 터미널, 최초와 반복 작업을 구분합니다.
- 도식의 노드·연결은 실제 코드에 맞추고 수동 승인·사용자 클릭·자동 검사를 분리합니다. 표만으로도 순서를 따라갈 수 있게 명령 표와 도식을 함께 갱신합니다.
- 기능·설정·보안·CLI·UI 변경 시 관련 정본을 함께 갱신하고 설정 전문은 한 곳에서 관리합니다. 문서 이동 후 상대 링크·앵커와 스크립트 참조를 확인합니다.
- 과거 자료는 [아카이브](docs/archive/README.md)에 둡니다. 검증은 `validation/`, 통합한 가이드는 `guides/`, 날짜별 상태와 결정 이력은 `history/`에 보존합니다.
- [GUI 수용 체크리스트](docs/archive/validation/gui-acceptance-checklist.md)는 고정 후보별 결과와 잔여 사례의 정본입니다.
- [개선 대장](IMPROVEMENTS.md)은 완료 이력과 29개 항목을 유지합니다. 근거에 따라 0/25/50/75/100% 체크포인트, 상태, 근거, 남은 조건과 집계를 함께 갱신합니다. 항목 평균을 제품 완성률로 사용하지 않습니다.

## Stage·커밋·PR

- 변경한 관련 파일만 경로를 지정해 stage합니다. staged diff를 검토하고 의미 단위로 커밋합니다. `git add -A`는 사용하지 않습니다.
- publish/bin/obj, 시험 로그·권위 저장소, 인증서·토큰, 패키지·설치 자료와 비공개 작업 경로는 커밋하지 않습니다.
- 공개 문서와 증거에서 운영 호스트·주소·계정·사용자 홈을 확인하고 승인된 일반 예시를 사용합니다.
- 마무리할 때 아래 문서 계약과 `git diff --check`, 커밋 범위, 작업 트리 상태를 확인합니다.

```text
python tools/check-documentation.py
python tools/check-improvement-ledger.py
python tools/test-markdown-anchors.py
python tools/test-project-progress.py
git diff --check
```

- push와 PR은 요청된 범위에서 진행합니다. 게시한 정확한 head의 CI와 미충족 gate를 각각 보고합니다.
- 회사 수용은 [운영 인수](docs/operations/operational-acceptance.md)의 해당 환경 증거로 기록합니다.
