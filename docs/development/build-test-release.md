# 런처 개발·빌드·이관

저장소 루트에서 실행합니다. `global.json`은 .NET SDK `8.0.428`을 정확히 선택합니다. `dotnet --version`으로 확인하고 SDK가 없으면 승인된 원본에서 해당 버전을 준비하세요.

Microsoft는 .NET 8 지원을 2026년 11월 10일에 종료했습니다. [Microsoft 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

## 구조와 담당 작업

| 업무 | 실행 위치와 준비물 |
|---|---|
| 런처와 Agent 변경 | 개발 PC, .NET SDK와 승인된 소스. GUI/CLI가 사용하는 Core 계약과 Agent 서비스 경계를 확인합니다. |
| 서버 변경 | 개발 PC와 격리 Linux, 릴리스 번들 및 테스트 저장소. DistributionServer가 인증, 접수, 게시와 권한을 관리합니다. |
| 회사 로컬 빌드 | Windows 개발 PC에서 승인된 NuGet 원본을 사용합니다. [회사 빌드 절차](../operations/company-build.md) |
| 공개 후보 조립과 소스 이관 | Windows 개발 PC에서 승인된 커밋을 사용합니다. 공개 후보 조립에는 WSL이 필요합니다. [조립과 이관 절차](company-release.md) |

[코드 지도와 고정 계약](engineering-contracts.md) · [회사 릴리스 생성과 단일 커밋 이관](company-release.md)

## 기본 검증

```text
dotnet restore UeDtLauncher.sln
dotnet build UeDtLauncher.sln -c Release --no-restore
dotnet test src/UeDtLauncher.Tests/UeDtLauncher.Tests.csproj -c Release --no-build
python tools/check-documentation.py
python tools/test-markdown-anchors.py
git diff --check
```

Windows 테스트 호스트에는 Windows PowerShell과 PowerShell 7이 필요합니다. PowerShell 7을 시스템에 설치하지 않는 시험에서는 공식 Windows x64 ZIP의 SHA-256을 확인해 격리 위치에 풀고, 테스트 프로세스의 `UE_DT_TEST_POWERSHELL7`에 그 `pwsh.exe` 절대 경로를 지정합니다. 해당 세션의 환경 변수로만 전달하세요. 최초 실행과 재검증 결과를 각각 기록합니다.

- **정상 결과** — 빌드·시험과 문서 검사가 종료 코드 `0`을 반환합니다.
- **안 되면** — SDK 버전과 restore 결과를 먼저 확인하고 실패한 명령과 원본 출력을 남깁니다.

### 문서의 셸 붙여넣기 검사

`check-documentation.py`는 명시된 Bash 및 PowerShell 코드 블록의 흔한 붙여넣기 문제를 검사합니다. 목록 안 블록도 여는 코드 울타리의 들여쓰기만큼 걷어 낸 내용으로 분석합니다. 들여쓰기는 4열 탭 정지를 사용하며 셸 본문에 남는 공백과 탭을 보존합니다. [CommonMark 탭과 코드 블록](https://spec.commonmark.org/0.31.2/#fenced-code-blocks)

- Bash에서 명령 앞의 단순 대입과 리디렉션을 처리한 `read`와 `sudo`, SSH 접속, 입력 확인이 있는 런처 실행·서버 콘솔·서명키 작업·반영 명령을 확인합니다. 일반 파일이나 단순 파이프 입력과 `/dev/tty`, `/dev/console`, `/dev/pts/<번호>` 등 터미널 입력을 구별합니다. 실제 here-document 본문은 명령 검사에서 건너뛰고 주석과 인용된 문자열의 `<<` 표기는 본문 시작으로 보지 않습니다.
- PowerShell에서 `Read-Host`, `Get-Credential`, `runas`, SSH를 독립 블록으로 확인합니다. `catch`, `finally`, `elseif`, `else`는 직전 `}`와 같은 줄에 둡니다. `pwsh`로 표시한 블록에도 같은 규칙을 적용합니다.

이 검사는 줄 단위 휴리스틱입니다. Bash의 `read`·`sudo` 검사는 각 줄의 첫 단순 명령을 대상으로 합니다. 셸 확장, 별칭, 함수·복합 명령 안의 흐름이나 임의의 파일 디스크립터 연결을 해석하지 않습니다. 복잡한 블록과 새 입력 패턴은 대상 셸에서 직접 검증하세요.

공개 CI 빌드는 `main` 대상 PR과 `main` push에서 Windows·Ubuntu 실행을 생성합니다. 두 작업의 동일한 PR 후보를 확인하세요. 회사 저장소에서는 [개발 PC 검증과 이관](company-release.md)을 따릅니다.

같은 PR에 새 커밋을 푸시하면 이전 실행이 취소됩니다. `main` push마다 별도 실행을 유지합니다. CI는 합성 시험의 Python 의존성을 작업별 가상 환경에 설치합니다.

로컬에서는 Windows/Linux x64의 CPython 3.11 이상 가상 환경에서 `python -m pip install --require-hashes --only-binary=:all: -r tools/requirements-ci.txt`를 실행하세요. 버전을 올릴 때 직접·전이 의존성의 PyPI 휠 SHA-256을 함께 갱신하고 양쪽 OS의 설치를 확인합니다.

## 게시와 검증 단위

| 산출물 | 게시 도구·선택값 | 검증 기준 |
|---|---|---|
| Windows 일반 런처 | `dotnet publish src/UeDtLauncher/UeDtLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` | 게시 EXE의 `--build-info`, 같은 후보의 기능 시험 |
| Windows 개발자 런처 | 위와 같은 RID에 `-p:LauncherEdition=Developer`. 일반 및 개발자 출력을 서로 다른 `-o` 경로로 지정 | 컴파일 에디션, 에디션별 portable ZIP과 관리형 MSI의 runtime-host 검증 |
| Linux portable | `bash scripts/publish-linux-x64.sh Release publish/linux-x64 --portable-archive` | archive·해시, 게시본 설치기와 실제 CLI의 [설치 확인](../clients/linux.md) |
| Windows/Linux Agent | `dotnet publish src/UeDtLauncher.Agent/UeDtLauncher.Agent.csproj -c Release -r <RID> --self-contained true` | IPC·서비스 계정 구분, 동일 후보의 관리형 시험 |
| Linux DistributionServer와 번들 | [번들 제작](../operations/server.md#번들-제작)의 별도 다중 파일 게시본 | ELF와 glibc 기준·번들 SHA-256·소스 커밋 |
| Launcher 업데이트 ZIP | [런처 업데이트 발행](../operations/release.md#런처-업데이트-발행) | 같은 커밋의 에디션 파일·서명·해시 및 이전 정상판 복구 |
| MSI·RPM | [설치본 제작](../clients/managed.md#설치본-제작) | `package-result.json`의 해당 실행 파일, 내장 파일 해시와 서명. 실제 설치·제거 시험 별도 |

Windows와 Linux의 제품 빌드 결과는 각 OS의 기능·게시·E2E 증거로 기록합니다. 로컬 합성 환경에서는 시험용 자료와 실제 제품 산출물을 격리합니다. [GitHub build workflow](../../.github/workflows/build.yml)

Windows Release 게시본과 로컬 설치기 빌드는 에디션별 portable ZIP을 제공합니다. **빌드 담당 / 저장소 루트의 Windows PowerShell**에서 로컬 산출물을 만들 수 있습니다.

```powershell
# 이 PC에 맞게 바꿀 값
$version = '1.2.3'
$output = '.\artifacts\windows-installer'
Get-Location
Get-Item -LiteralPath .\scripts\build-windows-installer.ps1
$general = .\scripts\build-windows-installer.ps1 -Version $version -ArtifactsRoot $output -Edition General
$developer = .\scripts\build-windows-installer.ps1 -Version $version -ArtifactsRoot $output -Edition Developer
$general.portableZip, $developer.portableZip | Get-FileHash -Algorithm SHA256
```

`launcher-win-x64.zip`에는 일반 EXE, `launcher-win-x64-developer.zip`에는 개발자 EXE가 루트에 하나씩 들어갑니다. SHA-256을 같은 폴더의 `.sha256`과 대조하세요. 실패 시 터미널에서 실패한 빌드·패키징 단계를 확인합니다. 로컬 산출물은 서명 없는 개발 빌드이며 공식 산출물은 서명과 타임스탬프를 검증한 EXE를 ZIP에 담습니다.

- **정상 결과** — 게시본의 버전과 에디션이 의도한 값이고 기능 시험이 같은 후보에서 통과합니다.
- **안 되면** — 실패한 빌드·패키징 단계와 게시 경로를 확인하고 기존 증거를 보존합니다.

## E2E와 운영 증거

| 대상 | 진입점 |
|---|---|
| 서명 HTTPS 배포 | `bash tools/test-distribution-e2e.sh <서버-exe> <런처-exe> <nginx-exe>` |
| 요청 서명 HTTP와 관리형 Agent | `tools/test-intranet-auth.py`의 게시 server/launcher/agent와 nginx 입력 |
| Windows·Linux portable 설치 위치 전환 | `tools/test-intranet-auth.py --install-location-proof`와 해당 OS에서 게시한 일반·개발자 런처. 서명된 버전별/단순 폴더의 중단, 재개, 새 프로세스 조회, 원본 보존을 확인합니다. |
| Windows·Linux portable 런처 자체 업데이트 | `tools/test-launcher-self-update.py --ci-reject --observe-status`로 서명 교체, 준비·적용 상태, 시작 확인, 후보가 시작 중 종료됐을 때 직전 정상판 재시작을 확인합니다. CI는 고정 필드 요약만 7일 보관합니다. |
| 승격·보존과 백업·복원 | `tools/test-release-promotion.py`, `tools/test-release-retention.py`, `tools/test-distribution-maintenance.py` |
| 파일 권위 저장소 경계 | [AuthorityHarness](../../tools/AuthorityHarness/PLATFORM.md)의 플랫폼 suite |
| Windows 개발 PC 시험 | [Windows Lab](windows-lab.md) |
| Rocky 서버 합성 시험 | [Docker 재현](../../tools/docker/prod-server/README.md) |
| 성능 재현 | [성능 측정 절차](#성능-측정) |

제품 변경 후 환경·설정·커밋·파일 해시가 고정된 게시본으로 재검증합니다. 시험 경로, 입력, 테스트 수, 실패·미실행과 차단 조건을 기록하세요. 직접 GUI 수용은 [후보별 체크리스트](../operations/operational-acceptance.md#gui-수용-체크리스트)와 대조합니다. [운영 인수](../operations/operational-acceptance.md)에는 대상 서버와 PC의 실측 결과를 기록합니다.

승격 시험의 명령 실패는 CI 콘솔에서 고정 단계 ID, 하위 프로세스 종료 코드, 실행 대상과 게시 형태, 오류 분류로 확인합니다. 첫 `list`에서 진단 보고서와 대조가 되면 저장소 내부 단계도 고정된 이름으로 표시합니다. 프로세스 시작 실패나 타임아웃은 종료 코드를 `unavailable`로 표시합니다.

원시 stdout/stderr는 시험의 비공개 루트에서 확인합니다. 자격 발급 출력은 파일에 기록하지 않습니다.

Windows 호스팅 러너에서는 로컬 고정 NTFS를 확인한 실행별 폴더를 `UE_DT_CI_NTFS_ROOT`로 지정합니다. .NET 테스트, 게시 readiness·headless, 승격·보존·Catalog 조회·런처 자체 업데이트 증명의 비공개 저장소에 이 폴더를 사용합니다. 게시 바이너리와 허용된 요약 파일은 기존 위치에 둡니다. [GitHub 러너 작업공간의 ReFS 전환 공지](https://github.com/actions/runner-images/issues/15315)

headless 오프라인 유지보수 증명은 원본·복원·백업의 권위 HEAD와 DB 파일 부재를 검사합니다. `upload-status`에서 원자 JSON 쓰기 임시 파일명과 정확히 일치하고 원래 JSON 이름에 DB 패턴이 없는 일반 파일은 JSON 쓰기 잔여로 판별합니다.

- **정상 결과** — 각 실행의 환경, 후보 SHA, 입력과 판정이 결속된 증거가 남습니다.
- **안 되면** — 실패 또는 미실행 단계와 원시 로그를 보존하고 대상 환경에서 다시 실행합니다.

## 공식 릴리스 게이트

공식 릴리스 태그는 `launcher-vMAJOR.MINOR.PATCH` 형식입니다. 숫자에 선행 0을 붙이거나 접미사를 붙이면 기능 검사와 서명 자격 확인 전에 중단합니다. 검증한 버전은 MSI와 RPM 빌드에 동일하게 전달하며 SBOM 생성기는 두 패키지 job에서 고정 버전을 사용합니다.

서명 자격 확인과 Windows/Linux 패키지 job은 GitHub의 `release-signing` 환경 승인을 거칩니다. 저장소 관리자는 이 환경에만 서명 비밀을 등록하고, 실행 전에 태그가 환경 배포 정책에 허용되는지 확인합니다.

공식 RPM job은 서명과 payload 검증을 마친 뒤 빌드 시점의 `SHA256SUMS.txt`를 제거합니다. 서명된 RPM과 검증 메타데이터로 SBOM을 생성하고 같은 바이트로 SBOM을 검증한 뒤 최종 체크섬을 작성하고 대조합니다.

Windows PFX 방식은 승인된 서명 전용 Windows 계정의 개인 저장소에서 실행합니다. `build-signed-windows-installer.ps1`은 작업 중 생성한 PFX와 가져온 인증서 및 개인 키를 성공·실패 시 정리합니다. 기존 인증서가 설치된 서명 호스트에서는 회사 정책으로 관리하는 인증서를 지정해 `build-windows-installer.ps1 -OfficialBuild`를 실행합니다. Windows `BUILD-INFO.txt`와 Linux `dotnet-sdk.txt`에 실제 SDK가 기록되며, 패키지 폴더를 옮긴 뒤 그 위치에서 `SHA256SUMS.txt`를 검증합니다.

개발 PC에서 비서명 번들과 portable ZIP을 만들 때는 [회사 빌드 안내](../operations/company-build.md)를 따릅니다.

[release workflow](../../.github/workflows/release.yml)는 같은 커밋의 기능 검증과 서명·패키지·SBOM·attestation을 연결합니다. 안정 릴리스는 동일 후보로 증거를 확인합니다. Windows 공식 빌드는 코드서명·타임스탬프·MSI 내장 파일 검증을 요구합니다.

Linux는 기본·개발자 RPM의 exact 버전 의존성, 파일 소유권·payload 해시·서명을 확인합니다. 릴리스 파일과 검증 로그는 해당 실행의 정확한 결과 경로로 대조하세요. [설치본·CI 계약](engineering-contracts.md#에디션설치본ci)

- **정상 결과** — 동일 소스의 기능·서명·패키지 검증과 최종 체크섬 대조가 통과합니다.
- **안 되면** — 태그, 서명 환경 승인과 해당 실행의 정확한 결과를 확인한 뒤 게시를 보류합니다.

## 성능 측정

- 같은 호스트·게시 형식·데이터에서 준비 한 번, 측정 세 번의 중앙값을 기록합니다. 각 실행은 독립 설치·상태 폴더를 사용합니다. OS 캐시 조건과 프록시 지연을 기록합니다.
- 1,000개 4KiB 파일, 10개 8MiB 파일, 혼합 데이터에서 최초·변경 없음·다음 버전·손상 복구를 따로 측정합니다. 버전 간 재사용 구간은 결정적으로 만듭니다.
- 런처 시작 비용을 포함한 전체 시간과 단계 시간을 구분합니다. 워커 시간의 합계는 전체 경과 시간과 합치지 않습니다. 네트워크 바이트, 캐시 재사용, 누락과 실패를 기록하고 계측 불가 값은 null로 남깁니다.
- 서버에서는 직접 API와 nginx, 인증 경로와 동시 수를 구분합니다. 공유 CI 시간을 성능 게이트로 사용하지 않습니다.

### 격리된 재현 명령

Python3.11+와 psutil이 필요합니다. publish 출력 경로는 자신의 빌드에 맞춥니다. output은 존재하지 않는 새 경로만 허용하며 raw 데이터·로그·키·DB는 커밋하지 않습니다.

```text
python -m unittest discover -s tools -p "test_benchmark*.py"
python tools/benchmark-launcher-performance.py --launcher publish/client/UeDtLauncher.exe --server publish/server/UeDtLauncher.DistributionServer.exe --output publish/perf-run
python tools/benchmark-distribution-api.py --server publish/server/UeDtLauncher.DistributionServer.exe --config publish/perf-run/server.json --output publish/perf-api
python tools/benchmark-intake-performance.py --server publish/server/UeDtLauncher.DistributionServer.exe --launcher publish/client/UeDtLauncher.exe --fixture publish/perf-run/server/incoming/large-1.0.0 --output publish/perf-intake
```

런처 벤치마크의 `results.json`은 서버가 정상 종료 시 기록한 허용 목록의 계측을 `serverMetrics.gracefulShutdownAggregate`에 담습니다. 이전 완료 보고서에 이 필드가 없으면 재집계 도구는 같은 실행 폴더의 `server.log`를 읽습니다. 종료 계측이 없으면 결과에 null을 기록합니다.

비교용 클라이언트 실행은 `--download-concurrency 1 --hash-concurrency 1 --no-reuse`를 추가합니다. `--corrupt-source-record`는 이 새 테스트 루트의 이전 기록만 null로 바꿔 다운로드 fallback을 확인하는 결함 주입 옵션입니다. 각 실행은 고유한 테스트 서버 루트를 만들고 자신이 시작한 프로세스만 종료합니다. 동일 output으로 재실행하지 않습니다.

- **정상 결과** — 준비 한 번과 측정 세 번의 입력·실패를 재현할 수 있습니다.
- **안 되면** — 다른 실행의 출력과 섞지 말고 측정 조건 및 누락을 기록합니다.
