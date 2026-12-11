# 회사 로컬 릴리스 빌드와 저장소 이관

> **이 PC에 맞게 바꿀 값**
>
> 승인된 원본 SHA와 소스 폴더, 대상 버전과 확인한 직전 서버 버전, 승인된 SDK·NuGet 원본·CA, WSL 배포판, 새 출력과 전송 확인 폴더, 새 이관 폴더를 확인합니다. Windows 저장소 루트에서 `git rev-parse --show-toplevel`, `git status --short`, `Get-PSDrive -PSProvider FileSystem`, `wsl.exe --list --verbose`로 현재 위치와 개발 환경을 찾습니다.

회사 CI에서 실행할 수 없는 C# 빌드와 테스트는 아래 개발자 PC에서 수행합니다. 승인된 `main` SHA를 사용하고 로그와 산출물 SHA-256을 비공개 승인 기록에 남기세요. 1.1.7 배포 유형은 company-pilot Pre-release이며 첫 정식 릴리스는 1.2.0입니다.

## Windows 개발자 PC에서 릴리스 만들기

빌드 담당자는 승인된 커밋의 깨끗한 Windows x64 checkout, Windows Python 3와 `global.json`에 명시된 SDK를 사용합니다. 승인된 NuGet 원본에서 의존성과 win-x64·linux-x64 런타임 팩과 `Microsoft.Sbom.DotNetTool` 4.1.5를 복원할 수 있어야 합니다. WSL에서 Linux 게시본을 실행할 수 있어야 합니다. WSL Ubuntu x64에는 Python 3, Bash, GNU tar, sha256sum과 binutils의 readelf가 필요합니다.

