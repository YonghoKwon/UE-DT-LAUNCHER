# 도구 색인

저장소 루트에서 실행합니다. 입력과 예시는 [빌드·시험·공식 릴리스](../docs/development/build-test-release.md), [회사 빌드](../docs/operations/company-build.md), [공개 릴리스와 이관](../docs/development/company-release.md), [구현 계약](../docs/development/engineering-contracts.md)에 있습니다. CI 열은 공개 저장소의 [build](../.github/workflows/build.yml)와 [release](../.github/workflows/release.yml) 기준입니다.

| 분류 | 도구 | 용도·사용 시점 | CI 사용 |
|---|---|---|---|
| 회사 배포 빌드 | [build-dt-setup-bundle.py](build-dt-setup-bundle.py), [package-company-release.py](package-company-release.py) | Windows 개발 PC의 회사 릴리스 스크립트가 서버 번들과 portable·해시를 만들 때 호출 | 로컬 빌드에서 호출 |
| 회사 후보 인수·게시 | [company-release-candidate.py](company-release-candidate.py) | 인수 후보의 파일 목록·크기·해시를 기록하고 승인된 기록으로 후보와 게시 자산을 확인 | 가이드 합성 시험 |
| 앱 배포 보조 | `generate-manifest.*`, `publish-release.*`, `publish-wizard.sh`, `update-catalog.*`, `launcher-bin.sh` | 역할 문서가 지정한 OS 셸에서 패키지 생성 및 기존 정적 방식 유지보수 | 현재 워크플로 직접 호출 없음 |
| 런처 업데이트·공식 패키지 | [package-launcher-update.py](package-launcher-update.py), [write-release-checksums.py](write-release-checksums.py), [verify-rpm-payload.py](verify-rpm-payload.py) | 에디션별 런처 교체 ZIP, 패키지 공개 전 체크섬과 RPM payload 검사 | build 자체 업데이트, release 파일 검증 |
| 문서·빠른 합성 계약 | `check-documentation.py`, `test-markdown-anchors.py`, `check-headless-artifacts.py`, `test-{fixture-contract,metric-contract,performance-summary,evidence-contract,readiness-summary,rpm-contract,ci-text}.py` | 명령·링크·앵커 및 증거·합성 입력 계약을 변경할 때 | build 양 OS |
| 게시한 클라이언트·서버 시험 | `test-{package-editions,release-promotion,release-retention,intranet-auth,launcher-self-update}.py`, `run-{readiness-regression,headless-operations}.py` | 임시 개인 root에서 게시 CLI·Agent·서버, 권한, 복구, 전환 검증 | build 양 OS |
| 런타임·마이그레이션 시험 | `test-{runtime-family,runtime-broker,runtime-crash-boundaries,runtime-validation,migration-safety,service-runtime,agent-service-target}.py` | 프로세스 수명, 중단·복구, 서비스 계약 변경 후 | build 양 OS |
| OS별 시험 | `test-distribution-e2e.sh`, `test-linux-portable-install.py`, `test-windows-packaging.ps1` | 인증 HTTPS, Linux portable, Windows 패키징 실패 게이트 | build Linux 또는 Windows |
| 테스트 하네스 | [AuthorityHarness](AuthorityHarness/PLATFORM.md), `ConsoleStreamHarness/`, `RuntimeFaultHarness/`, `LauncherUpdateTrialFixture/`, `SyntheticGuiApp/`, `UeDtLauncher.TestServer/` | 잠금·파일시스템, 콘솔 스트림, 런타임 장애, 후보 종료, 합성 UI 및 서버 시험 | build가 관련 하네스를 게시하거나 테스트 프로젝트로 호출. 수동 플랫폼·GUI 절차는 각 가이드 참조 |
| 테스트 모듈·보조 | `*_fixture.py`, `*_fixture_support.py`, `*_contract.py`, `published-matrix.py`, `ci_text.py`, `stream_hash.py`, `restore_file_witness.py`, `requirements-ci.txt` | 스크립트에 들어가는 합성 데이터·증거 공유 및 Python 의존성 잠금. 호출자 진입점에서 사용 | build의 설치, 직접 호출·import 및 discovery에 사용 |
| 실데이터 시험 준비 | `prepare*real_ue_fixture.py`, `test*real_ue_fixture.py`, `provision-real-fixture-data.ps1`, `validate-runtime-data-linux.sh` | 승인된 UE fixture 준비와 런타임 데이터 보존 확인 | 패턴 `test*real_ue_fixture.py`의 합성 검증을 build 양 OS에서 discovery. 실제 UE는 승인 환경에서 수동 |
| 운영 인수 준비·실습 | `prepare-company-acceptance.py`, [windows-lab](../docs/development/windows-lab.md), [Rocky Docker 실습](docker/prod-server/README.md) | 인수 계획 생성, 독립된 실습과 예전 배치 경계 재현 | 운영·실습 수동. Docker 자료는 제품 산출물에서 제외 |
| 수동 GUI·성능·회귀 재현 | `benchmark*`, `test*benchmark*`, `gui-*`, `resume-gui-fixture.py`, `prepare-performance-windows-gui.py`, `summarize-performance-comparison.py` | 경로·측정 시점·고정 후보를 정한 승인된 합성 시험 | 수동 측정. 일부 요약·fixture 순수 계약은 build에서 검사 |

회사 이관 목록에는 릴리스 빌드 입력, 시험 진입점과 import 의존성, 패키징 계약 및 문서가 참조하는 워크플로를 포함합니다. 수동 Rocky 성능 실험 경로 `tools/docker/prod-server/bench/`는 [단일 커밋 이관의 추적 파일 제외 목록](../docs/development/company-release.md#이력-없는-단일-커밋으로-이관)을 따릅니다. 원시 로그·시험 키·실제 UE 원본은 비공개 보관하고, 추적 파일은 이관본에서 호출·참조 경로와 기본 검증을 확인합니다.

Rocky 8.4 실습의 [서버 부하 재현](docker/prod-server/bench/README.md)과 [등록 코호트 시험](docker/prod-server/enroll/README.md)은 각각 독립 시험입니다.
