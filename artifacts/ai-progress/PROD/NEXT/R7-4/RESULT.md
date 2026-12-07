# R7-4 · 1.1.5 회사 반영 준비

2026-12-07, 합성 환경. 기준 main은 `3e28e7ab49d68f0477cb382399c0f8d04d655868`입니다. [PR #126](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/126).

- 릴리스·최종 Docker 입력 소스 `fef25c7c87daf8cc0278dd03b386b2b60a5b7b51`. Windows 전체 시험과 보호 작업 폴더의 동작 확인은 `e7263543fcacaeaf8760f816a1f540346a0fdf66`에서 실행했습니다. 두 SHA 사이에서 등록 마법사와 문서의 안내 예시 ID만 바뀌었습니다.
- 이전 서버·런처는 공개 1.1.4 자산을 사용했습니다. 등록, 서명 키, 배포 저장소는 각각의 합성 환경에만 있습니다.
- 공개 가이드와 별도로 비공개 회사 반영 가이드와 관리자용 등록 정리 가이드를 준비했습니다. 원시 로그, 실제 설정과 비공개 경로는 비공개 결과 폴더에 보관합니다.
- 로컬 태그 후보 `company-pilot-20261207-1.1.5`. 원격 태그 및 GitHub Release 게시, 회사 서버 접속·반영은 미실행입니다.

## 게이트

| 확인 | 판정 | 근거 |
|---|---|---|
| 로컬 Windows 5.1 및 .NET 8.0.428 Release 빌드 | PASS | 복원 후 솔루션 빌드 경고 0, 오류 0. `full-build.log`. |
| 로컬 Windows 전체 단위 시험 | PASS | 2,363 통과, 실패·건너뜀 0. 별도 쓰기 가능한 보호 NTFS 경로와 격리 PowerShell 7.7.0 사용. `full-windows.log`와 `full-windows.trx`. |
| 관리자 조치 보호 작업 폴더 회귀 | PASS | 9개. Windows PowerShell 5.1에서 ZIP 문자열과 ACL 경계를 검사하고, 정상 정리 및 열린 파일로 삭제가 막힐 때 경고만 표시되는지 확인. |
| 문서, 링크, 붙여넣기 검사 | PASS | `python tools/check-documentation.py`, `python tools/test-markdown-anchors.py`, `git diff --check`. 별도 구문 검사에서 공개 현행 문서와 비공개 가이드의 Bash 159개, PowerShell 67개를 실제 파서로 확인. |
| 회사 값 검사 | PASS | `git grep -Il -F -f <비공개 패턴 파일> HEAD --`와 추가한 줄, 커밋 메시지, PR 본문을 대상으로 `rg -F -f <비공개 패턴 파일> --quiet`. 등록 예시를 합성 이름으로 통일한 뒤 일치 0. |
| 로컬 릴리스 자산 | PASS | PowerShell 5.1, WSL Ubuntu, .NET 8.0.428에서 아래 후보를 제작. SPDX 파일 14개 검증, `sha256sum --strict --check SHA256SUMS.txt`, ZIP CRC, 두 업데이트 sidecar와 Windows 준비 스크립트 일치 확인. 서버 ELF 33개, 최대 GLIBC 2.17. |
| 공개 PR CI Windows·Ubuntu 같은 소스 SHA | PASS | [릴리스 소스 `fef25c7`의 CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47757220294). 양쪽 빌드 경고 0, Windows 2,363 통과, Ubuntu 2,356 통과·1 건너뜀. 양쪽 게시본 headless 검증 통과. 문서 커밋의 확인 결과는 [PR 검사](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/126/checks)에 표시합니다. |
| 회사 설정·장비 및 실제 UE | 미실행 | 회사 반영 승인 후 담당자가 확인합니다. |

## 리허설

| 항목 | 판정 | 실행과 관찰 |
|---|---|---|
| (a) 1.1.4에서 쓰기 권한 차단 | 미실행 | 표준 계정 관리자 준비 대기. |
| (b) 준비 스크립트를 적용한 폴더의 자동 업데이트 | 미실행 | 표준 계정 관리자 준비 대기. |
| (c) 관리자 조치 뒤 1.1.5 자동 업데이트 | 미실행 | (a) 증거를 먼저 수집합니다. |
| (d) 런처 실행 중 조치 | 미실행 | 같은 사용자 창과 PID를 유지한 상태에서 조치 전후를 확인합니다. |
| (e) 1.1.5의 `doctor --update-folder` 출력 | 미실행 | 표준 계정에서 출력을 수집하고 종료 코드, ACL 및 파일 무변경을 확인합니다. |
| Windows 직접 교체와 복원 | PASS | Windows PowerShell 5.1 ConPTY에서 가이드의 값, 바로가기 찾기, 직접 교체, 복원을 편집 버퍼에 붙여넣었습니다. 공식 1.1.4 EXE를 로컬 1.1.5 후보로 교체하고 복원 SHA-256을 다시 대조했습니다. `windows-interactive-paste.log`와 `restore-*.log`. |
| Rocky 8.4 서버 1.1.4 → 1.1.5 | PASS | 비root, systemd 사용자 서비스, XFS, `/tmp` noexec. 대화형 Bash에 값 블록, 환경 점검, 기준 조회, 승인·키 백업을 묻는 반영 한 줄, 최종 조회 및 로그 정리 블록을 차례로 붙였습니다. 누락을 모아 표시하고, HEAD 자동 설정, 전체 활성 등록 자동 대상, 양 OS 승격, 로그 도구 백업·교체 및 최근 20개 제한, 키 백업 위치 표시를 확인했습니다. |
| Docker Linux 런처 1.1.4 → 1.1.5 | PASS | 동일 등록 사용자로 가이드의 `run --no-launch`를 두 번 실행했습니다. 첫 시작은 슬롯을 준비했고 두 번째 시작은 `active=1.1.5`를 적용했으며 온라인 doctor가 성공했습니다. |

Docker 명령은 합성 입력만 마운트합니다. 공용 가이드의 Bash 블록을 Python PTY에서 대화형 Bash의 bracketed paste로 전달했습니다. 암호와 승인 입력은 각각의 프롬프트에만 전달했습니다. 로그 `docker-rehearsal-fef25c7.log`, `uedt-overview.*.log`, `uedt-linux-update.*.log`.

~~~text
docker run --network none --cgroupns private --privileged --tmpfs /run --tmpfs /run/lock --tmpfs /tmp:rw,noexec,nosuid,nodev,mode=1777 <격리 Rocky 8.4 이미지> /sbin/init
UE_DT_SITE_PREVIOUS=1.1.4 UE_DT_SITE_TARGET=1.1.5 UE_DT_SITE_REHEARSAL_NOEXEC=1 bash /tmp/test-dt-setup-systemd.sh /tmp/first.tar.gz /tmp/next.tar.gz existing
~~~

첫 빌드는 시스템 SDK에 8.0.428이 없어 실패했습니다. 격리 SDK에서 다시 빌드하자 PowerShell 5.1의 ZIP 어셈블리 로딩 누락이 확인됐고 두 압축 어셈블리를 로드하도록 수정했습니다. 초기 Docker 시험에서는 마스킹된 `systemd-logind`, 합성 자격 폴더 접근과 Linux 첫 시작의 선택적 프롬프트 대기가 각각 막혔습니다. 새 컨테이너에서 사용자 bus를 초기화하고 합성 자격 경로를 명시한 뒤, 실제 화면에서 승인 질문이 없던 Linux 입력을 바로 진행해 통과했습니다. Windows 콘솔에서는 도중에 열린 런처가 직접 교체를 차단했고 빠른 raw 입력에서 문자가 누락됐습니다. 실제 PSReadLine 버퍼에 붙여넣는 방식으로 재실행하고 교체한 파일과 복원한 파일의 해시를 확인했습니다.

## Windows CI 저장 형식 진단

[PR #123 첫 실행](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47735563220/attempts/1)과 [PR #125 첫 실행](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47749207025/attempts/1)의 Windows 작업에서 `offline-maintenance / verify-source-storage-format` 종료} 1을 확인했습니다. 두 작업은 같은 SHA의 재실행에서 통과했습니다. 최초 실패 로그에 감지된 파일의 분류가 없어 원인을 확정할 수 없었습니다. 후속 실패에서는 합성 저장소 영역, 파일 유형, 원자 쓰기 임시 파일 여부의 허용값만 출력합니다. 원본 경로와 파일 이름은 출력하지 않으며 검사 대상, 예외 및 실패 기준은 유지했습니다. `python tools/test-distribution-maintenance-format.py` 3개 통과.

## 리뷰 점검과 시험 변경

| 점검 | 확인 |
|---|---|
| 경로·링크 | 검증한 ZIP과 승인 해시를 사용합니다. 관리자 보호 작업 폴더 확인 후에 복사·압축 해제하고 정리 직전에도 실제 위치와 재분석 지점을 확인합니다. |
| 실패와 경합 | 준비 스크립트가 성공한 뒤 작업 경로를 빠져나와 정리합니다. 조치가 실패하면 작업 경로를 출력합니다. 정리만 막힌 경우 경고 후 성공 결과를 반환합니다. 직접 EXE 교체와 복원은 전후 SHA-256을 확인했습니다. |
| 권한·비밀 | 관리자에게 준비와 조치를 요청했습니다. 운영 가이드의 암호 입력을 별도 터미널 블록으로 유지했고, 공개 저장소·PR 내용의 회사 값 검사와 합성 로그의 암호 미검출을 확인했습니다. |
| 이전 상태 호환 | 공개 1.1.4 서버 및 런처에서 릴리스 자산을 반영했습니다. 기존 슬롯이 있으면 수동 EXE 교체를 거부하는 검사를 유지했습니다. |
| 시험 변경 | 선택적 주석 삭제문을 확인하던 assertion을 성공 후 삭제와 실패 경로 표시 확인으로 바꿨습니다. Windows PowerShell 5.1에서 파일 잠금 경고 및 실제 삭제 확인을 추가했습니다. 적용·서명·경로 판정은 유지했습니다. |

## 로컬 Release 파일

로컬 빌드는 `scripts/build-company-release.ps1 -Version 1.1.5 -OutputDirectory <새 출력 폴더> -WslDistribution Ubuntu`를 사용했습니다. 지난 배포 준비물과 같은 비서명 분류입니다. Docker는 별도의 합성 서버 키로 배포 서명을 검증했습니다.

| 파일 | 크기(바이트) | SHA-256 |
|---|---:|---|
| `BUILD-INFO.json` | 231 | `240738c97195efde435fb160126bf54b792e83ef0da6d48533f9debf366b50fc` |
| `launcher-linux-x64.zip` | 37970602 | `1ba349771f18b82a79190235b201eaa8f25c71619389285df27de45bc8a139c8` |
| `launcher-linux-x64.zip.sha256` | 89 | `838251ced2e8444bb8cc99a04bea9c1764d66d0de37cdebd7f270f59a23891f9` |
| `launcher-win-x64-developer.zip` | 40472844 | `c0fbbfb9cf482b44d934ef508a5d6174077fafeaf5aab19981dd3e71f3541302` |
| `launcher-win-x64-developer.zip.sha256` | 97 | `1bb140b97d9a9749ef4eca9bb79d8d0f6f06f5f45cea637f7c24948719ec1b21` |
| `launcher-win-x64.zip` | 40473001 | `8ebdacdd2e8fe2a3a317d7f05b2009cb63d529d0dde5bcb06ed22eaadcde2ce9` |
| `launcher-win-x64.zip.sha256` | 87 | `71cced09f5c0fe5d3857d0f278524de1b255fdf754cbf1bc79cfc967667d2eaf` |
| `prepare-launcher-folder.ps1` | 24424 | `33e0e1b03686a7ef38323a36ac95d7061dc22553222978db0b3713f4bd0f15a6` |
| `SHA256SUMS.txt` | 1459 | `bd5e1099892d7840886c7a2bb15cc9002f785bd111f9ce79d1eca83e5a9bfe33` |
| `ue-dt-launcher-1.1.5-linux-x64.release.json` | 592 | `95b5b355e45348f7681b7246f837ca0f92652423053a7a797c7220c983a3a8d5` |
| `ue-dt-launcher-1.1.5-linux-x64.zip` | 76545101 | `fd26d7fbe3da7cb8b63159659f6f4ac229934a34797403281121f9ef0e32bb29` |
| `ue-dt-launcher-1.1.5-windows-x64.release.json` | 626 | `cf18a0c7543e53dd219f7049a9283ae784579af317955d39962f1457cdd6221c` |
| `ue-dt-launcher-1.1.5-windows-x64.zip` | 80932963 | `f4f77eee08d405663397fede56bd9912dbedfcb315c38802d1a8e7390980131a` |
| `ue-dt-launcher-1.1.5.spdx.json` | 49092 | `03ff0483794d793cc72f62a7b0eb60b2618a7259a3fc4c36f5d09d57c66eab76` |
| `ue-dt-server-rhel84.tar.gz` | 89627247 | `6441ba6335a567481001924153acd7b8b110e250987f127aa8f36262ecde64d8` |
| `ue-dt-server-rhel84.tar.gz.sha256` | 93 | `20b10910affeda0ee5d884b9813879c442509d1724e321dd57a60a69ecc48628` |

## 검토를 기다리는 항목과 정리 대상

- 관리자 Windows 준비 블록은 보호 작업 폴더 정리를 반영한 파일로 저장했고 SHA-256을 관리자에게 제출했습니다. 기존 공개 ZIP에서 추출한 준비 스크립트와 최종 후보의 준비 스크립트 SHA-256이 같습니다.
- Windows 보안 소프트웨어가 Orca 컴퓨터 사용 런타임을 차단해 GUI 입력을 멈췄습니다. 실제 표준 계정 조작은 승인된 관리자 경유로 요청했습니다.
- Rocky 8.4 로그를 비공개로 복사한 후 이번 컨테이너 `uedt-r74-final`(쓰기 계층 6,270,782,842바이트)과 이미지 `uedt-dt-setup-test:r74-final`(350,381,483바이트)을 제거했습니다.

| 남긴 경로 | 크기(바이트) | 용도 |
|---|---:|---|
| `%TEMP%/uedt-r74-preflight` | 5,182,320,069 | 합성 작업·빌드·로그와 Windows 루프백 서버. 리허설 종료 뒤 정리 대상. |
| 비공개 결과 폴더 `release-assets-fef25c7` | 366,098,548 | 게시 승인에 사용할 검증 자산. |
| 비공개 결과 폴더 `release-assets-e726354`, `release-assets-bcf70c3` | 366,098,341 + 366,095,516 | 최초·중간 후보와 관리자 시험의 재현 입력. |
| 비공개 결과 폴더 `evidence` | 4,472,329 | Windows 및 Rocky 원시 로그, 단위 시험 결과, 재현 도구. |
