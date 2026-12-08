# R8-4 · 1.1.6 회사 반영 준비

2026-12-08 · 기준 `origin/main` `061d011abd443e3f6e9348cfff5cc60f806e9068` · company-pilot pre-release · 태그 후보 `company-pilot-20261208-1.1.6`.

## 게이트

| 확인 | 상태 | 근거 |
|---|---|---|
| Release 게시 빌드 | PASS | Windows x64, .NET 8.0.428와 WSL Ubuntu. 깨끗한 기준 SHA에서 `scripts/build-company-release.ps1 -Version 1.1.6 -Tag company-pilot-20261208-1.1.6 -OutputDirectory <신규 폴더> -WslDistribution Ubuntu`. 게시 빌드 로그의 경고 0. `BUILD-INFO.json`은 `UNSIGNED-DEVELOPMENT`, 서버 ELF 33개·GLIBC 최댓값 2.17. |
| 자산 무결성 | PASS | 빌드가 `SHA256SUMS.txt`의 16개 해시와 SPDX 2.2를 검증했습니다. 공개 자산 17개에 비공개 가이드·값 파일이 없습니다. |
| 문서·붙여넣기 검사 | PASS | `python tools/check-documentation.py`, `python tools/test-markdown-anchors.py`, `python tools/test-company-rollout-guide.py`, `python tools/test-ci-text.py`, `git diff --check`. |
| Windows 전체 빌드·시험 | PASS | `.NET 8.0.428`로 기준 SHA에서 `dotnet restore UeDtLauncher.sln` → `dotnet build UeDtLauncher.sln -c Release --no-restore` 경고·오류 0 → `dotnet test UeDtLauncher.sln -c Release --no-build`. 첫 실행 2,373 통과·3 실패·0 스킵(6분 48초), PowerShell 7 미탐색으로 `nativeCode=3`. 기존 PowerShell 7 경로를 `UE_DT_TEST_POWERSHELL7`로 지정해 동일 전체 명령을 재실행했고 2,376 통과·0 실패·0 스킵(6분 53초). 로그 `full-windows*.log` 및 TRX 2개. |
| 동일 SHA의 PR CI Windows·Ubuntu | 진행 중 | [PR #130](https://github.com/YonghoKwon/UE-DT-LAUNCHER/pull/130) 검증은 이 PR의 head와 대조합니다. |
| 회사 운영 인수 | 미실행 | 승인 범위는 합성 리허설과 자산 준비입니다. |

## 리허설

| 대상 | 상태 | 실행과 근거 |
|---|---|---|
| 서버 Rocky 8.4 | PASS | 네트워크 격리 Docker, 비root UID 301, XFS, `/tmp` noexec, 실제 사용자 systemd 서비스와 nginx. 1.1.5에서 1.1.6으로 전환했습니다. 가이드의 준비·`preflight`·`apply`·`verify` 블록을 대화형 Bash PTY에 붙여 넣었습니다. 단계별 새 셸은 값 파일만 참조했고 키 암호 입력은 터미널 프롬프트에서 수행했습니다. 세 단계 모두 ✅와 로그를 출력했습니다. 근거 `docker-rehearsal-resume.log`, `rocky-evidence/`. |
| Linux portable | PASS | 같은 Rocky 서버에서 서명된 1.1.6으로 전환했습니다. `/root`에서 `su`를 호출하면 홈에서 실행하라는 안내와 `FAIL stage=account rc=1 log=-`, `su -`에서는 `OK active=1.1.6 doctor=ok`와 로그가 나왔습니다. 비sticky 공유 상위 경로는 `--allow-shared-dir`를 줘도 `FAIL stage=launcher rc=1 log=-`였습니다. 서명된 합성 앱 종료 0·42는 `run`의 종료 1과 실패로 판정했습니다. 근거 `docker-linux-login.log`, `docker-rehearsal-resume.log`, `rocky-evidence/`. |
| Windows PC2 형태 | PASS | Windows x64, Windows PowerShell 5.1.26100.9818, 표준 계정 `uedt-std`. 드라이브 최상위 상속 ACL과 승인 ZIP의 관리자 준비 로그를 확인했습니다. 사용자가 등록 바로가기와 트레이에서 새 버전을 준비하고 완전 종료 후 같은 바로가기를 열었습니다. 기록은 `pending=1.1.6 → active=1.1.6`, 대기·시험 슬롯 없음, 기본 1.1.5 EXE 해시 동일입니다. 사용자가 가이드 형식의 `uedt-update.ps1` 한 줄을 붙여넣어 `OK active=1.1.6 doctor=ok log=…`를 받았습니다. 근거 `windows-evidence/interactive-transcript.retry.txt`, `standard-steps.log`, `slot-evidence.json`, 관리자 로그 2개. 상세 `verify.log`는 실행 계정의 보호 경로에 있습니다. |
| Windows 직접 교체·복원 | PASS | 격리 로컬 폴더, Windows PowerShell 5.1의 실제 대화형 콘솔에 생성 가이드의 값·헬퍼·교체·복원 블록을 붙여 넣었습니다. 승인 1.1.6 ZIP으로 교체한 뒤 복원했고 기존 1.1.5 EXE 바이트가 일치했습니다. 이 시험은 PC2 자동 슬롯과 별개입니다. 근거 `windows-recovery-paste.log`, `windows-recovery-paste-result.log`. |

보존한 실패 및 재시도는 비공개 `docker-rehearsal*.log`를 확인합니다. 첫 Docker 이미지에서 logind가 마스킹되어 있었고, 해제 후 첫 nginx reload 직후의 사전 확인이 HTTP 404를 반환했습니다. fixture에서 새 vhost가 수신된 것을 확인하고 짧게 대기한 다음 실제 `dt-setup verify`가 통과했습니다. 기본 SDK 경로에는 8.0.428이 없어 빌드 첫 시도가 실패했고, 이미 설치한 격리 SDK로 재실행했습니다.

합성 1.1.5 준비에서 독립 수동 `ingest`가 watch와 경합해 `storage-failed`가 발생했습니다. FTP 입구와 정식 `release intake-ftp`로 준비했습니다. 사용자 로컬 데이터 디렉터리와 직전 승인 번들 폴더의 0700 권한을 맞춘 뒤 같은 저장소·서비스에서 단계를 재실행했습니다. Linux 로그인 PTY의 프롬프트 동기화 실패는 보존하고, root에서 두 `su` 명령으로 가이드의 같은 한 줄과 실제 cwd·종료 코드를 대조했습니다.

Windows 첫 관리자 준비는 시험 계정을 증거 폴더 소유자로 지정하다가 실패했습니다. 기본 소유자를 유지하고 시험 계정 ACL을 부여하도록 수정한 뒤 관리자가 두 단계를 완료했습니다. 관리자 블록의 실패 가드는 PowerShell 5.1 대화형 붙여넣기와 `iex`에서 한 줄씩 표시됐습니다. 첫 표준 계정 메뉴에서는 사전에 만든 FTP 폴더 때문에 권위 저장소가 빈 루트 초기화를 거부했습니다. 당시 로그가 남은 폴더를 보존하고, 빈 저장소부터 초기화하는 새 합성 폴더로 재실행했습니다. 네이티브 출력과 메뉴 로그를 UTF-8로 맞췄습니다. 직접 교체 시험 첫 시도는 PowerShell 초기 프롬프트 인식에서 중단됐으며, 시험 프롬프트 보정 후 같은 가이드를 붙여 넣어 교체·복원을 확인했습니다.

## 비공개 가이드와 확인이 필요한 입력

`site-values.json`은 저장소 밖 보호된 파일로 준비했습니다. 기준 자산과 함께 만들었던 비공개 가이드 실행 보류본은 최종 빌드의 정식 회사 가이드로 갱신합니다. PC1·PC2의 기본 EXE 절대 경로는 기존 승인 자료의 고정값을 사용합니다. 선택 입력은 생략하거나 빈 문자열로 두면 현장에서 서버 직전 설정과 Windows 등록 바로가기를 탐색합니다.

선택 필드는 `server.previousConfig`, `windows.account`, `windows.config`, `windowsPc2.account`, `windowsPc2.config`입니다. Windows 계정은 직접 지정할 경우 컴퓨터/도메인을 포함합니다.

### 확인할 운영 입력

| JSON 필드 | 어느 장비의 어떤 값인지 | 확인 명령과 대응하는 출력 |
|---|---|---|
| `server.previousConfig` | 서버에 현재 활성화된 1.1.5 게시본의 승인된 `company-dt-setup.conf` 절대 경로 | 서버 운영 계정으로 **서버 확인** 블록을 실행해 `server.previousConfig=` 뒤의 경로를 읽습니다. 후보 옆 `SHA256SUMS`의 해시가 활성 게시본과 일치해야 합니다. |
| `windows.account` | PC1 등록 바로가기를 실제 실행하는 `컴퓨터 또는 도메인\사용자` | PC1에서 등록 사용자로 **Windows 확인** 블록을 실행해 `account=` 뒤의 값을 읽습니다. |
| `windows.launcher` | PC1 기본 일반용 `UeDtLauncher.exe`의 승인 절대 경로. 고정 필수값 | PC1의 `launcher=` 출력과 기존 승인 경로를 대조합니다. |
| `windows.config` | PC1 등록 바로가기의 `--config`가 가리키는 설정 JSON 절대 경로 | PC1의 `config=` 출력 |
| `windowsPc2.account` | PC2 등록 바로가기를 실제 실행하는 `컴퓨터 또는 도메인\사용자` | PC2에서 등록 사용자로 **Windows 확인** 블록을 실행해 `account=` 뒤의 값을 읽습니다. |
| `windowsPc2.launcher` | PC2 기본 일반용 `UeDtLauncher.exe`의 승인 절대 경로. 고정 필수값 | PC2의 `launcher=` 출력과 기존 승인 경로를 대조합니다. |
| `windowsPc2.config` | PC2 등록 바로가기의 `--config`가 가리키는 설정 JSON 절대 경로 | PC2의 `config=` 출력 |

**서버 확인.** 운영 계정으로 로그인한 Bash에서 실행합니다. 출력이 0개 또는 2개 이상이면 마지막 승인 번들·설정 기록을 확인하고 정확한 이전 설정을 승인 담당자에게 확인하세요.

```bash
(
  set -euo pipefail
  active=$(readlink -f -- /dt/publish/dt-current)
  test -d "$active"
  shopt -s nullglob
  for conf in "$HOME"/uedt-bundle/release-*/ue-dt-server-rhel84/company-dt-setup.conf; do
    manifest="${conf%/*}/SHA256SUMS"
    if [[ -f "$conf" && ! -L "$conf" && -f "$manifest" && ! -L "$manifest" ]]; then
      checksum=$(sha256sum < "$manifest")
      if [[ "$active" == "/dt/publish/dt-versions/release-${checksum%% *}" ]]; then
        printf 'server.previousConfig=%s\n' "$conf"
      fi
    fi
  done
)
```

**Windows 확인.** 해당 PC의 등록 사용자로 Windows PowerShell 5.1을 엽니다. 현재 사용하는 등록 바로가기의 전체 `.lnk` 경로를 `$Shortcut`에 넣습니다. 명령은 설정의 파일 경로만 읽습니다. `--config`가 누락되거나 파일이 열리지 않으면 실제 등록 바로가기와 설정 파일을 담당자에게 확인하세요.

```powershell
$Shortcut = 'C:\Example\DT Launcher.lnk'
$LinkFile = Get-Item -LiteralPath $Shortcut -ErrorAction Stop
if ($LinkFile.Extension -ine '.lnk') { throw '등록한 .lnk 파일을 지정하세요.' }
$Link = (New-Object -ComObject WScript.Shell).CreateShortcut($LinkFile.FullName)
$Launcher = Get-Item -LiteralPath $Link.TargetPath -ErrorAction Stop
if ($Launcher.Name -ine 'UeDtLauncher.exe') { throw '일반용 기본 EXE의 바로가기를 확인하세요.' }
$ArgsFound = [regex]::Matches($Link.Arguments, '(?:^|\s)--config(?:\s+|=)(?:"([^"]+)"|(\S+))')
if ($ArgsFound.Count -ne 1) { throw '바로가기의 --config 값을 하나 확인하세요.' }
$Config = if ($ArgsFound[0].Groups[1].Success) { $ArgsFound[0].Groups[1].Value } else { $ArgsFound[0].Groups[2].Value }
if ($Config -notmatch '^[A-Za-z]:[\\/]') { throw '등록 설정의 로컬 절대 경로를 확인하세요.' }
$ConfigFile = Get-Item -LiteralPath $Config -ErrorAction Stop
if ($ConfigFile.PSIsContainer) { throw '설정 JSON 파일을 지정하세요.' }
"account=$([Security.Principal.WindowsIdentity]::GetCurrent().Name)"
"launcher=$($Launcher.FullName)"
"config=$($ConfigFile.FullName)"
```

출력은 비공개 `site-values.json`에만 옮깁니다. Windows 경로의 `\`는 JSON의 `\\`로 기록합니다.

## 공개 범위 점검과 정리 대상

- `git diff --cached --name-only -z`로 staged 공개 파일을 열거하고 비공개 `audit-public.py`로 운영 계정·호스트·IP·고정 장비 경로를 값 파일과 직전 가이드에서 대조했습니다. 문서·도구 변경 파일 12개, 검사 값 12개, 일치 0개입니다. 공개 자료 안에는 합성 운영 입력만 둡니다.
- 자체 검토는 경로와 링크, 권한 및 비밀 분리, Bash·PowerShell 인용, 후속 실행의 종료 코드, 기존 설정 보존, 실패 시 백업이 남는 직접 교체·복원을 확인했습니다. 그중 Windows 직접 실행 증거는 리허설 판정을 따릅니다.
- 비공개 결과 폴더는 약 2.37 GB, 그중 기준 공개 자산 `release-assets-061d011`은 366,254,162바이트입니다. Windows 공용 문서의 합성 입력 폴더 `uedt-r84-fixture`는 약 657 MB입니다. `rocky-evidence`와 리허설 로그는 승인 기록 보관 대상을 확인할 때까지 유지합니다.
- Windows의 `uedt-r84-pc2`, `uedt-r84-proof`, 대화형 교체·복원용 임시 폴더, 시험용 루프백 서버 PID 95220과 해당 등록 런처를 정리 대상에 포함합니다. Windows 레인은 시험 종료 후 반환했습니다.
- 종료한 격리 Docker 이름과 쓰기 계층 용량은 `uedt-r84-rocky`(853 kB), `uedt-r84-rocky84`(9.91 GB), `uedt-r84-rocky84-retry`(5.78 GB), `uedt-r84-rocky84-final`(5.61 GB), `uedt-r84-rocky84-ftp`(6.88 GB)입니다. 성공 fixture의 XFS `/dt` 사용량은 2,265,747,456바이트였습니다.

## 리뷰 수정과 회귀 검증

| 지적 | 수정과 확인 |
|---|---|
| Linux ZIP 명령 경로 | Linux 가이드에서 홈의 압축 해제 폴더를 지정합니다. README·docs·템플릿·도구 문서에서 경로 없는 `uedt-update --…` 실행 예시 0건을 확인했습니다. |
| Windows 한 대 구성 | `windowsPc2`가 있을 때만 `transfer.windowsPc2Zip`을 검사합니다. PC1만 있는 생성과 PC1·PC2 각각의 ZIP 누락 오류를 시험했습니다. |
| Windows 직접 교체 값 | 회사용 블록의 각 기본 EXE와 ZIP 경로를 장비 값에서 가져오고, 검증된 일반용 ZIP의 SHA-256을 씁니다. 빈 값은 필드명 오류로 중단합니다. 공개용에서는 입력 자리 표시를 유지합니다. |

가이드 생성 회귀를 Windows Python과 WSL의 Linux 경로에서 통과했습니다. Windows Git 작업 트리를 WSL에서 직접 사용한 첫 시도는 `.git`이 Windows 절대 경로를 참조하여 후보 태그 확인에서 중단했습니다. 같은 변경 파일을 Linux 임시 작업 폴더에서 실행했습니다. 기준 자산과 비공개 입력을 대조해 PC1·PC2 ZIP 경로와 실제 ZIP 해시가 직접 교체 블록에 들어갔고, 알려진 PC2 기본 EXE 경로가 탐색 조건으로 유지됐음을 확인했습니다.

### 선택 입력의 현장 탐색

- 서버는 기존의 매니페스트·활성 게시본 비교를 `--site-values`에서도 사용합니다. 0개와 여러 개는 단일 실패 결과 및 단계 로그로 확인하고, 진행 기록에 저장한 경로·해시는 재개에서도 검증합니다.
- Windows는 장비의 고정 기본 EXE를 가리키는 등록 바로가기에서 서로 다른 설정이 하나일 때 진행합니다. 사용자와 설정 소유자를 대조하고 기존 `uedt-update.ps1`에 넘깁니다. 직접 교체는 현재 가이드의 고정 경로로 다시 탐색하고 교체 직전에 계정과 설정 소유권을 검사합니다.
- 회귀 시험은 고정·선택 입력의 생성, 고정 EXE 누락 오류, 서버와 Windows의 0·1·여러 후보, 앱 실행 바로가기와 등록 바로가기의 공존, 다른 EXE를 사용하는 등록, 인수 없는 바로가기, 이전 콘솔 값 배제, 공개 가이드 자리 표시와 대화형 붙여넣기 검사를 확인합니다.
- 바로가기 인수 판정은 승인 ZIP의 런처가 `StartsGui`, `GuiArgs`, GUI 시작 설정 해석을 사용해 조회합니다. Windows `gui` 단독은 EXE 옆 기본 설정을 선택하며 `shortcut-gui --config=…`는 후보에 넣지 않습니다. 설정 경로 조회 중 앱을 실행하지 않습니다. PowerShell 교체 시험의 기대 경로와 실제 설정 변수는 서로 다른 이름을 사용합니다. 검토 수정본 Release 빌드는 경고·오류 0이며 Windows의 GUI 인수 시험 14개를 통과했습니다. PowerShell 5.1에서 실제 빌드 EXE를 호출해 기본 GUI, 비GUI 판정, 한글 설정 경로 응답도 확인했습니다.
- GitHub Windows의 합성 바로가기 시험은 `7a8b0ce`에서 등록 하나를 확인하지 못했습니다. 같은 시험이 로컬에서는 통과했습니다. 테스트용 바로가기의 평문 EXE 자리 표시를 실제 Windows PE 파일의 격리 사본으로 바꾸고, CI에서 실패 시 탐색 로그를 보존하도록 보완했습니다. 제품 판정과 시험 기대값은 유지했습니다.

## 릴리스 자산

비공개 작업 결과 폴더 아래 `release-assets-061d011`. 기준 SHA의 자산에는 그 SHA의 공개 가이드가 들어 있습니다. 이 변경의 최종 SHA 자산은 병합 후 깨끗한 소스에서 다시 만듭니다. 별도 `RELEASE-NOTES-1.1.6.md`는 게시할 제목과 본문 초안입니다.

| 파일 | 바이트 | SHA-256 |
|---|---:|---|
| `BUILD-INFO.json` | 231 | `f81f88927ee29d153967f9e2c936a11eb9ad4a8dd82ed61d5b91f86652e0819a` |
| `launcher-linux-x64.zip` | 38011079 | `afbf33169885dbc1644316f7e8728e28f47338a957b5c1b734e260558e0ea608` |
| `launcher-linux-x64.zip.sha256` | 89 | `40698bf893bcbec5dd9c7c609254e73fcd6a764ae73456c3d15f66a5e0643937` |
| `launcher-win-x64.zip` | 40492069 | `610faf16c3c4461fc50a4f74292ea923ae8bc66c67e972b1dad3ee1c9d449ac2` |
| `launcher-win-x64.zip.sha256` | 87 | `4e8e4a1e116aabf61428d20b05dbfa2e433bf437c8c9efa9d88b6e18614fb4a0` |
| `launcher-win-x64-developer.zip` | 40490287 | `e822dae5f9cce8ef092c880f9d521d2636c97b4eaaf9ea9b21fce15759ff652d` |
| `launcher-win-x64-developer.zip.sha256` | 97 | `946a13bee847c524cfe22c7609a563bb166f359a46414ae97a5b1413edcefdbb` |
| `prepare-launcher-folder.ps1` | 24424 | `33e0e1b03686a7ef38323a36ac95d7061dc22553222978db0b3713f4bd0f15a6` |
| `SHA256SUMS.txt` | 1547 | `bab95bec07f54e9576df0086f796c1e6213b1c04db0c3813b4a0402a4e8a05a4` |
| `ue-dt-launcher-1.1.6.spdx.json` | 49092 | `d5e10e4928d799da0870e9d2d808fb055d5c78e8f659ccb1cc409db882fb3ef0` |
| `ue-dt-launcher-1.1.6-linux-x64.release.json` | 592 | `996ad0224300a4a0a4e42824c4eb57dd35ef56e2b8afe5558d7527c2fc0fd76d` |
| `ue-dt-launcher-1.1.6-linux-x64.zip` | 76563769 | `86da8a0ceb58096990dd1ae9dd71107ca3c13168e8f1ee2212699e3d8685250b` |
| `ue-dt-launcher-1.1.6-windows-x64.release.json` | 626 | `f0369849a958b8f37806da9315ed2d74fb9a064d97896e1b907d4545b232a34f` |
| `ue-dt-launcher-1.1.6-windows-x64.zip` | 80967731 | `95aefc21b0e376a9196632f09c51fdd4bdbf1fbae6ae060232edb563d1511b22` |
| `ue-dt-server-rhel84.tar.gz` | 89640248 | `2c378b6e51a2a4e653c1541af95a65d3dab8b9562a25a4da87c5ecad767be09d` |
| `ue-dt-server-rhel84.tar.gz.sha256` | 93 | `6ca04ec188dd67eb97685fd46d468db7d4a67da581ee2c4dac3565a6706059be` |
| `UPDATE-GUIDE-1.1.6.md` | 12101 | `24e6c9fa1b2f05422c705b125e73743c8a702f4e5accb88569547980aed7ec7c` |
