# R8-3 Linux 수동 배포 위치 전환

2026-12-08 · 시작 기준 `origin/main` `013d1607cc72b76599ab8a4eab77069f7dc2ae40`. 회사 서버, Release, 실제 UE 패키지는 작업 범위 밖입니다.

## 구현과 운영 문서

- `install-location adopt <절대 경로> --config <설정>`은 대상 경로와 설치 구조, UID·쓰기 권한, 실행 감지 결과를 표시합니다. 기존 수동 파일의 보관·삭제는 운영자가 실행하는 Bash 명령으로 안내합니다.
- 기본 `simple`은 지정한 폴더가 실제 설치 위치입니다. `--layout versioned`는 같은 경로를 해당 트랙의 버전별 설치 기본 폴더로 사용하며 `service`를 지원합니다.
- `--apply`는 서명된 파일을 별도 폴더에서 준비하고 게시된 파일 전체의 해시와 실행 비트를 검증한 뒤 설정을 바꿉니다. 중단 뒤 같은 명령을 실행하면 런처가 소유를 확인한 작업 폴더만 정리하고 파일을 새로 받습니다. 기존 설치·사용자 파일은 기존 위치에 보관합니다.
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

## Astra 재검증

Astra 검토 기준은 `232619ace3703357226c9a53e854e709877bc40f`입니다. 위 CI 링크와 로컬 전체 시험 수치는 첫 리뷰를 반영한 후보의 이력입니다. Astra 반영 커밋의 최종 Windows·Ubuntu 검사 상태는 [PR #127 검사](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/127/checks)에서 확인합니다.

| 항목 | 수정과 회귀 시험 |
|---|---|
| 홈·시스템·마운트 보호 | 계정 홈과 상위, 시스템 루트와 대상·하위 마운트를 거부하며 보관·삭제 안내 전에 다시 검사합니다. Rocky 미리보기와 적용에서 보호 경로의 안내 명령이 나오지 않는 것을 확인했습니다. |
| 경합 | 같은 파일시스템의 비공개 공간에 서명 배포를 준비합니다. 대상이 없으면 Linux `RENAME_NOREPLACE`를 사용하고 기존 빈 디렉터리는 비어 있을 때만 원자 교체합니다. 마지막 확인 뒤 들어온 파일과 다운로드 중 들어온 파일에 대해 성립하는 것을 단위 시험과 게시본 시험에서 각각 확인했습니다. |
| 원상 복구 | 설정 flock 실패와 설치 폴더 게시 직후 설정 저장 실패를 각각 재현했습니다. 기존 설정과 이전 설치를 보존하며 원래 없던 대상은 없어지고 기존 빈 대상은 접근 모드까지 복구되는 것을 확인했습니다. 기존 설치 잔류를 기대하던 합성 시험의 단정은 이 동작에 맞춰 수정했습니다. |
| 관리 설치 판정 | 해당 트랙의 유효한 표식, 로컬 Manifest와 파일, 서버에서 확인한 서명 Manifest를 대조합니다. 빈 표식 디렉터리 및 가짜 식별 표식이 있는 수동 배포가 수정 없이 안내되고, 같은 트랙의 서명 설치를 별도 위치에 옮겨도 보관·삭제 안내를 출력하지 않는 것을 확인했습니다. |
| 손상 표식 진단 | 식별 표식, 설치 상태 및 설치 Manifest의 손상 JSON을 각각 보고하고, 파일 해시 비교와 복구 안내를 계속하는 것을 확인했습니다. |

- Debian .NET SDK 8.0.428 Release 빌드 경고·오류 0. 집중 회귀 14개 통과, 실패·제외 0. 최초 집중 빌드의 시험 코드 분석 경고는 플랫폼 가드 추가 후 재검증에서 해소했습니다.
- Rocky 8.4, glibc 2.28, UID/GID 10001, loopback 서명 배포. `test-intranet-auth.py --install-adoption-proof` 게시본 시험 종료 0. 최종 런처 SHA-256 `c413f218c0f4230963c98b7052ad75142924fa0a264c5a51e1b7112fc3766e25`, 배포 서버 SHA-256 `d98cd018e52f401b0e624b6cf17b3e1bbc87a4b0301dcfc242e75f2122800bfe`.
- 최초 Astra 반영 커밋 `80d7e50e284a8154dc41c72a88be548893ac7879`의 Linux 로컬 전체 시험은 2,362 통과, Windows 전용 1 제외, 실패 0입니다. 작업 전용 Docker 볼륨 `uedt-r83-validation`에 후속 게시본과 로그를 포함해 약 5.9 GiB가 있습니다.
- 문서 검사, Markdown 앵커 15개, Python 구문 검사, `git diff --check`를 통과했습니다. 이번 수정의 Windows 전체 시험은 PR CI의 NTFS 단계로 검증합니다.

## Astra 2차 재검증

검토 기준은 `d9d4191fedfbe5a9a8fda52525e72b78f616cc2a`입니다. 실제 게시 전 설정 다이제스트, 서명 배포 및 작업 폴더 신원을 전환 기록 하나에 남깁니다. 각 파일의 상태를 기록하는 저널 없이, 남은 준비 폴더와 게시된 내용을 검사해 같은 명령으로 전환을 완료합니다.

| 항목 | 시험 |
|---|---|
| 강제 종료와 재개 | 설치 파일 게시 직후 별도 프로세스에 `SIGKILL`을 주입했습니다. 이전 설정을 보존하고 `install-location show` 및 `doctor --verify-install`의 전환 미완료 표시를 확인했습니다. 같은 `adopt --apply`로 완료했고 진단이 통과했습니다. |
| 롤백 경합 | 원래 없던 대상이나 런처가 게시한 버전별 하위 폴더는 통째로 보관합니다. 게시 후 테스트가 파일을 운영자 파일로 바꾼 상황에서는 개별 파일을 삭제하지 않고 운영자 파일을 원래 위치에 보존했습니다. |
| 손상된 관리 설치 | 서명 Manifest와 표식이 유효한 설치에서 페이로드 전체를 바꿨습니다. 미리보기는 보관·삭제 명령 대신 `run --repair --no-launch`를 안내했습니다. |
| 기존 폴더 속성 | Rocky의 `setfacl 2.2.53`으로 기본 ACL을 설정했습니다. 단순 폴더의 강제 종료·재개와 버전별 폴더의 설정 게시 실패·롤백·재시도 전후에 ACL, inode, UID/GID, 모드가 모두 같았습니다. |

- Rocky 8.4 glibc 2.28 비root UID/GID 10001, loopback. 게시본 시험 종료 0. 런처 SHA-256 `672b574edfe68c9113f16e385bfb56cf422431b76363a49f0ec196bdf87dcc02`, 강제 종료 시험 도구 SHA-256 `3b2096537e810494907c035b7d908cd2893176a94d93bf472ba5668d48e45a90`.
- Release 빌드 경고·오류 0, 집중 회귀 16개 통과, 실패·제외 0. 최초 강제 종료 시험에서 결과 파일이 보호된 설정 폴더에 놓여 거부됐으며, 별도 시험 출력 경로로 옮겨 재검증했습니다. 문서, Markdown 앵커 15개, Python 구문과 diff 검사를 통과했습니다.
- 이 수정의 Windows·Ubuntu 전체 결과는 [PR #127 검사](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/127/checks)에서 확인합니다. 작업 전용 Docker 볼륨 `uedt-r83-validation`은 이번 시험 게시본과 로그를 포함해 약 8.8 GiB입니다.

## Astra 3차 수정 검증

검토 기준은 `e78a6b1a568b782f614093db8b24da4ef08dee4f`입니다.

| 항목 | 시험 |
|---|---|
| 관리 설치의 불완전한 표식 | 설정이 가리키는 설치에서 `identity.json`만, 설치 Manifest만, 두 파일을 모두 지웠습니다. 미리보기와 적용 두 경로에서 보관·삭제 명령이 나오지 않고 복구 안내가 표시됐습니다. 별도로 복사한 설치의 독립된 서명 근거와 하위 설치·준비 폴더가 있는 경우에도 삭제 안내가 나오지 않았습니다. |
| 새 항목의 ACL·그룹 상속 | 기존 대상에 기본 ACL을 설정하고 보조 그룹 10002로 setgid를 설정했습니다. 대상 안에서 준비해 게시한 파일의 ACL과 GID, 하위 디렉터리의 기본 ACL·GID·setgid를 확인했습니다. 강제 종료 후 재개와 게시 실패 후 재시도에서도 대상 자체의 inode, ACL, UID/GID, 모드가 같았습니다. |
| 변경된 파일의 복구 전환 | 강제 종료 후 운영자가 `version.txt`를 바꿨습니다. 단순·버전별 설치의 재개 명령은 변경 경로를 표시하고 파일을 보존한 상태로 설정을 전환했습니다. 같은 설정으로 `run --repair --no-launch`를 실행하자 서명된 내용이 복구되었으며 `doctor --verify-install`이 통과했습니다. |

- Rocky 8.4 비root UID 10001, 기본 GID 10001, 보조 GID 10002, `setfacl 2.2.53`, glibc 2.28, loopback 전용. 게시본 합성 시험 종료 0. 런처 SHA-256 `beb3b3a4ba65a41dba41daf83dac9a212555d64eeb453c313604e3ab18986462`, 강제 종료 시험 도구 SHA-256 `1eeed700f3e8573942b47c91b40a3b295d5ecb6e9ac905cb180c1cb97a2dddce`.
- Release 빌드 경고·오류 0, 집중 회귀 16개 통과, 실패·제외 0. 문서, Markdown 앵커 15개, Python 구문, `git diff --check`를 통과했습니다.
- Windows·Ubuntu는 [PR #127 검사](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/127/checks)에서 확인합니다. 시험 게시본과 로그를 포함한 작업 전용 Docker 볼륨 `uedt-r83-validation`은 약 13 GiB입니다.

## 단순화 최종 확인

검토 기준은 `3e10681c9afafc75988e9fc2b3f5acc2b2902ef2`입니다. 이 단계에서는 재개 및 전환 기록을 제거했습니다. 비공개 작업 폴더의 소유 표식은 설정과 대상 범위, 디렉터리 신원에 결속됩니다. 표식은 정리와 게시 흔적 구분에만 사용합니다. 이전 작업의 준비 파일은 새 설치에 사용하지 않습니다.

| 항목 | 시험 |
|---|---|
| 중단 후 처음부터 재설치 | 다운로드 응답을 프록시에서 보류한 동안 프로세스를 강제 종료했습니다. 같은 명령이 대상 파일을 다시 요청하는 것을 프록시에서 확인했습니다. 별도 프로세스를 준비 파일 검증 중과 설정 교체 직전에도 종료하고 작업 폴더 정리, 이전 설정 보존, 재실행 성공을 각각 확인했습니다. |
| 설정 교체의 선행 조건 | 게시 뒤 작업자 파일로 바뀐 페이로드의 검증을 실패시켰습니다. 이전 설정의 바이트와 대상 파일을 보존하며 `FAIL` 한 줄에 같은 명령 재실행 안내가 나왔습니다. 게시된 파일이 모두 일치하면 재다운로드·재검증 후에만 설정을 바꿨습니다. |
| 소유 확인 실패 | 소유 표식의 서명을 변조하거나 표식을 제거하고, 표식과 작업 폴더를 각각 링크로 바꿨습니다. 각 재시도에서 링크와 파일이 그대로 남았습니다. |
| 이전 안전 동작 | 홈·시스템 경로와 마운트를 거부하고, 관리 설치 손상에 삭제를 안내하지 않으며, 대상 ACL·setgid 그룹을 새 파일과 디렉터리에 상속하는 기존 시험을 유지했습니다. |

- Rocky 8.4 비root UID 10001, GID 10001·10002, `setfacl 2.2.53`, glibc 2.28, loopback 한정. 최종 게시본 시험 종료 0. 런처 SHA-256 `11302d416bf04f9bd9ec5fed9a1571fbd9b1914d315c6b34ef594bc24bdf012a`, 강제 종료 시험 도구 SHA-256 `65cf60f669e4549291a856ede39bbf2dc8f2c7f2cb560336f0f0fdd35ecdc3ca`.
- Release 빌드 경고·오류 0, 집중 회귀 18개 통과, 실패·제외 0. 개발 중 컴파일 오류와 게시 직후 중단 시 같은 대상 아래 준비 경로가 기존 설치 예약과 겹친 것에 대한 실패를 보존했고 수정 후 통과했습니다.
- Windows·Ubuntu는 [PR #127 검사](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/127/checks)에서 확인합니다. 작업 전용 Docker 볼륨 `uedt-r83-validation`에는 시험 게시본과 로그 약 15 GiB가 있습니다.
