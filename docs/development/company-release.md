# 회사 로컬 릴리스 빌드와 저장소 이관 초안

## Windows 개발자 PC에서 릴리스 만들기

빌드 담당자는 승인된 커밋의 깨끗한 Windows x64 checkout과 `global.json`에 명시된 SDK를 사용합니다. 승인된 NuGet 원본에서 의존성과 win-x64·linux-x64 런타임 팩을 복원할 수 있어야 합니다. WSL Ubuntu x64에는 Python 3, Bash, GNU tar, sha256sum과 binutils의 readelf가 필요합니다.

저장소 루트의 Windows PowerShell에서 실행합니다. WSL에 마운트되는 로컬 드라이브의 기존 상위 폴더 아래에 새 출력 경로를 지정합니다.

```powershell
# 이 PC에 맞게 바꿀 값
$version = '1.1.1'
$output = 'D:\DT\release-1.1.1'
$wslDistribution = 'Ubuntu'

dotnet --version
wsl.exe --list --quiet
.\scripts\build-company-release.ps1 -Version $version -OutputDirectory $output -WslDistribution $wslDistribution
```

| 산출물 | 정상 결과 |
|---|---|
| `ue-dt-server-rhel84.tar.gz` | 서버와 CLI 다중 파일 게시본, 설치 도구, `ABI.txt`, 내부 `SHA256SUMS`. 번들 제작 중 GLIBC ≤ 2.28 및 내부 해시 검사 |
| `launcher-win-x64.zip` | 루트의 일반 `UeDtLauncher.exe` 한 개 |
| `launcher-win-x64-developer.zip` | 루트의 개발자 `UeDtLauncher.Developer.exe` 한 개 |
| `launcher-linux-x64.zip` | 일반 CLI 한 개를 담은 실행 모드 0755 tar.gz, 내부 해시, portable 설치기 |
| `BUILD-INFO.json` | 숫자 버전, 소스 커밋, 실제 SDK, 서버 ABI 및 `unsigned` 분류 |
| 각 아카이브의 `.sha256`, `SHA256SUMS.txt` | ASCII·LF와 상대 파일명. 통합 목록은 파일명순 |

오류가 나면 터미널에서 SDK·복원·WSL 마운트·ELF·내부 해시 가운데 실패한 단계를 확인하고 신규 출력 경로로 실행하세요. 릴리스 담당자는 비서명 묶음을 정식 서명 MSI/RPM과 별도 승인·전송 경로로 관리합니다. 정식 서명과 SBOM·패키지 검증은 [공식 릴리스 게이트](build-test-release.md#공식-릴리스-게이트)를 따릅니다.

회사용 portable의 빌드 버전은 `1.1.x+<소스 SHA>`이며 비서명 분류는 `BUILD-INFO.json`에 기록합니다. 자체 업데이트는 인증된 `ue-dt-launcher` 권장판의 서명된 배포 메타데이터와 파일 해시를 확인합니다. 운영자가 다음 숫자 버전을 게시할 때는 [런처 업데이트 발행](../operations/release.md#런처-업데이트-발행)의 에디션별 입력과 검증 순서를 따릅니다.

전송 담당자는 다른 디렉터리에 전체 산출물을 복사하고, WSL Bash에서 새 디렉터리 기준으로 해시를 검증합니다. `SHA256SUMS.txt`는 승인된 전송 채널의 원본과도 대조합니다.

```bash
# 이 PC에 맞게 바꿀 값
received=/mnt/d/DT/received-1.1.1

cd -- "$received" && sha256sum --strict -c SHA256SUMS.txt
```

모든 항목이 `OK`를 반환해야 합니다. 누락·불일치가 있으면 반입을 중단하고 승인된 원본에서 다시 복사합니다. 서버 갱신과 실제 MSI/RPM 수명주기 검증은 승인된 대상에서 진행합니다. [서버 갱신과 원복](../operations/server.md), [운영 인수](../operations/operational-acceptance.md)

## 이력 없는 단일 커밋으로 이관

이관 담당자는 승인된 원본 SHA의 추적 파일을 새 로컬 폴더로 내보냅니다. 관련 팀이 내보낼 파일 목록과 승인된 소스·바이너리·라이선스·LFS/서브모듈 인벤토리를 먼저 대조합니다. LFS 포인터나 서브모듈이 있으면 승인된 실제 콘텐츠와 출처를 별도 확인합니다. `git archive`는 추적 소스 기준이므로 원본의 미추적 설정·`artifacts`·`publish`·`bin`·`obj`와 저장소 이력은 포함되지 않습니다. 추적 파일에도 이러한 산출물, 운영 설정·주소·계정, 자격·인증서, Unreal 패키지, 감사 원본 및 회사 전용 검증 기록이 없는지 반입 전에 검토합니다.

```powershell
# 이 PC에 맞게 바꿀 값. 저장소 루트에서 실행합니다.
$source = '<승인된-전체-SHA>'
$archive = 'D:\DT\approved-company-source.tar'

if (Test-Path -LiteralPath $archive) { throw '새 경로를 지정하세요.' }
git -c core.autocrlf=false archive --format=tar --output="$archive" "$source"
if ($LASTEXITCODE) { throw '승인 커밋을 내보내지 못했습니다.' }
```

실행 비트를 보존하려면 WSL Bash에서 Linux 홈의 새 디렉터리로 풉니다. 출력은 Linux 파일시스템에 둡니다.

```bash
# 이 PC에 맞게 바꿀 값
archive=/mnt/d/DT/approved-company-source.tar
target="$HOME/approved-company-source"

mkdir -- "$target" && tar -xf "$archive" -C "$target" &&
  test -x "$target/scripts/dt-setup.sh"
```

이관 관리자는 회사 저장소를 생성하거나 연결하기 전에 Actions를 비활성화합니다. 내보낸 폴더의 `.github/workflows`는 반입 정책에 따라 제외하거나 비활성 예제로 보관합니다. 공개 Release 태그 트리거, 환경 승인·비밀 참조, artifact 업로드, README 배지·링크와 공개 URL을 검토하고 회사의 저장 위치와 접근 정책으로 바꿉니다. 앱을 빌드하는 사내 CI가 없으면 승인된 Windows 개발자 PC에서 두 OS 기능 증거와 패키지 출처·해시를 수집하고, 승인된 서명 호스트에서 서명·시각·SBOM 근거를 남깁니다. 새 저장소의 NuGet 원본, 오프라인 복원, 신뢰 CA와 실제 설정은 담당자 승인 값으로 준비합니다.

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

정상 결과는 커밋 수 `1`과 깨끗한 작업 트리입니다. 원본 SHA, 이관 SHA, 승인 인벤토리와 제외 목록을 비공개 이관 기록에 남깁니다. 회사 저장소 전송은 별도 승인 뒤 수행합니다.
