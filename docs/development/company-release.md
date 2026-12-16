# 회사 로컬 릴리스 빌드와 저장소 이관

> **이 PC에 맞게 바꿀 값**
>
> 회사 로컬 빌드는 회사 Git checkout, 대상 버전, 승인된 SDK·NuGet 원본·CA와 새 출력 폴더를 사용합니다. 소스 이관과 공개 릴리스 후보 작업에는 승인된 원본 SHA를 준비합니다. 공개 후보 조립용 WSL 배포판은 `wsl.exe --list --verbose`로 확인합니다.

회사 CI에서 실행할 수 없는 C# 빌드와 테스트는 개발자 PC에서 수행합니다. 빌드에서 확인한 소스 커밋과 산출물 SHA-256을 사내 기록에 남기세요.

## 회사 개발 PC에서 빌드와 가이드 만들기

회사 Windows x64 개발 PC에서 순서대로 진행합니다. 기본 경로는 WSL 없이 승인된 온라인 NuGet 원본을 사용합니다. Windows PowerShell 5.1, Python 3.10 이상 x64, Git for Windows와 `global.json`의 .NET SDK를 준비합니다. Python은 현재 사용자용으로 설치할 수 있고, Git은 PortableGit을 사용할 수 있습니다. 시스템 도구나 회사 신뢰 CA를 변경해야 하면 IT 관리자가 처리합니다.

