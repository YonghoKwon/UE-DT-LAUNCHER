# 참고 자료 색인

<a id="현재-운영-문서-색인"></a>

현재 작업 절차는 [역할별 문서](../README.md)에서 시작하세요. 이 폴더의 이전 운영 문서 경로는 새 절차로 연결합니다. [스프린트 검증](archive/validation/local-completion-validation.md), [생성 당시 진행표](archive/validation/local-completion-progress.md), [현황 이력](archive/history/status-log.md)은 각 기록의 환경과 시점에 해당합니다.

| 루트 정본 | 역할 |
|---|---|
| [README](../../README.md) | 구현된 기능·현재 상태·시작 방법 |
| [AGENTS](../../AGENTS.md) | 개발·검증·문서 관리 규칙 |
| [IMPROVEMENTS](../../IMPROVEMENTS.md) | 29개 보완 항목의 진행률·증거·남은 조건 |
| [PROJECT_GOALS](../../PROJECT_GOALS.md) | 회사용 DT 배포 시스템 목표·운영 인수 조건 |

## 무엇을 읽으면 되나요?

| 필요한 작업 | 현재 문서 |
|---|---|
| 처음 준비부터 설치·실행까지 | [A~D 작업 순서](../getting-started.md) |
| 서버 설치·반입·보관 | [서버 설치](../operations/server.md) · [릴리스](../operations/release.md) · [유지보수](../operations/maintenance.md) |
| 요청 서명·공개키 등록·키 교체 | [PC 등록](../enrollment.md) |
| 클라이언트와 보호 설정 | [Windows](../clients/windows.md) · [Linux](../clients/linux.md) · [관리형](../clients/managed.md) |
| exact 검증·복구·실행 상태 | [개발자](../clients/developer.md) · [문제 해결](../troubleshooting.md) |
| 이름·이미지·표시 설정 | [프로젝트 표시](../operations/project-appearance.md) |
| 운영 체크리스트와 시험 가이드 | [운영 인수](../operations/operational-acceptance.md) · [Windows Lab](windows-lab/README.md) |

처음 한 번 하는 서버 설치·PC 등록과 버전마다 수행하는 반입·게시·검증은 [작업 순서](../getting-started.md)에 연결돼 있습니다.

## 검증 증거와 과거 자료

[아카이브 색인](archive/README.md)에서 찾습니다. **보관된 검증 결과는 유효한 이력**이지만 해당 날짜·환경·범위를 넘는 보장은 아닙니다.

- `archive/validation/`: 배포·성능·인증·runtime·GUI 실행 기록과 관련 측정 JSON.
- `archive/guides/`: 현재 가이드에 통합한 중복 입문 문서.
- `archive/`의 기존 자료: 초기 설계·구 정적 서버·이전 게시 방식.

현재 기능/진행률은 루트 정본, 현재 명령은 위 가이드, 실제 과거 결과는 검증 이력에서 확인합니다. 이 세 가지를 섞어 완료 여부를 판단하지 않습니다.

## 관리 규칙

- 기능과 명령의 현재 설명을 검증 기록에만 두지 않습니다. 가이드에 반영하고 이력은 보존합니다.
- 과거 실행 날짜·수치를 새 문서 점검 날짜나 재시험 결과로 바꾸지 않습니다.
- 이동 시 Markdown 상대 링크와 코드/스크립트의 문서 경로 참조를 함께 확인합니다.
- `python tools/check-documentation.py`와 `python tools/check-improvement-ledger.py`로 구조·링크·집계를 검사합니다.