저장소 루트의 Windows용 PowerShell 7에서 실행합니다. 전체 시험은 Windows PowerShell 5.1도 사용합니다. 공개본과 회사본이 모두 필요하면 [장비 값](#장비-값이-포함된-가이드-만들기)을 먼저 준비하고 이 블록을 한 번 실행하세요. WSL에 마운트되는 로컬 드라이브의 기존 상위 폴더 아래에 새 출력 경로를 지정합니다.

```powershell
. {
    # 이 PC에 맞게 바꿀 값. 공개본만 만들 때는 $company에 @{}를 지정합니다.
    $version = '1.2.1'
    $previousServerVersion = '1.2.0'
    $tag = 'v1.2.1'
    $output = 'D:\DT\release-1.2.1'
    $wslDistribution = 'Ubuntu'
    $company = @{
        SiteValuesPath = 'D:\Private\site-values.json'
        CompanyPreviousServerVersion = '1.2.0'
        PrivateOutputDirectory = 'D:\Private\rollout-1.2.1'
    }

    if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'PowerShell 7에서 실행하세요.' }
    $env:UE_DT_TEST_POWERSHELL7 = Join-Path $PSHOME 'pwsh.exe'
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw '승인 커밋을 확인하세요.' }
    $dirty = git status --porcelain
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw '승인된 깨끗한 checkout으로 실행하세요.' }
    dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'global.json과 SDK를 확인하세요.' }
    dotnet restore UeDtLauncher.sln
    if ($LASTEXITCODE -ne 0) { throw 'restore가 실패했습니다.' }
    dotnet build UeDtLauncher.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'build가 실패했습니다.' }
    dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'test가 실패했습니다.' }
    python --version
    if ($LASTEXITCODE -ne 0) { throw 'Windows Python을 확인하세요.' }
    wsl.exe -d $wslDistribution --exec bash -lc 'uname -m; command -v python3 readelf tar sha256sum'
    if ($LASTEXITCODE -ne 0) { throw 'WSL 배포판과 도구를 확인하세요.' }
    Get-Item -LiteralPath (Split-Path -Parent $output) -ErrorAction Stop
    .\scripts\build-company-release.ps1 -Version $version -PreviousServerVersion $previousServerVersion -Tag $tag -OutputDirectory $output -WslDistribution $wslDistribution @company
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

빌드 담당자는 저장소 밖의 비공개 JSON 파일에 장비별 값을 기록합니다. Windows 각 PC의 `launcher`와 `config`에 등록 바로가기의 기본 EXE와 설정 JSON 절대 경로를 지정합니다. `version`, 서버 번들의 `sha256`, PC의 `commit`은 빌드가 채웁니다. 직접 지정한 경우 이번 산출물과 일치해야 합니다. 비밀번호와 등록 키는 기존 보호 저장소에서 관리하세요. `server.previousConfig`를 비우면 서버는 현재 활성 게시본과 일치하는 직전 설정을 찾습니다. 후보가 여러 개이거나 하나도 없으면 단계 로그를 확인하고 정확한 값을 지정하세요. Windows `account`를 생략하거나 비우면 현재 로그인 계정을 사용하며 지정한 설정의 소유자를 확인합니다.

`-PreviousServerVersion`은 공개 가이드의 승인된 업그레이드 시작 버전입니다. 1.2.1의 기본값은 1.2.0입니다. 회사본도 조립하려면 운영자가 대상 서버의 활성 게시본에서 `--build-info`로 확인한 숫자 버전을 `-CompanyPreviousServerVersion`으로 전달하세요. 이 값은 `site-values.json`의 `server.previousVersion`과 일치해야 합니다. 여러 서버의 현재 버전이 다르면 서버별 값을 확인하고 회사본을 각각 조립하세요. 불일치하면 출력 확정 전에 조립이 중단됩니다. 가이드 1장 3단계 preflight가 반영 직전의 실제 활성 버전을 다시 대조합니다. 새 서버 설치는 가이드 2장을 사용합니다.

```json
{
  "schemaVersion": 1,
  "server": {
    "account": "svc-prod",
    "previousVersion": "1.2.0",
    "previousConfig": "/home/svc-prod/approved/previous/company-dt-setup.conf",
    "archive": "/home/svc-prod/approved/ue-dt-server-rhel84.tar.gz"
  },
  "linux": {
    "account": "svc-test",
    "launcher": "/home/svc-test/DT/UeDtLauncher",
    "config": "/home/svc-test/DT/launcher.config.json"
  },
  "windows": {
    "account": "DEMO\\dt-user",
    "launcher": "C:\\DT\\Launcher\\UeDtLauncher.exe",
    "config": "C:\\DT\\launcher.config.json"
  },
  "windowsPc2": {
    "account": "DEMO\\dt-user2",
    "launcher": "C:\\DT\\Launcher\\UeDtLauncher.exe",
    "config": "C:\\DT\\PC2\\launcher.config.json"
  },
  "transfer": {
    "serverInbox": "/dt/store/ftp-inbox/<package>",
    "windowsPc1Zip": "D:\\Transfer\\launcher-win-x64.zip",
    "windowsPc2Zip": "E:\\Transfer\\launcher-win-x64.zip",
    "linuxStreamingPath": "/srv/uedt-streaming",
    "linuxStreamingGroup": "demo-stream"
  }
}
```

위 빌드 블록의 `$company`에 이 파일과 공개 출력과 겹치지 않는 새 비공개 폴더를 지정합니다. 한 번의 조립에서 만든 두 가이드의 번들 해시는 실제 공개 자산과 대조됩니다.

비공개 폴더에는 `COMPANY-UPDATE-<버전>.md` 한 파일이 들어갑니다. 비공개 출력과 임시 폴더의 실제 경로는 저장소, 공개 출력, 빌드 임시 폴더와 분리합니다. Windows에서는 현재 계정, SYSTEM, Administrators로 접근을 제한합니다. POSIX에서는 폴더를 0700, 파일을 0600으로 보호합니다. Windows 대상이 1대이면 `windowsPc2`를 생략합니다. 운영자는 회사 가이드의 값 세팅 블록을 장비에서 실행합니다. 서버·Linux 블록이 홈에 0600 값 파일을 만들고 Windows 값은 현재 PowerShell 세션에 유지합니다.

### GitHub Release 자산 선택

승인된 게시 담당자는 공개 가이드에 예정 태그가 표시되면 승인 태그를 받아 대상 커밋을 확인합니다. 위에서 회사 가이드를 함께 만든 빌드의 `$output`을 이어서 사용합니다. 새 세션에서는 그 실행의 버전, 공개용 직전 서버 버전, 태그, 공개 출력 폴더를 복원합니다. `UPDATE-GUIDE-<버전>.md`와 `SHA256SUMS.txt`가 공개 목록에 들어가며 회사 가이드는 비공개 경로로 전달합니다.

```powershell
$commit = (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $output 'BUILD-INFO.json') -ErrorAction Stop | ConvertFrom-Json).sourceCommit
git fetch --no-tags origin "refs/tags/${tag}:refs/tags/${tag}"
if ($LASTEXITCODE -ne 0) { throw '승인된 원격 태그를 확인하세요.' }
$names = @(python tools/render-company-rollout.py $output $version $commit --tag $tag --previous-server-version $previousServerVersion --public-output $output --list-release-assets --require-tag)
if ($LASTEXITCODE -ne 0 -or !$names) { throw '공개 자산 점검에 실패했습니다.' }
$assets = @($names | ForEach-Object { Join-Path $output $_ })
gh release upload $tag @assets
if ($LASTEXITCODE -ne 0) { throw '승인된 Release와 자산 상태를 확인하세요.' }
```

게시된 Release의 파일 목록에서 공개 가이드와 해시 목록을 확인합니다. 업로드가 실패했으면 선택 목록과 Release 상태를 확인하세요.

### 전송 확인

전송 담당자는 다른 디렉터리에 전체 산출물을 복사하고, WSL Bash에서 새 디렉터리 기준으로 해시를 검증합니다. `SHA256SUMS.txt`는 승인된 전송 채널의 원본과도 대조합니다.

```bash
# 이 PC에 맞게 바꿀 값
received=/mnt/d/DT/received-1.2.1

