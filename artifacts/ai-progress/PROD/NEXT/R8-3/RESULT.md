# R8-3 Linux 수동 배포 위치 전환

2026-12-08 · 시작 기준 `origin/main` `013d1607cc72b76599ab8a4eab77069f7dc2ae40`. 회사 서버, Release, 실제 UE 패키지는 작업 범위 밖입니다.

## 구현과 운영 문서

- `install-location adopt <절대 경로> --config <설정>`은 대상 경로와 설치 구조, UID·쓰기 권한, 실행 감지 결과를 표시합니다. 기존 수동 파일의 보관·삭제는 운영자가 실행하는 Bash 명령으로 안내합니다.
- 기본 `simple`은 지정한 폴더가 실제 설치 위치입니다. `--layout versioned`는 같은 경로를 해당 트랙의 버전별 설치 기본 폴더로 사용하며 `service`를 지원합니다.
- `--apply`는 서명 설치를 검증한 뒤 구성 세대를 교체합니다. 기존 설치·사용자 파일은 기존 위치에 보관합니다. 설정 교체가 막히면 설정 원본을 보존하며 같은 명령에서 완성된 대상 설치를 다시 검증합니다.
- `doctor --verify-install`의 기준은 현재 등록으로 다운로드하고 서명을 확인한 Manifest입니다. 누락, 해시·실행 비트 변경, 추가 파일, 표식 누락을 표시합니다.
- Linux 사용자 가이드, CLI 레퍼런스, 개발 계약에 해당 내용을 반영했습니다. 1.1.6 회사 가이드 통합은 R8-4 범위입니다.

## 검증

