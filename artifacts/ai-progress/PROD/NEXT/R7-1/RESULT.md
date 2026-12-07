# R7-1 Windows 런처 업데이트 폴더 권한

- 작업일 2026-12-07. 실기 시작 기준은 `e717499f3c89a126d08a575ae3e33f4bacc3c022`였다. PR #124 머지 뒤 `afaa58ebea834f0a11526b75599db5d1919eb645`에, PR #123 머지 뒤 `origin/main` `5f12d70875491b33a18980b56387c0331e89544b`에 각각 충돌 없이 리베이스했다.
- [PR #125](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/125). Astra가 검토한 `263fb7f` 이후 사용자 결정에 따라 관리자 조치 안내 방식으로 변경했다. 아래의 초기 실기 GUI는 `7a51279ee1589b8ea8ee5a85c3036ab013d6edd2`에서 게시했다.
- Windows 시험은 이 PC의 NTFS와 격리된 로컬 합성 배포를 사용한다. 회사 서버, 설치, 릴리스에는 변경을 적용하지 않았다.

## 구현과 기존 동작

| 항목 | 동작 |
|---|---|
| 쓰기 판정 | CREATOR OWNER는 현재 개체에 권한을 부여하는 주체가 아니므로 제외한다. 실제 하위 ACL에 치환된 SID의 권한은 계속 검사한다. 상속 전용 ACE는 현재 폴더에 유효하지 않지만 다른 계정의 쓰기가 파일·폴더에 전달될 수 있으면 차단한다. 상속 대상 플래그가 없는 상속 전용 ACE는 건너뛴다. Users의 파일·폴더 만들기 0x2/0x4를 포함한다. |
| 진단 범위 | 루트, `launcher-versions`, `launcher-update-state`, `staging` 및 `staging/launcher`와 해당 업데이트 하위 폴더를 검사한다. 폴더·소유자·실행 계정·주체별 권한 마스크·상속 상태를 한 화면에 표시한다. |
| 조치 화면 | **관리자 조치 안내**에서 폴더·실행 계정과 필요한 권한을 보여 준다. 관리자 PowerShell에서 실행할 한 줄은 **명령 복사**로 복사하고, 진단과 설명은 **안내 텍스트 저장**으로 저장한다. 조치 뒤 **다시 확인**을 눌러 업데이트 상태를 갱신한다. |
| ACL 적용 | 대상별 기존 DACL을 읽고 상속을 끊는다. 신뢰 대상 외의 쓰기 권한만 걷어내고 기존 읽기·실행 권한을 유지한다. 실행 계정 Modify, Administrators·SYSTEM FullControl을 보장하고 기존 소유자를 보존한다. 새로운 준비 폴더는 Administrators 소유와 Users 읽기·실행으로 생성한다. |
| 호환성 | 기존 진단 JSON의 첫 차단 주체와 기존 상태 스키마를 읽는다. 파일과 폴더 경로가 충돌하는 경우 기존 슬롯 게시 단계에서 오류를 보고한다. 자체 업데이트용 서버 ZIP의 세 파일 계약은 유지한다. |

ACE 상속 및 권한의 범위는 [Windows ACE 상속 규칙](https://learn.microsoft.com/en-us/windows/win32/secauthz/ace-inheritance-rules)에 따른다.

## 상승 경계와 검토

- 쓰기 가능한 런처가 스크립트 바이트와 기대 해시를 함께 정하면 해시 검사가 독립적인 신뢰 기준이 되지 않는다. 사용자 결정으로 직접 상승과 런처 내장·저장 PS1을 제거했다. 신뢰 기준은 관리자가 Release에서 받아 SHA-256을 대조한 Windows ZIP이다. 같은 준비 PS1을 독립 Release 파일로도 내보내며, 파일과 ZIP은 Release의 `SHA256SUMS.txt`에서 대조할 수 있다.
- 관리자가 확인한 ZIP을 푼 폴더에서 관리자 Windows PowerShell을 열고 안내 명령을 직접 실행한다. 스크립트는 로컬 고정 NTFS 경로, 각 경로 구성 요소와 관리 범위의 재분석 지점, 파일 하드링크, 실행 계정 유형과 런처 제품 표시를 검사한다. 새 폴더, 기존 빈 폴더, 검증한 런처 실행 파일이 있는 기존 폴더를 허용한다. 런처가 들어 있지 않은 기존 비어 있지 않은 폴더는 변경 전에 거부한다.
- 각 대상 핸들에 `READ_CONTROL`과 `WRITE_DAC`을 포함한 필요한 접근만 요청한다. 디렉터리는 삭제 공유 없이 검사한다. 개별 핸들의 DACL에 `NtSetSecurityObject`를 사용해 자식에 암시적으로 전파하지 않는다. `staging`의 다른 분기, 루트의 설정·설치 데이터 및 경로 선조는 변경 범위 밖이다. [NtSetSecurityObject 계약](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/nf-ntifs-ntsetsecurityobject)
- 관리자의 명령 실행이 조치 시작이다. 별도의 승인 창을 기다리지 않으며 스크립트 시작부터 90초 기한을 검사한다. 기한이 지난 조치는 ACL을 적용하기 전에 중단하거나, 적용 중이었다면 변경한 DACL과 상속 메타데이터를 복원하고 핸들을 닫는다. 외부 프로세스의 기존 권한 핸들은 재발급되지 않는다. 강제 종료·OS 장애에는 여러 NTFS 개체의 원자적 복구를 보장할 수 없다.
- 비밀은 명령과 진단에 넣지 않는다. 진단의 폴더와 계정 표시 범위는 로컬 사용자가 요청한 ACL 정보다. 기존 Manifest 서명·해시, 슬롯 권위, 기기 키 저장 계약을 유지한다.
- 관리자 조치는 배포 입력을 인증하는 절차와 별개다. 기존 실행 파일과 신뢰 키·설정의 내용은 승인된 설치 자료와 대조해야 한다. 런처 설정에 지정한 외부 경로의 ACL은 그 경로의 관리 범위에 속한다.

## 공개 1.1.4에서 시작할 때

- 공개 `company-pilot-20261206-1.1.4`의 일반 Windows ZIP은 배포된 SHA-256과 일치했다. EXE SHA-256은 `773f5f5d41fafb13db6693de85518efcbfc4e3baa478056357c2489fb2d8b9bd`다.
- 1.1.4는 새 카탈로그를 받기 전에 현재 부트스트랩에서 ACL을 검사한다. CREATOR OWNER의 쓰기형 ACE, Users의 0x2/0x4 등 비신뢰 쓰기 ACE, 비신뢰 소유자, 현재 토큰의 만들기 권한 부족 및 링크에 의해 1.1.5 다운로드 전에 차단될 수 있다.
- 1.1.4 화면에는 새 조치 버튼이 없다. 차단되면 승인한 1.1.5 Windows ZIP의 준비 스크립트 또는 관리자가 검토한 조치로 기존 설치 폴더를 정리한 후 다시 실행한다. 1.1.5 UI는 1.1.5 프로세스가 먼저 실행 가능한 경우에 사용한다.

## 기존 시험 기대값 변경

| 시험 | 변경 |
|---|---|
| Windows 차단 주체와 상속 | 첫 주체·SID·소유자·실행 계정·상속 여부를 계속 검사한다. GUI 요약에서 직접 `icacls /remove:g` 예시를 요구하던 기대값을 모든 차단 상세, 비트 마스크, 저장 전후 상세 일치로 교체했다. |
| 관리자 조치 안내 | 기존 상승 대기·명령 시험을 검증된 Release PS1의 한 줄 안내와 실행 자산 미내장 검사로 교체했다. Windows 패키징 시험에서 런처 소스에 상승 진입점이 없고 독립 PS1이 해시 목록에 있는지 검사한다. |
| 나머지 | 슬롯 게시 파일 충돌과 기존 서명·경로·상태 시험은 원래 기대값을 유지한다. 합성 ACL의 CREATOR OWNER, Users 0x2/0x4, Everyone, 다중 폴더 및 junction 시험을 추가했다. |

## 검증 상태

- Astra 후속 수정은 Windows 집중 회귀 8개와 PowerShell 5.1 ACL·패키징 시험을 통과했다. 일반 파일에 막힌 업데이트 경로는 doctor에서 `protected-path`로 보고하며 실제 슬롯 게시 오류 단계는 유지했다. 기존 빈 폴더는 허용하고 기존 비어 있지 않은 비런처 폴더는 거부했다. 기한이 지난 조치에서 ACL이 바뀌지 않는지와 부분 실패 후 복원을 검증했다. 관리자 안내 방식은 기존 UAC 실기와 구분하며 새 GUI 실기로 합산하지 않았다.
- B안 제품 후보 `2c8504b6933a02041d85c3d41e8c61a25d3f9e41`의 [동일 SHA CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47739407625)는 Windows와 Ubuntu 모두 성공했다. 로컬의 실제 Windows CLI에서도 필수 경로 충돌을 종료 코드 1로 보고했으며 원래 파일과 업데이트 상태 영역을 변경하지 않았다. 두 Windows ZIP과 독립 준비 PS1을 같은 로컬 합성 Release 디렉터리에 만들고 `SHA256SUMS.txt`에 세 자산이 포함됨을 확인했다.
- 초기 Windows 관련 시험은 219개 통과 및 파일 충돌의 실패 단계 회귀 1건이었다. 정규 파일의 충돌은 기존 작업 진입점에서 보고하도록 수정했다.
- `0c0576f4d7b1202cc51ab8a42b6029738a1dd408`의 Windows .NET SDK 8.0.428 Release 빌드는 경고와 오류가 0개였다. Windows 전체 시험은 2,339개 통과, 실패·건너뜀 0개였다.
- 해당 전체 시험 이후 실제 NTFS DACL 적용에서 Windows가 동일하게 변환된 CREATOR OWNER ACE를 하나로 합쳤다. 원래 코드는 개수 차이로 재검사를 실패 처리했다. 후속 후보에서 중복을 적용 전에 정리했고, PS 5.1 회귀 시험에서 소유자와 Users 읽기·실행, 조치 범위 밖 staging 분기의 원래 ACL을 확인했다. 같은 후보에서 기존 Windows 패키징 시험 11개도 통과했다.
- 실기 후보 `7a51279`의 [CI 첫 실행](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47727914982)에서 Ubuntu는 성공했다. Windows는 전체 단위 시험을 통과한 뒤 게시본 자체 업데이트 검증에서 실패했다. 런처 업데이트 기록은 `ready`였고 온라인 doctor의 `catalog-online` 검사는 `integrity-failed`를 반환했다. Windows 재실행은 자체 업데이트 검증을 지난 뒤 별도의 게시본 headless 정비 `offline-maintenance / verify-source-storage-format`에서 종료 1로 실패했다. 두 실패를 보존했다.
- 후속 후보 `5effb61`의 [CI](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47732507745)에서 Ubuntu와 Windows 전체 단위 시험, 게시본 자체 업데이트 및 headless 정비를 통과했다. Windows 최종 패키징 단계에서 ACL 시험이 모든 폴더의 원래 소유자를 실행 계정이라고 가정해 실패했다. 제품의 핸들 기반 적용 후 소유자 검사는 이미 통과했다. 시험을 폴더별 원래 소유자와 비교하도록 고쳤다. 제품 소스는 이 수정에서 변경하지 않았다.
- 후속 소스에서 Windows Release 빌드 경고·오류 0, 취소·시간 초과 결과와 UAC 명령 길이의 xUnit 회귀 2개, 패키징 시험 11개를 확인했다. Windows PowerShell 5.1에서 작업 디렉터리를 사용 중인 프로세스와 공유 없는 상태 잠금 파일을 두고 실제 ACL 변경을 검증했다. 기존 소유자·Users 읽기/실행·범위 밖 ACL을 확인했고, 기한 만료에서 변경 미발생, 후속 핸들 오류에서 첫 DACL과 자동 상속 메타데이터 복원을 확인했다.
- 아래의 UAC 경로는 초기 실기 후 제거됐다. 당시 짧은 검증 명령 2,955자·56줄의 기한 만료 종료 3과 대상 미생성을 Windows PowerShell 5.1에서 확인했다.
- 실기 후보 `7a51279`의 일반 EXE SHA-256은 `1ea3d474e17d17bc55efa228452a42b14a0fa995d14eeb02b2255632569457fb`, 일반 ZIP은 `a1c849c05fbde69b26853551eed976476a4106442691fce92b951c64f8017321`이다. 개발자 EXE `21bf2150356b6ae6ea78dc33e00cce9ec0b88dad3ab8e1395bb20332b527037d`, 개발자 ZIP `8cadaa85edeac84418d5e4d28ad807208a182fee09e368a32ed22d5fcb414a1e`도 패키징에서 검증했다. 일반 ZIP의 평문 PS1 구문과 실패 종료 코드 1은 Windows PowerShell 5.1에서 확인했다.
- DPAPI 시험 자격 파일을 현재 계정으로 읽었다. Secondary Logon은 실행 중이었다. 중간 무결성 셸의 `Start-Process -Credential`는 `Access is denied`를 반환했다. 관리자용 제한 실행 예약 작업과 표준 계정 GUI 절차를 준비했다.
- 관리자 초기 준비에서 상속된 PC2 폴더 두 개와 표준 계정용 데이터를 만들었다. ZIP의 준비 스크립트도 새 폴더를 만들고 성공을 출력했다. 시험 준비 블록이 자식 프로세스의 성공 아이콘을 OEM 코드 페이지에서 읽으면서 `?`를 받아 중단됐다. 다음 관리자 블록은 준비 폴더의 ACL을 읽어 성공을 확인하고 1.1.4 파일을 배치했다. 준비 스크립트와 저장한 조치 PS1은 파일 실행 결과로 성공 0, 실패 1을 반환한다. 관리자 조치 GUI는 종료 코드와 일반 계정 재검사 결과를 사용한다.
- 제한 권한 예약 작업은 `0x41303`으로 실행되지 않았다. `LogonUserW` 직접 검사에서 대화형 로그인은 성공했고 일괄 로그인은 `1385`로 거부됐다. 실제 사용자 데스크톱의 관리자 셸에서 자격 파일과 사용자 프로필을 사용해 표준 계정 PowerShell을 열었다. 해당 프로세스가 일반 토큰을 확인하고 루프백 시험 공개 키를 생성했다. [작업 스케줄러 상태](https://learn.microsoft.com/windows/win32/taskschd/task-scheduler-error-and-success-constants), [Windows 1385 오류](https://learn.microsoft.com/windows/win32/debug/system-error-codes--1300-1699)
- 첫 루프백 시험 서버 준비는 권위 저장소를 초기화하기 전에 수신 폴더를 만들어 보안 검사에서 중단됐다. 새 합성 저장소를 먼저 초기화한 뒤 승인·승격했다. 기존 실패 저장소와 결과는 별도로 남겼다.
- 표준 계정의 공개 1.1.4 실행은 2026-12-07 10:29 KST에 PC2 형태의 D: 합성 폴더에서 `protected-path`를 기록했다. 기록의 첫 차단 SID는 CREATOR OWNER `S-1-3-0`였다. 해당 실행의 대기·활성·시험 슬롯은 없었다. 사용자는 트레이에서 Administrators 소유자, 표준 실행 계정, CREATOR OWNER, 끝이 잘린 조치 문구를 직접 확인했다.
- ZIP 스크립트로 준비한 새 D: 폴더에서 같은 표준 계정으로 공개 1.1.4 GUI를 열었다. 10:30 KST에 1.1.5 대기 슬롯을 확인했고, 사용자가 완전 종료하고 다시 열어 10:31 KST에 활성 1.1.5 및 시작 승인 기록, 활성 EXE SHA-256 `1ea3d474e17d17bc55efa228452a42b14a0fa995d14eeb02b2255632569457fb`를 확인했다.
- 다른 계정의 PowerShell 창에 붙여넣을 때 한 번 응답이 멎었다. 사용자가 표준 계정 창을 다시 열고 명령을 직접 입력해 위 GUI 시험을 완료했다.
- 차단됐던 PC2 형태 폴더에는 관리자가 최신 ZIP의 평문 PS1을 실행했다. 프로세스 종료 0과 기존 Administrators 소유자, 상속 차단 및 실행 계정 Modify를 확인했다. 같은 표준 계정으로 1.1.4 GUI를 다시 열어 1.1.5 대기 슬롯을 확인했고, 완전 종료 후 재실행을 거쳐 10:35 KST에 시작 승인 및 활성 1.1.5를 확인했다. 활성 EXE는 위 준비 폴더 검증과 같은 SHA-256이었다.
- 두 1.1.4 경로를 확인한 뒤에만 루프백 추천을 합성 1.1.6으로 바꿨다. 합성 ZIP SHA-256은 `4056bec11e062b4c39a5cf73a50d4ed388453c2dcc726fcbd3b0f771188bd8c5`이며 제품 소스는 실기 1.1.5와 같다.
- 표준 계정의 1.1.5에서 사용자가 관리자 버튼을 눌렀고 UAC는 Microsoft Windows 게시자의 Windows PowerShell 5.1을 표시했다. 자세히 보기에는 기존 495줄 명령 전체가 나타났다. 자세히 보기를 접은 후에도 원격 세션에 관리자 자격 입력 칸이 나타나지 않고 [아니요]만 보였다. 자격 공급자나 OS 정책의 원인은 확인하지 않았다. 사용자가 [아니요]를 누른 뒤 이전 후보에는 조치 파일 안내가 없었다. 후속 제품 동작에 취소·시간 초과 안내를 추가했다.
- 처음에는 버튼과 동일한 인라인 명령의 평문 사본을 관리자 PowerShell에서 직접 실행했다. 실행 중인 런처의 루트 경로를 `MAXIMUM_ALLOWED`로 열 때 공유 모드 3과 7에서 Win32 오류 32를 재현했다. 일반 읽기와 실행 파일 버전 조회는 성공했다. 조치 시작 전 오류가 발생했고 루트의 기존 Administrators 소유자와 상속 상태는 그대로였다.
- 핸들의 요청 권한을 줄인 추후 조치에서는 실행 중인 1.1.5를 유지한 채 관리자가 보호 사본 실행 경로로 조치했다. 10:53 KST에 1.1.6 준비, 완전 종료·재실행 후 10:54 KST에 시작 승인과 활성 1.1.6을 확인했다. 활성 EXE SHA-256은 `d0753fc4ffdb9906499109ef6affe923c8e3a83affe32fc91a803f9c988458d5`다. 이 결과는 로컬 합성 배포 및 관리자 직접 실행 증거다.

## 문서 반영 메모

- Windows 초기 준비에서 ZIP에 `prepare-launcher-folder.ps1`이 포함됨을 안내한다. 입력은 `-LauncherFolder <로컬 NTFS 전체 경로> -RunAsAccount <Windows 계정>`이다. 관리자 Windows PowerShell 5.1에서 준비 스크립트를 실행하며 한 줄로 결과를 확인한다.
- 현장 차단 재진단은 `.\UeDtLauncher.exe doctor --update-folder`를 사용한다. 수정은 화면의 관리자 조치나 관리자가 확인한 스크립트에서 수행한다. PowerShell 파이프 출력은 `--powershell`을 앞에 붙이고 `ForEach-Object { ConvertFrom-Json -InputObject $_ }`로 줄을 읽는다. 자동 판정에는 종료 코드와 조회 결과를 사용한다.
- 1.1.4는 새 버튼이 생기기 전 버전이다. 1.1.4의 기존 경로 차단과 조치 뒤의 저장·활성화를 각각 기록한다.
- 원격 세션의 표준 계정 UAC에서 관리자 입력 칸이 표시되지 않은 사례가 있었다. 최종 방식은 원격 여부와 관계없이 [관리자 조치 안내]에서 한 줄을 복사하거나 안내를 텍스트로 저장한다. 관리자는 Release에서 받은 ZIP의 SHA-256을 먼저 대조하고, ZIP을 푼 폴더의 관리자 PowerShell에서 표시된 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File '.\prepare-launcher-folder.ps1' -LauncherFolder <런처 폴더> -RunAsAccount <Windows 계정>` 명령을 실행한다. 명령의 실행 정책 설정은 그 PowerShell 프로세스에만 적용된다. 결과를 확인한 뒤 런처에서 [다시 확인]을 누른다.

## 정리 대상

- 합성 D: 시험 폴더 `uedt-r7-1-lab-3058` 271.0 MiB, `uedt-r7-1-pc2-3058` 270.8 MiB, `uedt-r7-1-button-3058` 270.8 MiB, `uedt-r7-1-prep-3058` 270.8 MiB, `uedt-r7-1-cancel-3058` 90.3 MiB. 마지막 폴더에는 후속 후보가 게시됐으며 GUI 재시험에는 사용하지 않았다.
- 사용자 로컬 Temp 아래 `uedt-r7-1-signed-loopback-3058` 합성 배포 저장소 및 `uedt-r7-1-publish-*` 게시본, 로컬 시험 계정과 시험용 등록 키를 후속 인수를 위해 보관했다.