cd -- "$received" && sha256sum --strict -c SHA256SUMS.txt
```

모든 항목이 `OK`를 반환해야 합니다. 누락·불일치가 있으면 반입을 중단하고 승인된 원본에서 다시 복사합니다. 서버 갱신과 실제 MSI/RPM 수명주기 검증은 승인된 대상에서 진행합니다. [서버 갱신과 원복](../operations/server.md), [운영 인수](../operations/operational-acceptance.md)

회사용 Linux ZIP은 검증한 전송본을 새 staging 폴더에 풀고 내부 tar.gz와 설치기, 내부 해시를 대조합니다. [서버 설치](../operations/server.md), [Windows 파일 배치](../clients/windows.md#시작과-바로가기), [Linux portable 설치](../clients/linux.md#설치와-실행), [PC 등록](../enrollment.md)을 순서대로 적용합니다.

## 이력 없는 단일 커밋으로 이관

### 이관 입력 승인

- [ ] 저장소 책임자가 공개 이력의 예제 설정·정책 위치만 회사 운영 인벤토리 담당자에게 비공개로 전달합니다. 담당자가 삭제된 설정과 접근 범위가 실제 배치와 일치하는지 판정합니다. 실제 운영 정보가 일치하면 저장소 책임자가 승인된 공개 이력 대응을 결정합니다. 실제 자격이 확인된 경우 해당 자격의 폐기·교체를 사고 대응 기록에 연결합니다.
- [ ] 반입 승인자가 깨끗한 단일 커밋 기준점을 승인합니다. 이력 반입이 필요한 별도 업무에서는 검증된 이력만 승인하며, 이 절차는 승인한 트리 하나를 새 커밋으로 만듭니다.
- [ ] 공개·반입 전에 파일·이력 검사 결과는 값 없이 경로와 판정으로 기록합니다. 운영 설정·호스트·경로·계정·접근 정책·비밀·키를 검사하고 스크린샷 등 이미지는 눈으로 검토합니다. 공개 GitHub 링크·배지, 태그·Release, LFS, submodule, 라이선스와 실행 비트는 승인 목록에 반영합니다.
- [ ] 이 절차의 추적 파일 제외 목록은 수동 Rocky 성능 실험의 `tools/docker/prod-server/bench/`입니다. 워크플로 정의와 현행 문서·시험에서 참조하는 도구는 원래 위치에 보존합니다. 승인 인벤토리와 [도구 색인](../../tools/README.md)을 대조합니다.

### 승인 트리 준비와 확인

이관 담당자는 승인된 원본 SHA의 추적 파일을 새 로컬 폴더로 내보냅니다. 관련 팀이 내보낼 파일 목록과 승인된 소스·바이너리·라이선스·LFS/서브모듈 인벤토리를 먼저 대조합니다. LFS 포인터나 서브모듈이 있으면 승인된 실제 콘텐츠와 출처를 별도 확인합니다. `git archive`는 추적 소스 기준이므로 원본의 미추적 설정·`artifacts`·`publish`·`bin`·`obj`와 저장소 이력은 포함되지 않습니다. 추적 파일에도 이러한 산출물, 운영 설정·주소·계정, 자격·인증서, Unreal 패키지, 감사 원본 및 회사 전용 검증 기록이 없는지 반입 전에 검토합니다.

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

이관 관리자는 새 회사 저장소에 첫 push를 받기 전에 저장소 또는 조직 설정에서 Actions를 비활성화합니다. `.github/workflows/build.yml`과 `.github/workflows/release.yml`은 패키징 계약 시험과 문서 링크의 입력이므로 원래 경로에 보존합니다. 공개 Release 트리거, 환경 승인·비밀 참조, artifact 업로드, README 배지·링크와 공개 URL을 검토한 뒤 회사의 저장 위치와 접근 정책을 확정합니다. 회사 정책상 워크플로 파일의 반입이 금지되면 계약 시험·문서의 대체 경로가 검증될 때까지 이관을 보류합니다. Linux 실행 시험은 지정된 Linux x64 환경에서 수행하고 필요 시 승인된 서명 호스트에서 서명·시각·SBOM 증거를 남깁니다. 새 저장소의 NuGet 원본, 오프라인 복원, 신뢰 CA와 실제 설정은 담당자 승인 값으로 준비합니다.

### 새 로컬 저장소에서 커밋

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

정상 결과는 커밋 수 `1`과 깨끗한 작업 트리입니다. 승인된 Windows 개발자 PC의 새 로컬 checkout에서 이관 커밋을 열고 [기본 검증의 복원·빌드·전체 시험·문서 검사](build-test-release.md#기본-검증)를 모두 실행한 뒤 위 로컬 릴리스 빌드를 실행합니다. 실패하면 반입 목록과 승인된 원본을 대조하고 새로 검증합니다. 원본 SHA, 이관 SHA, 승인 인벤토리와 제외 목록을 비공개 이관 기록에 남깁니다. 회사 저장소 전송은 별도 승인 뒤 수행합니다.