| 순서 | 작업 | 확인 |
|---|---|---|
| 1. 승인 소스를 회사 저장소로 옮기기 | 최초 반입은 [승인 TAR 만들기](#승인-트리-준비와-확인)의 Windows 명령과 아래 공통 반입 점검을 확인한 뒤 [Windows에서 새 저장소에 커밋](#새-로컬-저장소에서-커밋)으로 이동합니다. WSL 압축 해제 단계는 건너뜁니다. 회사 저장소에서 승인한 내용을 새 작업 폴더에 체크아웃합니다. | `git status --short`가 비어 있고 `git rev-parse HEAD`가 사내 승인 기록과 일치합니다. |
| 2. 준비물 확인 | 회사 checkout의 최상위 폴더에서 `Check-Company-Build.cmd`를 더블클릭하거나 PowerShell에서 `.\Check-Company-Build.cmd`를 실행합니다. | 도구별 결과, `NuGet · 있음 · 온라인`과 마지막 줄 `빌드 가능`을 확인합니다. |
| 3. 소스 빌드 | 같은 폴더에서 `Build-Company.cmd`를 실행합니다. 표시된 버전을 확인하고 저장소 밖에 있는 새 출력 경로를 지정합니다. 저장한 회사 값이 있으면 재사용하고, 신규 Linux의 계정이나 설치 상위 폴더가 다르면 별도 항목에 입력합니다. | `회사 로컬 빌드 · <버전> · 서버 코드 ...`와 서버 번들 해시, 업로드 폴더, 회사용 가이드 경로가 표시됩니다. |
| 4. 산출물 확인 | 화면이 표시한 출력 폴더에서 `COMPANY-UPDATE-<버전>.md`, `SHA256SUMS.txt`, `server-upload\`, `install\`을 확인합니다. | 가이드와 아래 6개 파일이 같은 빌드에 속합니다. 신규 설치 파일은 `install\`에 있습니다. |
| 5. 패키징 서버 반영 | `server-upload\`의 6개를 패키징 서버 운영 계정의 `~/uedt-upload`에 올립니다. 같은 폴더에서 생성한 회사 가이드 1장의 코드로 반영합니다. | `✅ update 완료`와 로그 경로를 기록하고 가이드 3장·5장에서 등록 PC의 버전과 온라인 연결을 확인합니다. |

`server-upload\`에서 올릴 파일 6개입니다.

| 파일 | 쓰는 곳 |
|---|---|
| `ue-dt-server-rhel84.tar.gz` · `ue-dt-server-rhel84.tar.gz.sha256` | 서버 번들과 번들 해시 |
| `ue-dt-launcher-<버전>-linux-x64.zip` · `ue-dt-launcher-<버전>-linux-x64.release.json` | Linux 런처 권장판 |
| `ue-dt-launcher-<버전>-windows-x64.zip` · `ue-dt-launcher-<버전>-windows-x64.release.json` | Windows 런처 권장판 |

기본 버전은 [회사 로컬 버전](../../packaging/company-local-version.txt)에서 읽습니다. 준비물 확인은 NuGet 복원까지 수행합니다. 회사 값은 `%LOCALAPPDATA%\UE-DT-Launcher\CompanyRollout\site-values.json`에서 읽습니다. 비밀번호, 키 암호, 토큰은 입력하지 않습니다. 이후 신규 Linux의 별도 계정·경로를 바꾸려면 저장된 회사 값의 해당 칸을 수정하고 새 출력 폴더에 빌드합니다. 회사 가이드·파일은 승인된 사내 경로에 보관하고 한 번의 빌드에서 나온 묶음을 함께 사용합니다.

| 표시 내용 | 할 일 |
|---|---|
| `PowerShell`, `.NET SDK`, `Python` 또는 `Git`에 부족한 도구가 표시됨 | 해당 행의 안내대로 승인 도구를 준비합니다. SDK는 `global.json`과 같은 버전인지 확인하고 준비물 검사를 다시 실행합니다. |
| `ELF 검사` 실패 | 반입 원본의 고정 wheel과 SHA-256을 대조합니다. 파일이 빠졌거나 다르면 승인 소스를 다시 받습니다. |
| `NuGet` 또는 `SBOM` 복원 실패 | 승인 원본에 접속할 수 있는지, 누락 패키지와 인증·서명·신뢰 CA를 확인합니다. 연결이 없는 환경은 아래 오프라인 절차를 사용합니다. |
| 디스크 공간 부족 | 메시지에 표시된 드라이브와 임시 저장소의 여유 공간을 확인합니다. 쓰기 가능한 새 출력 폴더를 지정합니다. |
| `파일 사용 중` | 백신 검사가 끝난 뒤 편집기와 다른 빌드를 닫고 다시 실행합니다. |
| `권한 부족` | 회사 checkout과 빌드·출력 폴더의 읽기·쓰기 권한을 확인합니다. |
| `C# 컴파일 오류` | 표시된 상대 소스 경로, 줄 번호, 오류 코드를 승인 커밋과 대조합니다. |
| 서버의 `SHA-256이 다릅니다` | 해당 빌드의 가이드와 6개 파일을 다시 대조합니다. 공개 Release와 회사 로컬 빌드는 각자의 파일과 가이드를 사용합니다. |

### 인터넷이 없는 회사 PC 준비

인터넷이 되는 Windows PC에서 같은 소스와 승인 NuGet 원본으로 아래 명령을 한 번 실행합니다. 출력 폴더는 저장소 밖의 새 경로로 바꿉니다.

```powershell
.\Build-Company.cmd -PrepareOfflineBundle 'D:\DT\offline'
```

묶음의 `SHA256SUMS.txt` 해시를 승인된 경로에 기록합니다. 반입한 묶음에서 같은 파일을 `Get-FileHash`로 대조한 뒤 폴더 전체를 회사 PC의 `%LOCALAPPDATA%\UE-DT-Launcher\CompanyBuild\offline`에 둡니다. Python이나 Git이 없으면 묶음의 Python x64 설치 파일로 현재 사용자용 설치를 하거나 PortableGit을 사용자 폴더에 풀어 PATH에 넣습니다. SDK ZIP과 고정 SHA-256의 pyelftools wheel은 묶음에서 바로 사용합니다. [pyelftools 라이선스 고지](../../tools/licenses/PYELFTOOLS-NOTICE.txt)

```powershell
.\Check-Company-Build.cmd -OfflineBundle 'D:\DT\offline'
```

온라인 복원이 가능하면 `NuGet · 있음 · 온라인`, 연결할 수 없어 반입 폴더를 사용하면 `NuGet · 있음 · 오프라인`이 표시됩니다. 인터넷을 쓰지 않는 시험에는 `-OfflineOnly`를 붙입니다. 회사가 외부 NuGet 구성 파일을 제공하면 `-NuGetConfig`에 해당 경로를 지정하세요. 인증·인증서·서명 오류가 표시되면 승인 원본의 권한과 신뢰 CA를 확인합니다. 오프라인 묶음의 해시가 다르면 승인된 폴더를 다시 반입합니다.

## Windows 개발자 PC에서 공개 릴리스 후보 만들기

빌드 담당자는 승인된 커밋의 깨끗한 Windows x64 checkout, Windows Python 3와 `global.json`에 명시된 SDK를 사용합니다. 승인된 NuGet 원본에서 의존성과 win-x64·linux-x64 런타임 팩과 `Microsoft.Sbom.DotNetTool` 4.1.5를 복원할 수 있어야 합니다. WSL에서 Linux 게시본을 실행할 수 있어야 합니다. WSL Ubuntu x64에는 Python 3, Bash, GNU tar, sha256sum과 binutils의 readelf가 필요합니다.

빌드 담당자는 승인된 전체 SHA의 Windows·Ubuntu CI와 [기본 검증](build-test-release.md#기본-검증)을 확인합니다. 로컬 전체 시험은 조립용 checkout과 분리합니다. 아래 블록은 Windows PowerShell 7에서 저장소 루트를 기준으로 실행합니다.

WSL에 마운트되는 드라이브의 기존 상위 폴더 아래에 새 checkout과 새 후보 경로를 지정합니다. [장비 값](#장비-값이-포함된-가이드-만들기)을 별도로 준비하세요.

시험 담당자는 승인 SHA의 시험용 checkout에서 아래 블록을 실행하고 결과를 기록합니다. 시험이 실패하면 원인을 확인한 뒤 다음 조립 여부를 결정합니다.

```powershell
. {
    $env:UE_DT_TEST_POWERSHELL7 = Join-Path $PSHOME 'pwsh.exe'
    dotnet restore UeDtLauncher.sln
    if ($LASTEXITCODE -ne 0) { throw 'restore가 실패했습니다.' }
    dotnet build UeDtLauncher.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'build가 실패했습니다.' }
    dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'test가 실패했습니다.' }
}
```

빌드 담당자는 위 시험 결과를 확인하고 조립용 checkout에서 다음 블록으로 후보를 한 번 조립합니다.

```powershell
. {
    # 이 PC에 맞게 바꿀 값
    $approvedCommit = '<승인된-전체-SHA>'
    $version = '1.2.4'
    $tag = 'v1.2.4'
    $checkout = 'D:\DT\source-1.2.4-candidate-01'
    $candidate = 'D:\Private\release-1.2.4-candidate-01'
    $wslDistribution = 'Ubuntu'
    $siteValuesPath = ''

    if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'PowerShell 7에서 실행하세요.' }
    if ($approvedCommit -cnotmatch '^[a-f0-9]{40}$') { throw '승인된 전체 SHA를 입력하세요.' }
    if ((Test-Path -LiteralPath $checkout) -or (Test-Path -LiteralPath $candidate)) { throw '새 경로를 지정하세요.' }
    Get-Item -LiteralPath (Split-Path -Parent $candidate) -ErrorAction Stop | Out-Null
    git worktree add --detach $checkout $approvedCommit
    if ($LASTEXITCODE -ne 0) { throw '승인 커밋으로 checkout을 만들지 못했습니다.' }
    Push-Location -LiteralPath $checkout -ErrorAction Stop
    try {
        $commit = git rev-parse HEAD
        if ($LASTEXITCODE -ne 0 -or $commit -cne $approvedCommit) { throw '승인 커밋을 확인하세요.' }
        $dirty = git status --porcelain --ignored
        if ($LASTEXITCODE -ne 0 -or $dirty) { throw '새 checkout을 확인하세요.' }
        $sdk = dotnet --info
        if ($LASTEXITCODE -ne 0) { throw 'global.json과 SDK를 확인하세요.' }
        $python = python -c 'import sys,zlib; print(sys.version); print(zlib.ZLIB_RUNTIME_VERSION)'
        if ($LASTEXITCODE -ne 0) { throw 'Windows Python을 확인하세요.' }
        $gitVersion = git --version
        if ($LASTEXITCODE -ne 0) { throw 'Git을 확인하세요.' }
        $wsl = wsl.exe -d $wslDistribution --exec bash -ec 'cat /etc/os-release; uname -rm; bash --version; python3 -c "import sys,zlib; print(sys.version); print(zlib.ZLIB_RUNTIME_VERSION)"; readelf --version; tar --version; sha256sum --version'
        if ($LASTEXITCODE -ne 0) { throw 'WSL 배포판과 도구를 확인하세요.' }
        New-Item -ItemType Directory -Path $candidate -ErrorAction Stop | Out-Null
        @{
            recordedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
            sourceCommit = $commit
            windows = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
            architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
            powerShell = $PSVersionTable.PSVersion.ToString()
            git = $gitVersion
            dotnet = $sdk
            windowsPython = $python
            wslDistribution = $wslDistribution
            wslTools = $wsl
            sbomTool = 'Microsoft.Sbom.DotNetTool 4.1.5'
        } | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8NoBOM -LiteralPath (Join-Path $candidate 'environment.json') -ErrorAction Stop
        $company = @{}
        $recordArgs = @('--public-only')
        if ($siteValuesPath) {
            $company = @{
                SiteValuesPath = $siteValuesPath
                PrivateOutputDirectory = (Join-Path $candidate 'private')
            }
            $recordArgs = @()
        }
        .\scripts\build-company-release.ps1 -Version $version -Tag $tag -OutputDirectory (Join-Path $candidate 'public') -WslDistribution $wslDistribution @company
        $candidateSha256 = python tools/company-release-candidate.py record $candidate $version $approvedCommit @recordArgs
        if ($LASTEXITCODE -ne 0) { throw '후보 인벤토리를 만들지 못했습니다.' }
        $candidateSha256
    } finally {
        Pop-Location
    }
}
```

| 산출물 | 정상 결과 |
|---|---|
| `ue-dt-server-rhel84.tar.gz` | 서버와 CLI 다중 파일 게시본, 설치 도구, `ABI.txt`, 내부 `SHA256SUMS`. 번들 제작 중 GLIBC ≤ 2.28 및 내부 해시 검사 |
| `launcher-win-x64.zip` | 루트의 일반 `UeDtLauncher.exe`, `prepare-launcher-folder.ps1`, `uedt-update.ps1` |
| `launcher-win-x64-developer.zip` | 루트의 개발자 `UeDtLauncher.Developer.exe`, `prepare-launcher-folder.ps1` |
| `launcher-linux-x64.zip` | 일반 CLI 한 개를 담은 실행 모드 0755 tar.gz, 내부 해시, portable 설치기, 가이드 후속 실행 래퍼와 도구 해시, `uedt-update` |
| `ue-dt-launcher-<버전>-windows-x64.zip`, `ue-dt-launcher-<버전>-linux-x64.zip` | 양 에디션의 FTP 자체 업데이트 ZIP과 플랫폼별 `.release.json` |
| `ue-dt-launcher-<버전>.spdx.json` | 생성하고 검증한 SPDX 2.2 SBOM |
| `BUILD-INFO.json` | 숫자 버전, 소스 커밋, 실제 SDK, 서버 ABI 및 `unsigned` 분류 |
| `UPDATE-GUIDE-<버전>.md` | 공개 Release 자산. 태그, 대상 SHA, 산출물의 크기·해시와 장비 입력 위치 |
| `prepare-launcher-folder.ps1` | Windows 관리자가 승인 ZIP을 검증하고 공용 런처 폴더를 준비하는 독립 도구 |
| 각 아카이브의 `.sha256`, `SHA256SUMS.txt` | ASCII·LF와 상대 파일명. 통합 목록은 파일명순 |

오류가 나면 터미널에서 SDK·복원·WSL 마운트·ELF·내부 해시 가운데 실패한 단계를 확인하고 신규 출력 경로로 실행하세요. 릴리스 담당자는 비서명 묶음을 정식 서명 MSI/RPM과 별도 승인·전송 경로로 관리합니다. 정식 서명과 SBOM·패키지 검증은 [공식 릴리스 게이트](build-test-release.md#공식-릴리스-게이트)를 따릅니다.

회사용 portable의 빌드 버전은 `<버전>+<소스 SHA>`이며 비서명 분류는 `BUILD-INFO.json`에 기록합니다. 자체 업데이트는 인증된 `ue-dt-launcher` 권장판의 서명된 배포 메타데이터와 파일 해시를 확인합니다. 운영자가 다음 숫자 버전을 게시할 때는 [런처 업데이트 발행](../operations/release.md#런처-업데이트-발행)의 에디션별 입력과 검증 순서를 따릅니다.

### 장비 값이 포함된 가이드 만들기

1.2.3 이상은 실행 중인 서버에서 이전 버전을 확인합니다. 조립과 게시 명령에 `-PreviousServerVersion`이나 `-CompanyPreviousServerVersion`을 넣지 않습니다.

1. 승인된 공개 `UPDATE-GUIDE-<버전>.md`의 **회사 값** 열을 채웁니다. 표의 예시는 장비에 확인한 값으로 바꿉니다. 빈 칸은 이전에 저장한 값이 있을 때 재사용합니다. 비밀번호·키 암호·토큰은 입력하지 않습니다.
2. 가이드가 링크하는 해당 커밋의 `Convert-CompanyRollout.ps1`을 공개 가이드와 같은 폴더에 내려받습니다. 그 폴더에서 Windows PowerShell로 실행합니다.

```powershell
powershell -NoP -EP Bypass -File .\Convert-CompanyRollout.ps1 -Guide .\UPDATE-GUIDE-1.2.4.md
```

- **정상 결과** — `%LOCALAPPDATA%\UE-DT-Launcher\CompanyRollout`에 `COMPANY-UPDATE-1.2.4.md`와 다음 판에서 재사용할 `site-values.json`이 생성됩니다. 승인된 사내 위치에 보관합니다.
- **안 되면** — 파일명과 가이드 제목의 버전, 원본의 마지막 확인 줄과 표 입력을 대조합니다. 회사 값 열 외의 내용이 바뀌었다면 승인된 공개 원본에서 다시 시작합니다.

1.2.3 이상 `site-values.json`은 중첩 섹션이나 `schemaVersion`이 없는 평면 JSON입니다. 일반 Windows PC는 로그인한 실제 사용자의 기본 경로를 씁니다. 공용 PC를 쓰면 해당 작업의 계정과 폴더 한 쌍을 지정합니다. 공용 PC를 쓰지 않는 경우에도 해당 두 항목에 양식의 예시 값을 채웁니다.

같은 사용자·버전에서 `-Guide`로 변환할 때 출력 위치는 고정됩니다. 빈 칸은 마지막으로 저장한 값으로 채워지며 변환을 승인하면 가이드와 `site-values.json`이 교체됩니다. 여러 공용 PC를 준비할 때는 아래 순서를 따릅니다.

1. 이번 PC의 **공용 PC 계정**과 **공용 PC 폴더**를 공개 가이드의 두 칸에 모두 명시적으로 넣고 변환합니다.
2. 변환 직후 회사용 가이드와 `site-values.json`을 승인된 사내 보관 위치의 해당 배치 폴더로 함께 복사합니다.
3. 복사본의 계정과 폴더를 확인하고 나서 다음 PC의 두 값을 명시적으로 바꿔 변환합니다.

```json
{
  "서버 계정": "sample-ops",
  "Linux 계정": "sample-client",
  "Linux 런처 폴더": "/home/sample-client/uedt-launcher",
  "Linux 설정 파일": "/home/sample-client/config/pc.json",
  "Linux 새 PC 이름": "sample-client-02",
  "서버 주소": "192.0.2.55",
  "서버 포트": "80",
  "서명 키 이름": "sample-release",
  "공용 PC 계정": "DEMO\\sample-user",
  "공용 PC 폴더": "D:\\DT Launcher"
}
```

개발자 PC에서 공개본과 회사용 문서를 함께 조립할 때는 위 블록의 `$siteValuesPath`에 평면 JSON의 절대 경로만 넣습니다. 블록이 비공개 출력 폴더를 후보 바로 아래 `private`로 고정해 `candidate.json`에 회사 가이드를 함께 기록합니다. `$siteValuesPath`를 비워 두면 `--public-only`로 공개 전용 후보를 기록합니다. 1.2.2 이하 릴리스 재생성에는 해당 버전의 레거시 값 형식과 템플릿을 사용합니다.

### 후보 인수와 GitHub Release 게시

빌드가 출력한 `candidate.json`의 SHA-256, 전체 소스 SHA 및 후보 경로를 비공개 인수 기록에 남깁니다. `candidate.json`은 공개 자산 전체, 양 에디션의 업데이트 EXE·ELF, 설치 ZIP 내 실행 파일과 서버 번들의 제품 파일을 기록합니다. 회사 가이드를 함께 조립했다면 해당 파일의 이름·크기·SHA-256도 기록하고, 공개본만 조립한 후보는 `publicOnly: true`와 빈 `private: {}`로 기록합니다. Windows 양 에디션 및 Linux 일반판의 설치 파일 바이트는 각각 업데이트 ZIP의 해당 실행 파일과 일치해야 합니다. Linux Developer는 업데이트 ZIP에 들어갑니다.

인수 담당자는 후보 폴더를 쓰기 제한된 보관 위치에 두고 아래 값 세팅과 인수 검사를 실행합니다. 설치·압축 해제·가이드 실행은 후보에서 읽거나 별도 시험 폴더에 복사해서 진행합니다. 인수 결과와 후보 기록의 SHA-256을 함께 승인합니다.

같은 소스에서 재조립하거나 예정 태그 표기를 편집한 결과도 새 후보로 다시 인수합니다. 회사 가이드, 환경 및 후보 기록은 비공개로 보관하고 공개 자산 회사 문자열 검사 결과를 인수 근거에 남깁니다.

게시 담당자는 한 명씩 진행합니다. 새 PowerShell 7.4 이상 창에서 이 절의 값 세팅부터 시작하세요. GitHub CLI는 대상 저장소에서 태그와 Release를 관리할 수 있는 계정으로 로그인해야 합니다.

후보 조립에 사용한 승인 SHA의 checkout과 인수 기록을 준비하세요. 다운로드 확인에는 실행마다 아직 없는 폴더를 사용합니다.

GitHub 목록에 표시된 자산의 크기와 제공된 SHA-256은 후보 기록과 대조합니다. 값이 다르면 도구가 파일 이름을 표시하고 중단합니다. 게시 상태와 승인 후보를 대조한 뒤 같은 단계를 다시 실행하세요.

```powershell
$releaseInputs = @{
    # 이 PC에 맞게 바꿀 값
    Checkout = ''
    Candidate = ''
    Version = ''
    Tag = ''
    ApprovedCommit = ''
    ApprovedCandidateSha256 = ''
    ReleaseTitle = ''
    ReleaseNotes = ''
    Download = ''
    Repository = 'YonghoKwon/UE-DT-LAUNCHER'
}
function Invoke-CompanyReleaseStage($stage) {
    $empty = @($releaseInputs.Keys | Where-Object { [string]::IsNullOrWhiteSpace($releaseInputs[$_]) } | Sort-Object)
    if ($empty) { throw "이 PC에 맞게 바꿀 값이 비었습니다. $($empty -join ', ')" }
    $parameters = $releaseInputs.Clone()
    $parameters.Remove('Checkout')
    $parameters.Download = "$($parameters.Download)-$stage"
    & (Join-Path $releaseInputs.Checkout 'scripts/publish-company-release.ps1') -Stage $stage @parameters
}
```

- `Checkout`은 승인 SHA의 checkout, `Candidate`는 인수한 후보의 절대 경로입니다. `Download`는 대조 결과를 남길 경로의 접두사입니다. 예를 들어 `D:\DT\release-check-01`을 입력하면 초안 대조 결과는 `D:\DT\release-check-01-Draft`에 저장됩니다. 같은 단계를 다시 실행하려면 접두사를 바꾸세요.
- `Version`과 `Tag`에는 공개 가이드 조립에 사용한 값을 넣으세요. `ApprovedCommit`과 `ApprovedCandidateSha256`은 인수 기록에서 복사하세요. 인수 검사 때는 빌드 기록의 값을 사용합니다.
- `ReleaseTitle`에는 승인된 제목, `ReleaseNotes`에는 승인된 UTF-8 Markdown 본문 파일 경로를 넣으세요. 본문에는 주요 변경, 다운로드 표, 새 기능·개선·수정, 업그레이드 안내, 알려진 문제, 검증, 체크섬, 전체 변경 이력 링크를 넣습니다.
- 게시 전에 제목과 본문에 회사 IP·계정·호스트·경로·키가 없는지 확인하세요. 공개 뒤 본문을 다듬을 때도 같은 항목을 확인합니다.

**인수 검사**

아래 블록은 후보의 SHA와 공개 자산 목록을 검사합니다. `OK Verify`가 나오면 결과를 인수 기록에 남기세요. 태그나 Release를 만들기 전에도 실행할 수 있습니다.

```powershell
Invoke-CompanyReleaseStage Verify
```

- **정상 결과** — `OK Verify`와 대조 결과가 인수 기록에 남습니다.
- **안 되면** — 승인 SHA, 후보 기록의 해시와 공개 자산 목록을 다시 대조합니다.

**1. 초안 만들기와 대조**

승인 SHA와 후보를 대조한 뒤 그 SHA에 태그를 만들고 **초안 Release**를 만듭니다. 허용 목록의 공개 자산만 올립니다. 장비 값이 든 회사 가이드, 후보 기록, 빌드 환경 기록은 비공개로 보관합니다. 모든 자산을 다시 내려받아 이름·크기·SHA-256이 인수 기록과 일치하면 `OK Draft`가 나옵니다.

```powershell
Invoke-CompanyReleaseStage Draft
```

같은 후보의 초안은 기존 자산을 내려받아 확인한 뒤 빠진 자산만 올립니다. 스크립트가 새 초안 본문 끝에 붙인 `Approved candidate.json SHA-256:` 줄은 본문을 다듬을 때도 그대로 한 번만 남겨 두세요. 공개 Release, 다른 후보의 초안, 초안 없이 이미 존재하는 태그, 자산 불일치가 발견되면 멈춥니다.

- **정상 결과** — `OK Draft`와 GitHub 초안의 공개 자산 목록이 일치합니다.
- **안 되면** — 태그만 만들어진 경우에도 소유자에게 알립니다. 다운로드 폴더와 오류를 보존하고 대조가 끝날 때까지 공개를 보류합니다.

**2. 사전 릴리스 공개**

`OK Draft`와 인수 기록을 전달하고 **공개에 대한 소유자 승인**을 받으세요. 아래 블록은 초안 자산을 다시 받아 대조한 뒤 공개합니다.

```powershell
Invoke-CompanyReleaseStage Publish
```

- **정상 결과** — `OK Publish`와 GitHub의 **Pre-release** 표시를 확인합니다.
- **안 되면** — 다운로드 결과와 승인 자산을 대조하고 후보가 확인될 때까지 후속 게시를 멈춥니다.

**3. 회사 반영 확인 후 Latest 지정**

회사의 반영 결과를 운영 인수에 기록하고 **Latest 지정에 대한 별도 소유자 승인**을 받으세요. 새 창이면 이 절의 값 세팅부터 실행합니다. 아래 블록은 공개된 사전 릴리스 자산을 다시 대조한 뒤 정식 릴리스로 전환합니다.

```powershell
Invoke-CompanyReleaseStage Latest
```

- **정상 결과** — `OK Latest`와 GitHub의 **Latest** 표시를 확인합니다.
- **안 되면** — 사전 릴리스 상태와 다운로드 검사 결과를 확인하고 자산 불일치 원인을 기록합니다.

### 전송 확인

전송 담당자는 다른 디렉터리에 전체 산출물을 복사하고, WSL Bash에서 새 디렉터리 기준으로 해시를 검증합니다. `SHA256SUMS.txt`는 승인된 전송 채널의 원본과도 대조합니다.

```bash
# 이 PC에 맞게 바꿀 값
received=/mnt/d/DT/received-1.2.4

cd -- "$received" && sha256sum --strict -c SHA256SUMS.txt
```

- **정상 결과** — 모든 항목이 `OK`를 반환합니다. 서버 갱신과 실제 MSI/RPM 수명주기 검증은 승인된 대상에서 진행합니다. [서버 갱신과 원복](../operations/server.md) · [운영 인수](../operations/operational-acceptance.md)
- **안 되면** — 누락·불일치가 있으면 반입을 중단하고 승인된 원본에서 다시 복사합니다.

회사용 Linux ZIP은 검증한 전송본을 새 staging 폴더에 풀고 내부 tar.gz와 설치기, 내부 해시를 대조합니다. [서버 설치](../operations/server.md), [Windows 파일 배치](../clients/windows.md#시작과-바로가기), [Linux portable 설치](../clients/linux.md#설치와-실행), [PC 등록](../operations/server.md#등록-프로필과-pc-관리)을 순서대로 적용합니다.

## 이력 없는 단일 커밋으로 이관

### 이관 입력 승인

- [ ] 저장소 책임자가 공개 이력의 예제 설정·정책 위치만 회사 운영 인벤토리 담당자에게 비공개로 전달합니다. 담당자가 삭제된 설정과 접근 범위가 실제 배치와 일치하는지 판정합니다. 실제 운영 정보가 일치하면 저장소 책임자가 승인된 공개 이력 대응을 결정합니다. 실제 자격이 확인된 경우 해당 자격의 폐기·교체를 사고 대응 기록에 연결합니다.
- [ ] 반입 승인자가 깨끗한 단일 커밋 기준점을 승인합니다. 이력 반입이 필요한 별도 업무에서는 검증된 이력만 승인하며, 이 절차는 승인한 트리 하나를 새 커밋으로 만듭니다.
- [ ] 공개·반입 전에 파일·이력 검사 결과는 값 없이 경로와 판정으로 기록합니다. 운영 설정·호스트·경로·계정·접근 정책·비밀·키를 검사하고 스크린샷 등 이미지는 눈으로 검토합니다. 공개 GitHub 링크·배지, 태그·Release, LFS, submodule, 라이선스와 실행 비트는 승인 목록에 반영합니다.
- [ ] 이 절차의 추적 파일 제외 목록은 수동 Rocky 성능 실험의 `tools/docker/prod-server/bench/`입니다. 워크플로 정의와 현행 문서·시험에서 참조하는 도구는 원래 위치에 보존합니다. 승인 인벤토리와 [도구 색인](../../tools/README.md)을 대조합니다.

### 승인 트리 준비와 확인

이관 담당자는 승인된 원본 SHA의 추적 파일을 새 로컬 폴더로 내보냅니다. 관련 팀이 내보낼 파일 목록과 승인된 소스·바이너리·라이선스·LFS/서브모듈 인벤토리를 먼저 대조합니다. LFS 포인터나 서브모듈이 있으면 승인된 실제 콘텐츠와 출처를 별도 확인합니다.

`git archive`는 추적 소스 기준이므로 원본의 미추적 설정·`artifacts`·`publish`·`bin`·`obj`와 저장소 이력은 포함되지 않습니다. 추적 파일에도 이러한 산출물, 운영 설정·주소·계정, 자격·인증서, Unreal 패키지, 감사 원본 및 회사 전용 검증 기록이 없는지 반입 전에 검토합니다.

```powershell
# 이 PC에 맞게 바꿀 값. 저장소 루트에서 실행합니다.
$source = '<승인된-전체-SHA>'
$archive = 'D:\DT\approved-company-source.tar'

if (Test-Path -LiteralPath $archive) { throw '새 경로를 지정하세요.' }
if ($source -notmatch '^[a-fA-F0-9]{40}$') { throw '승인된 전체 SHA를 입력하세요.' }
$global:LASTEXITCODE = $null
git ls-tree -r --full-tree "$source"
if ($global:LASTEXITCODE -ne 0) { throw '승인 커밋의 파일 목록을 확인하지 못했습니다.' }
$global:LASTEXITCODE = $null
git -c core.autocrlf=false archive --format=tar --output="$archive" "$source"
if ($global:LASTEXITCODE -ne 0) { throw '승인 커밋을 내보내지 못했습니다.' }
```

실행 비트를 보존하려면 WSL Bash에서 Linux 홈의 새 디렉터리로 풉니다. 출력은 Linux 파일시스템에 둡니다.

```bash
# 이 PC에 맞게 바꿀 값
archive=/mnt/d/DT/approved-company-source.tar
target="$HOME/approved-company-source"

tar -tf "$archive" &&
  mkdir -- "$target" &&
  tar --exclude="tools/docker/prod-server/bench" -xf "$archive" -C "$target" &&
  test -x "$target/scripts/dt-setup.sh" &&
  test -f "$target/.github/workflows/build.yml" &&
  test -f "$target/.github/workflows/release.yml" &&
  test ! -e "$target/tools/docker/prod-server/bench"
```

이관 관리자는 새 회사 저장소에 첫 push를 받기 전에 저장소 또는 조직 설정에서 Actions를 비활성화합니다. `.github/workflows/build.yml`과 `.github/workflows/release.yml`은 패키징 계약 시험과 문서 링크의 입력이므로 원래 경로에 보존합니다. 공개 Release 트리거, 환경 승인·비밀 참조, artifact 업로드, README 배지·링크와 공개 URL을 검토한 뒤 회사의 저장 위치와 접근 정책을 확정합니다.

회사 정책상 워크플로 파일의 반입이 금지되면 계약 시험·문서의 대체 경로가 검증될 때까지 이관을 보류합니다. Linux 실행 시험은 지정된 Linux x64 환경에서 수행하고 필요 시 승인된 서명 호스트에서 서명·시각·SBOM 증거를 남깁니다. 새 저장소의 NuGet 원본, 오프라인 복원, 신뢰 CA와 실제 설정은 담당자 승인 값으로 준비합니다.

### 새 로컬 저장소에서 커밋

Windows만 있는 이관 PC에서는 승인된 TAR와 위에서 확인한 파일 목록을 준비합니다. 다음 블록은 Windows PowerShell에서 실행합니다. TAR 헤더에서 Linux 실행 비트를 읽어 Git 인덱스에 옮기므로 Windows 파일시스템의 권한에 의존하지 않습니다.

```powershell
$archive = 'D:\DT\approved-company-source.tar'
$target = 'D:\DT\company-source'
if (Test-Path -LiteralPath $target) { throw '새 이관 폴더를 지정하세요.' }
$exclude = 'tools/docker/prod-server/bench'
$executables = python -c 'import json,sys,tarfile; t=tarfile.open(sys.argv[1]); print(json.dumps([m.name for m in t if m.isfile() and m.mode & 0o111 and not m.name.startswith(sys.argv[2]+chr(47))]))' $archive $exclude
if ($LASTEXITCODE -ne 0) { throw '승인 TAR의 실행 파일 목록을 확인하세요.' }
$executables = $executables | ConvertFrom-Json
New-Item -ItemType Directory -Path $target -ErrorAction Stop | Out-Null
tar.exe --exclude=$exclude -xf $archive -C $target
if ($LASTEXITCODE -ne 0) { throw 'TAR 압축 해제를 확인하세요.' }
git -C $target init -b main
if ($LASTEXITCODE -ne 0) { throw '새 Git 저장소 초기화를 확인하세요.' }
git -C $target config core.autocrlf false
git -C $target config core.filemode false
git -C $target add -- .
if ($LASTEXITCODE -ne 0) { throw '이관 파일의 Git 인덱스를 확인하세요.' }
foreach ($file in $executables) {
    git -C $target update-index --chmod=+x -- $file
    if ($LASTEXITCODE -ne 0) { throw "Git 실행 비트를 확인하세요 · $file" }
}
git -C $target ls-files --stage
```

승인 목록, 파일 SHA-256과 실행 파일의 인덱스 모드 `100755`를 대조합니다. 승인된 뒤 `git -C $target commit -m "Import approved UE-DT Launcher source snapshot"`과 `git -C $target rev-list --count HEAD`를 실행합니다. 정상 결과는 커밋 수 `1`과 깨끗한 작업 트리입니다. 목록이 다르거나 모드가 누락되면 인수 전에 승인 TAR과 인덱스를 다시 확인합니다.

### Linux에서 새 로컬 저장소 커밋

감사 담당자가 반입 목록을 승인한 뒤 새 폴더에서 다음을 실행합니다. `git ls-files`가 승인 목록과 일치하는지 확인한 후 커밋합니다.

```bash
cd -- "$target"
git init -b main
git config core.autocrlf false
git add -- .
git ls-files --stage
# 반입 목록, 실행 비트와 승인된 원본의 파일 해시 대조 후 실행합니다.
git commit -m 'Import approved UE-DT Launcher source snapshot'
git rev-list --count HEAD
git status --short
```

정상 결과는 커밋 수 `1`과 깨끗한 작업 트리입니다. 승인된 Windows 개발자 PC의 새 로컬 checkout에서 이관 커밋을 열고 [기본 검증의 복원·빌드·전체 시험·문서 검사](build-test-release.md#기본-검증)를 모두 실행한 뒤 위 로컬 릴리스 빌드를 실행합니다. 실패하면 반입 목록과 승인된 원본을 대조하고 새로 검증합니다.

원본 SHA, 이관 SHA, 승인 인벤토리와 제외 목록을 비공개 이관 기록에 남깁니다. 회사 저장소 전송은 별도 승인 뒤 수행합니다.