| 게이트 | 결과 | 근거 |
|---|---|---|
| Windows 빌드 및 집중 회귀 | PASS | SDK 8.0.428, `dotnet build UeDtLauncher.sln -c Release --no-restore` 경고·오류 0. 최초 CLI 출력, 설치 위치·토폴로지·재설치 95/95. 리뷰 수정 후 빌드도 경고·오류 0. |
| Rocky 8.4 CLI | PASS | 구현 커밋 `5519232b2507c33298723613a4d5bdb9e90213bb`의 코드를 게시한 `uedt-next02-rocky84:f20bc6f`, glibc 2.28, UID/GID 10001, loopback 환경. `python3.9 -B tools/test-intranet-auth.py --root <합성 경로> --server <게시본> --launcher <게시본> --install-adoption-proof` 종료 0. 수동 파일 보존, 누락·빈 폴더 전환, 실행·링크·별도 마운트·예약 경로 거부, 한글·공백·아포스트로피, Bash 보관·삭제, flock 중단 후 원래 설정 및 재시도, 손상 항목 5종, short·simple 서비스 거부를 확인했습니다. |
| 문서 | PASS | `python tools/check-documentation.py`, `python tools/test-markdown-anchors.py` 15/15 및 `git diff --check`. |
| Windows 전체 시험 | PASS | 리뷰 수정 커밋 `3714c7d6c70a8a9189b1271c53f893fe6387b09c`, Windows NTFS·SDK 8.0.428·PowerShell 7.7.0. `dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build` 2,366 통과, 실패·제외 0, 7분 31초. [Windows CI의 NTFS 시험](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47957721937/job/147111888011)도 2,366 통과, 실패·제외 0, 8분 28초. 공유 레인은 로컬 시험 종료 후 반환했습니다. |
| Linux 전체 시험 | PASS | 리뷰 수정 코드, Debian .NET SDK 8.0.428, ext4 Docker 볼륨의 UID 0 소유 mode 0700 임시 경로, fontconfig. 표준 `dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build` 2,359 통과, Windows 전용 1 제외, 실패 0. 최초 overlay·Skia 실패와 ext4·fontconfig 적용 후의 임시 경로 권한 실패 41건은 별도 결과로 보존했습니다. |
| PR Windows·Ubuntu | PASS | [동일 리뷰 수정 커밋의 Windows·Ubuntu 빌드와 게시본 검증](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47957721937)이 모두 성공했습니다. 증거를 추가한 문서 커밋의 상태는 [PR #127 검사](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/127/checks)에 표시됩니다. [리뷰 답변](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/127#discussion_r4834327303)을 남기고 스레드를 해결했습니다. |

Rocky 첫 시도에서 대화형 `rm` 확인 입력을 프롬프트 전에 보낸 시험 장치가 시간 초과했습니다. 입력을 프롬프트에 맞춘 다음, 재시도에서 설정 교체 콜백이 이미 잠긴 설정 경로를 다시 여는 문제를 발견해 수정했습니다. Linux 첫 전체 실행은 도움말 사용법 첫 줄 순서도 검출했으며 도움말 위치를 바로잡았습니다. 실패와 이후 성공은 별도 로그에 보존합니다.

Rocky 시험 런처 SHA-256은 최초 `a48dfb2ce353629041d3a8b9a07791031d9d013dd78480cf32c4ac1a9eb0cbae`, 리뷰 반영 후 `7b5d93b394723dd197fbea63f1871c1149092f95d598678a2a6f88ec09b858e5`입니다. 배포 서버 SHA-256은 `d98cd018e52f401b0e624b6cf17b3e1bbc87a4b0301dcfc242e75f2122800bfe`입니다.

기존 시험 assertion 변경 없음. 기존 인트라넷 증명에 별도 Linux 전환 시나리오를 추가했습니다.

PR 리뷰에서 권장 버전이 실제 설치 버전보다 앞선 경우를 확인했습니다. 진단은 설치 기록을 찾고 같은 트랙의 해당 버전 서명을 확인한 뒤 검사합니다. Rocky 8.4에서 1.0.0 설치와 2.0.0 권장을 동시에 적용하고, 버전별 정상 설치와 단순 폴더 식별 표식 누락이 모두 실제 설치된 1.0.0을 검사하는 것을 확인했습니다.

## PR 전 점검

| 항목 | 확인 |
|---|---|
| 경로·예약 | 절대 경로, 동일 트랙 선택, 보호 설정·로그·상태·인증서 및 다른 트랙 예약을 확인합니다. 버전별 대상은 지정 경로 아래 선택한 릴리스 ID를 사용합니다. |
| 링크·재분석 지점·마운트 | 기존 경로, 수동 트리, 새 설치 파일에서 링크를 거부합니다. Linux mountinfo에서 대상과 하위의 같은 장치 bind mount도 구분합니다. |
| 경합·원상 | 트랙 및 원본 설치 잠금을 쓰고 대상 교체 전과 설정 게시 전에 상태를 재검사합니다. 설정 저장에는 기존 inode 대조와 원자 교체를 사용합니다. |
| 권한·비밀 | 인증된 Catalog, 서명 Manifest 및 재검증으로 배포를 결속합니다. 로그는 기존 redactor를 사용하고 공개 증거에는 합성 데이터만 사용합니다. |
| 셸 인용 | 경로를 Bash 단일 인용으로 이스케이프합니다. 보관 명령은 충돌 시 기존 파일을 보존하고 삭제 명령은 확인 입력을 받습니다. |
| 구 설정·종료 코드 | 기존 `set --move-installed` 동작과 상대 설정 기준을 유지합니다. 적용은 성공 0, 실패 1, Ctrl+C 130을 사용하며 실제 수동 파일 처리 안내는 미리보기로 출력합니다. |

정리 대상에는 작업 전용 Docker 볼륨 `uedt-r83-validation`의 게시본·서명된 Python RPM·합성 로그와 로컬 임시 폴더 `%TEMP%/uedt-r83-win-15257d8b`의 Windows 시험 증거 약 9 KiB가 있습니다. 리뷰 검증 이후 Docker 볼륨은 약 3.1 GiB였습니다. 원시 로그에는 합성 등록 자료가 있어 공개하지 않습니다.
