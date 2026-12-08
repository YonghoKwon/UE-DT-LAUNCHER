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
| Windows 빌드 및 집중 회귀 | PASS | SDK 8.0.428, `dotnet build UeDtLauncher.sln -c Release --no-restore` 경고·오류 0. CLI 출력, 설치 위치·토폴로지·재설치 95/95. |
| Rocky 8.4 CLI | PASS | `uedt-next02-rocky84:f20bc6f`, glibc 2.28, UID/GID 10001, loopback만 사용한 게시본. `python3.9 -B tools/test-intranet-auth.py --root <합성 경로> --server <게시본> --launcher <게시본> --install-adoption-proof`. 수동 파일 보존, 누락·빈 폴더 전환, 실행·링크 거부, 한글·공백·아포스트로피, 대화형 Bash 보관·삭제, flock 중단 후 원래 설정 및 재시도, 손상 항목, short·simple 서비스 거부를 확인했습니다. |
| 문서 | PASS | `python tools/check-documentation.py`, `python tools/test-markdown-anchors.py` 15/15 및 `git diff --check`. |
| Windows 전체 시험 | 대기 | 공유 Windows 레인 필요. |
| Linux 전체 시험 | 재검증 중 | 첫 Docker 환경의 overlay 권위 저장소 및 Skia 의존성 실패를 유지합니다. ext4·fontconfig 재시도에서 테스트 임시 경로의 보호 권한 실패도 관찰했습니다. |
| PR Windows·Ubuntu | 대기 | 동일 head의 CI와 리뷰 응답을 확인합니다. |

Rocky 첫 시도에서 대화형 `rm` 확인 입력을 프롬프트 전에 보낸 시험 장치가 시간 초과했습니다. 입력을 프롬프트에 맞춘 다음, 재시도에서 설정 교체 콜백이 이미 잠긴 설정 경로를 다시 여는 문제를 발견해 수정했습니다. 두 실패와 이후 성공은 별도 합성 로그에 보존합니다.

기존 시험 assertion 변경 없음. 기존 인트라넷 증명에 별도 Linux 전환 시나리오를 추가했습니다.

## PR 전 점검

| 항목 | 확인 |
|---|---|
| 경로·예약 | 절대 경로, 동일 트랙 선택, 보호 설정·로그·상태·인증서 및 다른 트랙 예약을 확인합니다. 버전별 대상은 지정 경로 아래 선택한 릴리스 ID를 사용합니다. |
| 링크·재분석 지점·마운트 | 기존 경로, 수동 트리, 새 설치 파일에서 링크를 거부합니다. Linux mountinfo에서 대상과 하위의 같은 장치 bind mount도 구분합니다. |
| 경합·원상 | 트랙 및 원본 설치 잠금을 쓰고 대상 교체 전과 설정 게시 전에 상태를 재검사합니다. 설정 저장에는 기존 inode 대조와 원자 교체를 사용합니다. |
| 권한·비밀 | 인증된 Catalog, 서명 Manifest 및 재검증으로 배포를 결속합니다. 로그는 기존 redactor를 사용하고 공개 증거에는 합성 데이터만 사용합니다. |
| 셸 인용 | 경로를 Bash 단일 인용으로 이스케이프합니다. 보관 명령은 충돌 시 기존 파일을 보존하고 삭제 명령은 확인 입력을 받습니다. |
| 구 설정·종료 코드 | 기존 `set --move-installed` 동작과 상대 설정 기준을 유지합니다. 적용은 성공 0, 실패 1, Ctrl+C 130을 사용하며 실제 수동 파일 처리 안내는 미리보기로 출력합니다. |

정리 대상은 작업 전용 Docker 볼륨 `uedt-r83-validation`의 게시본, 서명된 Python RPM, 합성 로그입니다. 원시 로그에는 합성 등록 자료가 있어 공개하지 않습니다.
