# R8-1 실행 결과와 활성 런처 조회

작업 기준은 `origin/main` `013d1607cc72b76599ab8a4eab77069f7dc2ae40`다. 제품과 회귀 시험은 `daa171fac7445d3696546503b95412a5d573a8b3`에 있다. 회사 서버, 실제 UE 패키지, Release는 작업 범위에서 제외했다.

## 구현

- 실행 호스트가 앱과 후손을 기본 3초 동안 관찰한다. 설정에서 1~15초를 지정할 수 있다. 프로세스 계열이 일찍 끝나면 앱 종료 코드 0도 실행 실패로 반환한다. 래퍼가 끝나고 후손이 남으면 관찰을 계속한다. GUI는 비동기로 결과를 받아 시작 실패를 표시한다. Pixel Streaming 준비 상태는 실제 앱에서 확인한다.
- 런처는 시도 ID, 루트 종료 코드, Linux 시그널과 표준 오류 끝부분을 사용자별 보호 로그에 저장한다. 표준 출력은 기존처럼 분리한다. 텍스트 결과와 일일 텍스트 로그에 현지 시각과 UTC를 함께 표시한다. 기존 JSONL의 `timestampUtc`를 유지한다.
- 1.1.6 이상 고정 portable 실행 파일은 네 조회 명령을 확인된 활성 슬롯으로 넘긴다. `--version`은 고정 실행 파일의 빌드를 표시한다. `--build-info`는 검증에 성공한 빌드를 표시한다. `--active-launcher-path`는 확인된 활성 슬롯을 검증한 뒤 경로를 출력한다.

| 명령 | 위임 판단 |
|---|---|
| `status`, `list`, `doctor`, `install-location show` | 현재 확인된 활성 슬롯. 원래 인수, 호출 작업 폴더, 입출력 스트림과 종료 코드를 사용한다. 조회는 pending과 trial을 전환하지 않는다. 명시 `--output`은 기존 출력 파일 경계를 따른다. |
| `doctor --update-folder`, 도움말 | 호출한 실행 파일. ACL 복구에 필요한 진단과 해당 바이너리의 도움말을 직접 제공한다. |
| `run`, Windows GUI | 기존 시작 위임 정책 적용. |
| `install-location set`, `runtime recover`, `service`, `rollback`, 등록·권한·게시 명령 | 조회 위임 범위 밖. 기존 명령별 실행 정책 적용. |

## 회귀 게이트

| 게이트 | 결과와 재현 |
|---|---|
| Windows Release | `.NET SDK 8.0.428`의 `dotnet restore UeDtLauncher.sln` 후 `dotnet build UeDtLauncher.sln -c Release --no-restore`. 경고 0, 오류 0. |
| Windows 전체 시험 | 검증 중. `dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build`. |
| Windows 게시본 회귀 | 검증 중. `tools/test-launch-observation.py`, `tools/test-launcher-self-update.py`의 같은 PID 버튼 경로. |
| Linux 전체 시험 | Docker 초기 overlay에서는 권위 저장소 파일시스템 제약에 걸렸다. 볼륨을 사용한 첫 재실행은 SkiaSharp 시스템 의존 파일 누락으로 중단됐다. CI와 동일한 글꼴·렌더링 전제와 볼륨을 적용해 재검증 중이다. |
| Rocky 8.4 비root | PASS 7개. 후보 게시 파일 SHA-256 `fe8371d8a5173490d6801a1ec44716b6e7887bd5b6b5a21279b0f107feaddc33`. glibc 2.28, UID 10001, DISPLAY·WAYLAND 미설정, 네트워크 none의 로컬 TLS·SSH. `python3.12 tools/test-launch-observation.py --launcher <게시 런처> --ssh-config <격리 설정>`으로 즉시 종료 0/42, SIGTERM, 래퍼 후손, 긴 실행의 SSH 종료 뒤 생존, 실행 비트 누락, 잘못된 shebang을 검증했다. |
| 구형 고정 실행 파일 | PASS. Rocky 합성 서버의 `tools/test-launcher-self-update.py --company-portable`에서 1.1.4 `e717499f3c89a126d08a575ae3e33f4bacc3c022`가 1.1.6 후보를 준비·적용했다. 기존 기본 EXE의 `--build-info`가 활성 빌드를 표시했다. 같은 설치 상태에서 `ee3ec995` 기본 EXE로 `status` 미지원 오류를 확인한 뒤 1.1.6 기본 EXE로 교체했다. `--active-launcher-path`와 위임된 `doctor --summary`가 활성 경로와 빌드를 표시했고 슬롯 상태 파일의 바이트가 일치했다. |
| 문서·diff | PASS. `python tools/check-documentation.py`에 문서 83개, 로컬 링크 803개, 대화형 명령 검사 포함. `python tools/test-markdown-anchors.py` 15개와 `git diff --check` 통과. |
| PR CI | [첫 실행](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47956631166)의 Ubuntu 빠른 시험에서 새 Python 도구의 UTF-8 표준 스트림 초기화와 `read_text` 인코딩 지정 누락이 확인됐다. 두 곳을 고쳤고 `python tools/test-ci-text.py` 6개와 headless 산출물 계약이 통과했다. |

## 변경된 시험과 검토 항목

| 기존 검증 | 변경 |
|---|---|
| 텍스트·JSONL 마스킹 | 기존 마스킹에 현지 시각과 UTC의 동일 시점 대조 추가. |
| 게시본 자동 업데이트 | 활성 슬롯이 있는 고정 실행 파일에서 상대 설정 경로, 활성 실행 파일 식별, 여러 조회, 표준 오류와 비영 종료 코드, pending 무변경을 추가. Windows에서는 권한 확인 실패를 만든 뒤 같은 PID에서 다시 확인 버튼으로 후보 준비까지 확인. |
| 런타임 수명 | 서명 합성 패키지에 조기 종료와 높은 stderr 출력, 마스킹, 래퍼 후손, Linux 시그널과 SSH 생존을 추가. 기존 프로세스 계열·서비스 회귀를 유지. |

검토 항목은 파일시스템별 경로 비교, 확인 기록과 Manifest·파일 해시, 슬롯 링크 및 저장소 경계, 조회 실패 시 기존 슬롯 상태 보존, 자식 stderr와 런처 제어 스트림 분리, 시도별 로그 권한과 마스킹, argv 전달과 Windows PowerShell 스트림, 구형 런처 및 호스트 프로토콜 호환, 위임 종료 코드 전달이다. Linux 관찰 중에는 25ms 간격으로 계열 상태를 확인한다. 서비스는 기존 시작 유예 설정을 사용한다.

구형 고정 실행 파일의 명령 집합은 승인된 새 고정 실행 파일을 준비한 뒤 갱신된다. 현지 결과의 UTC 병기와 포터블 설정 키는 CLI·설정 레퍼런스에 반영했다. 회사 반영 절차의 통합은 R8-4 범위다.

정리 대상은 로컬 시험 전용 임시 게시본·TRX·로그와 `uedt-r81-rocky-proof:local` 이미지다. 런타임·구형 실행 파일 시험 컨테이너는 종료 시 자동 제거했고 서명 키와 권위 저장소를 원격에 올리지 않았다.
