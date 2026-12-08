# R8-1 실행 결과와 활성 런처 조회

작업 기준은 `origin/main` `013d1607cc72b76599ab8a4eab77069f7dc2ae40`다. 최초 구현은 `daa171fac7445d3696546503b95412a5d573a8b3`, Windows 표준 핸들을 보완한 게시본은 `0831ecf72e8178e5ccf4c1f2955067ae8d75d876`이다. 회사 서버, 실제 UE 패키지, Release는 작업 범위에서 제외했다.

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
| Windows 전체 시험 | 최초 구현 후보 PASS 2,366개, 실패 0개, 건너뜀 0개. `dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build`, 9분 18초. 후속 표준 핸들 수정은 게시본 집중 회귀로 확인했다. |
| Windows 게시본 회귀 | `tools/test-launch-observation.py` 3개 통과, 게시 EXE SHA-256 `b902d6b29f9c45642e88e6d78c3d8c1940d3119db851830f92307c99ef386fb3`. 첫 실행에서 즉시 종료 0/42는 통과했다. 래퍼 후손의 호스트에 상속된 호출자 파이프로 stdout 수신이 지연됐다. 상속을 호스트 생성 시에만 막은 뒤 래퍼 후손과 함께 세 사례가 통과했다. |
| Linux 전체 시험 | PASS 2,359개, 실패 0개, Windows 전용 1개 건너뜀. Linux x64 비root SDK 8.0.428 Release 경고 0, 오류 0. Docker 초기 overlay에서는 권위 저장소 파일시스템 제약에 걸렸다. 첫 볼륨 재실행은 SkiaSharp 의존 파일 누락으로 중단됐다. CI와 같은 글꼴·렌더링 패키지와 로컬 ext 계열 볼륨을 사용한 정식 전체 재실행이 통과했다. |
| Rocky 8.4 비root | PASS 7개. 보완 후보 게시 파일 SHA-256 `9036cf1d527d63897408dc9042060fd33ac89c676ad738228c5a32d12b2a68d7`. glibc 2.28, UID 10001, DISPLAY·WAYLAND 미설정, 네트워크 none의 로컬 TLS·SSH. `python3.12 tools/test-launch-observation.py --launcher <게시 런처> --ssh-config <격리 설정>`으로 즉시 종료 0/42, SIGTERM, 래퍼 후손, 긴 실행의 SSH 종료 뒤 생존, 실행 비트 누락, 잘못된 shebang을 검증했다. |
| 구형 고정 실행 파일 | PASS. Rocky 합성 서버의 `tools/test-launcher-self-update.py --company-portable`에서 1.1.4 `e717499f3c89a126d08a575ae3e33f4bacc3c022`가 1.1.6 후보를 준비·적용했다. 기존 기본 EXE의 `--build-info`가 활성 빌드를 표시했다. 같은 설치 상태에서 `ee3ec995` 기본 EXE로 `status` 미지원 오류를 확인한 뒤 1.1.6 기본 EXE로 교체했다. `--active-launcher-path`와 위임된 `doctor --summary`가 활성 경로와 빌드를 표시했고 슬롯 상태 파일의 바이트가 일치했다. |
| 서명 슬롯 조회·권한 재확인 | PASS. Rocky와 Windows에서 `tools/test-launcher-self-update.py --observe-status`의 대표 회귀를 통과했다. Windows 비상승 세션에서 합성 staging DACL에 추가한 쓰기 권한을 제거하고 PID 60824의 [다시 확인]을 UI 자동화로 눌렀다. 같은 PID에서 후보 준비, 정상 종료 후 다음 시작 시 활성화, 이후 조회의 대기 판본 보존까지 확인했다. 첫 Windows 시도는 진단의 `result`와 `reason`을 잘못 대조했고 다음 시도는 권한 안내 창을 닫아도 본체가 종료된다고 가정했다. 테스트가 두 값을 구분하고 안내 창과 본체를 각각 닫도록 수정했다. Rocky 첫 대표 회귀는 아카이브 빌드에 시험용 종료 액터의 SHA 속성이 빠져 중단됐고, 액터에도 같은 후보 SHA를 넣어 통과했다. |
| 서명 HTTPS 배포 | PASS. Rocky 비root loopback의 `bash tools/test-distribution-e2e.sh <서버> <런처> <nginx>`에서 두 버전 설치·실행, 파일 손상 복구, 실행 권한, 다운로드 Range·권한 판정을 검증했다. Windows 작업 트리에서 전달한 첫 스크립트의 CRLF는 격리 시험 사본에서 LF로 변환했다. |
| 문서·diff | PASS. `python tools/check-documentation.py`에 문서 83개, 로컬 링크 803개, 대화형 명령 검사 포함. `python tools/test-markdown-anchors.py` 15개와 `git diff --check` 통과. |
| PR CI | [첫 실행](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47956631166)의 Ubuntu 빠른 시험에서 Python 표준 스트림 초기화와 파일 인코딩 지정 누락을 발견하고 수정했다. [두 번째 실행](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47956892772)의 Linux 준비 회귀는 기존 합성 성공 앱이 시작 직후 종료해 실패했다. 합성 앱의 수명을 늘렸고 종료·설치·복구 검증은 보존했다. 수정 후 Rocky에서 `tools/test-intranet-auth.py --readiness-proof --defer-promotion`을 통과했다. [PR #128 체크](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/128/checks)에서 최신 head의 Windows·Ubuntu 결과를 확인한다. |

## 변경된 시험과 검토 항목

| 기존 검증 | 변경 |
|---|---|
| 텍스트·JSONL 마스킹 | 기존 마스킹에 현지 시각과 UTC의 동일 시점 대조 추가. |
| 게시본 자동 업데이트 | 활성 슬롯이 있는 고정 실행 파일에서 상대 설정 경로, 활성 실행 파일 식별, 여러 조회, 표준 오류와 비영 종료 코드, pending 무변경을 추가. Windows에서는 권한 확인 실패를 만든 뒤 같은 PID에서 다시 확인 버튼으로 후보 준비까지 확인. |
| 런타임 수명 | 서명 합성 패키지에 조기 종료와 높은 stderr 출력, 마스킹, 래퍼 후손, Linux 시그널과 SSH 생존을 추가. 기존 프로세스 계열·서비스 회귀를 유지. |
| 준비 회귀 및 HTTPS 배포 | 정상 실행을 기대하는 합성 페이로드의 기본 수명만 늘렸다. 설치·실행 marker·정상 종료·복구 기대값을 유지했다. |

검토 항목은 파일시스템별 경로 비교, 확인 기록과 Manifest·파일 해시, 슬롯 링크 및 저장소 경계, 조회 실패 시 기존 슬롯 상태 보존, 자식 stderr와 런처 제어 스트림 분리, 시도별 로그 권한과 마스킹, argv 전달과 Windows PowerShell 스트림, 구형 런처 및 호스트 프로토콜 호환, 위임 종료 코드 전달이다. Linux 관찰 중에는 25ms 간격으로 계열 상태를 확인한다. 서비스는 기존 시작 유예 설정을 사용한다.

구형 고정 실행 파일의 명령 집합은 승인된 새 고정 실행 파일을 준비한 뒤 갱신된다. 현지 결과의 UTC 병기와 포터블 설정 키는 CLI·설정 레퍼런스에 반영했다. 회사 반영 절차의 통합은 R8-4 범위다.

정리 대상은 `%TEMP%/uedt-r81-win` 약 4,579 MiB, `%TEMP%/uedt-r81-linux-validation` 약 1,498 MiB의 시험 전용 게시본·TRX·로그와 `uedt-r81-rocky-proof:local` 이미지 약 453 MiB다. 런타임·구형 실행 파일 시험 컨테이너와 익명 시험 볼륨은 종료 시 자동 제거했고 서명 키와 권위 저장소를 원격에 올리지 않았다.

## Astra 검토 후 재검증

2026-12-08 · 리뷰 기준 `0648b0dbf3d6fa069d104024d3e95fc1dfd02f3c` · 보완 코드와 로컬 게시본 `764d7182402b853051219f02e132e9ad652f39df`.

| 지적 | 변경과 검증 |
|---|---|
| 지연 관찰로 인한 조기 종료 오판 | 유예 안에 관찰한 계열 종료만 조기 종료로 표시한다. 유예 뒤 첫 종료 확인은 실제 종료 시각을 알 수 없는 결과로 기록한다. 살아 있는 계열을 유예 뒤 관찰하면 기존 시작 성공을 표시한다. `UeDtLauncher.RuntimeFaultHarness launch-observation-delay`에서 유예 450ms, 자식 최소 수명 800ms, 관찰 전 지연 2,400ms를 주입해 살아 있음 또는 조기 종료로 잘못 보고하지 않는 것을 확인했다. |
| 커밋 직후 취소 출력 | CLI의 성공 출력은 호스트의 시작 확인을 받은 경우에만 실행 성공을 표시한다. 커밋 후 백업 정리 경계에 취소를 주입해 새 파일이 유지되고 stdout에 성공 줄이 생기지 않으며 stderr의 `CANCELLED`와 종료 130을 확인했다. 첫 로컬 시험의 계측 단계는 CLI 진행 이벤트를 보내지 않아 취소 주입이 누락됐고, 실제 커밋 뒤 백업 정리 콜백으로 시험을 수정했다. |
| JSON 비밀값 마스킹 | 민감 키는 값의 타입을 검사하기 전에 마스킹한다. 숫자·불리언·null·문자열·객체·배열과 혼합 stderr를 회귀로 확인했다. 일반 숫자 필드는 원래 타입과 값을 유지한다. |

Linux x64 Docker에서 `.NET SDK 8.0.428` Release 빌드 경고 0, 오류 0과 `dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~DiagnosticsTests|FullyQualifiedName~PreparedUpdateTests"` 31개 통과를 확인했다. Windows 전체 시험은 이 후속 작업에서 로컬 레인을 사용하지 않고 PR CI로 검증한다.

Rocky 8.4/glibc 2.28, UID 10001, DISPLAY·WAYLAND 미설정, Docker `--network none`의 loopback에서 회사용 portable **배포 파일의 복제본**으로 합성 전환을 확인했다. 시작판은 `1.1.5+013d1607cc72b76599ab8a4eab77069f7dc2ae40`, ZIP SHA-256은 `8d3ac04325b035164dfb87e9b61e395644eb4f629d366c1084123e3965d2ee77`, 기본 ELF SHA-256은 `913ca85c2619741287c86b285a2531a95640b9dec2295582c1ca49ff62eee116`이다. 같은 호스트의 1.1.6 후보 ELF SHA-256은 `0133be6ac87f488e9eced57eba34b96bd7bc0bc7441c77b807306b8944aba1c6`이다.

- `tools/test-launcher-self-update.py --company-portable` PASS. 서명 오류와 연결 중단에도 대기판을 유지했고, 서버가 복구된 다음 시작에 `1.1.6+764d7182402b853051219f02e132e9ad652f39df`가 활성화됐다. 고정 1.1.5 ELF와 보호 파일 7개의 바이트가 유지됐다.
- `tools/test-launch-observation.py --ssh-config <격리 설정>` PASS 7개. 종료 0/42, 시그널, 래퍼 후손, SSH 종료 후 생존, 실행 비트 누락, 잘못된 shebang을 재검증했다. 실제 보호 로그에서 숫자형 `passcode`와 불리언 `signature`가 마스킹되고 일반 숫자 필드가 유지됐다.
- 후속 시험 임시 자료는 `%TEMP%/uedt-r81-astra`에 보관했다. 격리 컨테이너와 익명 볼륨은 종료 시 자동 제거했다.

## Astra 2차 수정

2026-12-08 · 리뷰 기준 `9652032cac49a095164b761e731771e817a64cb1` · 제품·시험 후보 `7445034330048759f1de52d4780c19bd12101292`.

| 지적 | 수정과 재검증 |
|---|---|
| 유예 전 생존 표본으로 시작 성공 | Windows Job과 Linux waitpid의 생존 조회 직전에 단조 시각을 읽는다. 유예 전 표본 직후에 지연을 주입해 시계가 유예를 넘겨도 그 표본이 성공 근거로 쓰이지 않음을 확인했다. |
| 유예 이후 종료가 시작 실패로 표시 | 시작 등록과 네이티브 생존 관찰을 병행한다. 유예 이후 살아 있음을 확인한 결과를 종료 응답에도 보존한다. 런타임 호스트의 시작 등록 응답을 합성 앱 종료 뒤까지 지연해 첫 응답이 `completed`여도 시작 성공으로 판정되고 런타임 상태가 정지로 기록되는 것을 확인했다. 종료 사실만 늦게 읽었고 유예 이후의 생존 표본이 없으면 확인 시각을 놓친 진단을 반환한다. |
| 내부 시간 초과가 사용자 취소로 표시 | 콘솔 취소 또는 작업 기록에서 확인된 취소만 `CANCELLED`·130으로 처리한다. HTTP Manifest 요청과 실제 로컬 Agent IPC의 응답을 각각 지연해 `TIMEOUT`·1을 확인했다. 사용자 토큰 취소와 커밋 직후 취소의 130 회귀도 유지했다. |

Docker .NET SDK 8.0.428 Release 빌드는 경고 0, 오류 0이었다. `DiagnosticsTests`, `PreparedUpdateTests`, `RunTimeoutTests` 집중 시험 34개가 통과했다. Rocky 8.4/glibc 2.28 비root의 게시 후보 ELF SHA-256은 `84f824d2bab63112f8a4dca813ddcbe4077e3b6aaa7d1a0e4267b5fc525f6811`이다. `RuntimeFaultHarness launch-observation-delay`와 SSH 종료 후 생존을 포함한 `tools/test-launch-observation.py` 7개가 통과했다. Windows는 PR CI를 사용한다.

같은 후보로 `tools/test-launcher-self-update.py --company-portable`도 재실행했다. 실제 1.1.5 `013d1607cc72b76599ab8a4eab77069f7dc2ae40`에서 서명 오류와 연결 중단을 거친 뒤 1.1.6 `7445034330048759f1de52d4780c19bd12101292`를 활성화했다. 고정 ELF와 보호 파일 7개의 바이트를 유지했다. 후속 시험 자료는 `%TEMP%/uedt-r81-astra2`에 보관했다.

[첫 2차 수정 CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47968843609)의 Ubuntu는 통과했다. Windows는 기존 실행·서비스 회귀를 통과한 뒤 지연 등록 시험에서 호스트가 `storage-failed`·`LaunchPending`을 반환했다. Windows 레인에서 재현한 뒤 시험 호스트도 제품처럼 세 표준 스트림을 각각 리다이렉트하도록 수정했다. 수정한 Windows 게시본으로 `RuntimeFaultHarness launch-observation-delay`가 3회 연속 통과했다. Windows 레인을 반환했고 [PR 체크](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/128/checks)에서 수정 head의 CI를 확인한다.

## Astra 3차 수정

2026-12-08 · 리뷰 기준 `a7ed74a7f1cf341bfb7750bb075d16e5ed4989d8` · 제품·시험 후보 `67258fa49128e640ebb7e0dc728003f876f4355d`.

| 지적 | 수정과 회귀 |
|---|---|
| 유예 직후 종료가 다음 25ms 조회에 가려짐 | 유예 경계에 근접하면 단조 시계로 기한에 맞춰 최종 생존 조회를 예약한다. 기존 생존 표본 직전 시각 규칙과 종료 응답의 확인 증거는 유지한다. 일반 주기로는 다음 조회에 걸리지 않는 기한 직후 종료를 주입해 시작 성공을 확인했다. 운영체제 지연으로 기한의 생존 표본을 놓치고 종료 시각을 알 수 없으면 기존 미확인 진단을 유지한다. |
| 회수된 Linux PID의 재사용 | 네이티브 호스트가 회수 전에 PID와 Linux boot ID·starttime 또는 Windows 생성 시각을 잡는다. 지연된 보고를 처리할 때 실제 PID·소유자·생성 시각을 대조한다. 값이 다른 PID 재사용과 생성 시각이 없는 보고는 복구를 막는 신원으로 등록하지 않는다. 일치하는 살아 있는 신원은 기존대로 복구를 차단한다. 새 IPC는 두 값을 한 필드로 보내므로 구형 Agent에 미검증 PID만 전달하지 않는다. |

Docker .NET SDK 8.0.428 Release 빌드 경고 0, 오류 0. `RuntimeStoreTests`, `DiagnosticsTests`, `PreparedUpdateTests`, `RunTimeoutTests` 40개 통과. Rocky 8.4/glibc 2.28 비root에서 게시 후보 ELF SHA-256 `ddd10d3340abc7e9bd5b55024ffcb72a7536d3ed42454988b12c69ae1639b723`으로 `RuntimeFaultHarness launch-observation-delay`와 SSH 종료 후 생존을 포함한 `tools/test-launch-observation.py` 7개가 통과했다. 같은 후보에서 실제 1.1.5 `013d1607cc72b76599ab8a4eab77069f7dc2ae40`를 1.1.6 `67258fa49128e640ebb7e0dc728003f876f4355d`로 활성화했으며 고정 ELF와 보호 파일 7개를 보존했다. 후속 시험 자료는 `%TEMP%/uedt-r81-astra3`에 보관했다. Windows는 [PR CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/128/checks)에서 검증한다.

## 승인된 4차 수정

2026-12-08 · 리뷰 기준 `12a882f591e81efcd74d796960d5e4bd6939bf3d`.

| 범위 | 수정과 검증 |
|---|---|
| 시작 미확인 | 종료 응답에서 시작 미확인을 경고 결과로 전달한다. CLI 회귀에서 종료 0과 `WARN` 한 줄을, 헤드리스 GUI 회귀에서 `시작됨(확인 지연)` 표시를 확인했다. 시도 로그에는 `state=observation-missed reason=grace-sample-missed`가 기록된다. 게시본에서 실제 조기 종료 0·42가 계속 `FAIL`과 종료 1을 반환함을 확인했다. |
| 구형 PID 단독 보고 | 보고를 받자마자 PID와 생성 시각·소유자를 조회해 복구에 사용할 신원을 기록한다. 첫 보고에서 신원을 확인하지 못한 경우를 기록하고, 동일 시도의 재보고로 그 PID를 새 신원에 결속하지 않는다. 테스트에서 호스트가 소실된 상태의 살아 있는 페이로드 및 신원 미확인 페이로드가 각각 복구를 차단함을 확인했다. |

Docker .NET SDK 8.0.428 Release는 경고 0·오류 0이었다. 집중 시험 98개와 Rocky 8.4의 비root 게시본 실행 7개, 네이티브 관찰 회귀, 기존 1.1.5에서 후보 1.1.6 활성화가 통과했다. 로컬 게시 후보는 `a0988c2a73d20a40ebbbf1761219a997663cb77c`, ELF SHA-256은 `6352a14ca2bf55dfce92011776cc6c72e0f7e7eb9fe4321e3d976d41132b84c7`이다. 이후 같은 엔진을 재사용할 때 이전 경고를 초기화했고 최종 head는 [PR CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/128/checks)에서 검증한다.

## 승인된 5차 수정

2026-12-08 · 리뷰 기준 `f7f83ee2ae955bf307e0c43f236d5546858f87a7` · 코드·시험 `1b0f27cfc41e24aa2672edabaae5639e3ce46430`.

- 복구에서 페이로드의 PID와 생성 시각만 대조한다. Linux에서 PID만 보고한 셸 래퍼를 실제로 `sleep`으로 `exec`하고, 호스트 소실을 주입했다. 같은 PID·생성 시각이면 복구를 차단했고, 생성 시각을 이전 값으로 바꾸면 복구를 허용했다. Windows 시험 분기는 실제 OS 생성 시각과 모의 실행 이미지 변경을 사용한다. Docker 소스 사본에서 예전 전체 신원 비교를 복원하면 Linux 회귀가 복구 차단 단언에서 실패했다.
- `RuntimeFaultHarness launch-observation-delay`의 지연 등록 종료 응답에 `GraceSurvived`와 경고 없음 단언을 추가했다. Rocky 8.4 비root에서 지연·기한·종료 응답 시험이 통과했다.
- Docker .NET SDK 8.0.428 Release 집중 시험 43개를 통과했다. 최종 head의 Windows·Ubuntu는 [PR CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/128/checks)에서 확인한다.
