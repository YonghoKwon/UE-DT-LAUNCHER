# Windows 시험 배포 서버 실습

Windows 개발 PC에서 서버를 띄우고, 다른 PC에서 Unreal 패키지의 첫 설치·업데이트·권장 버전 변경을 확인합니다. 같은 PC의 루프백에서 시작한 뒤 테스트 Wi-Fi 또는 LAN으로 옮깁니다. 시험 키와 시험 빌드를 사용하세요. WIN-LAB은 요청을 서명하며 테스트 LAN의 HTTP 전송 내용은 평문입니다.

## 1. .NET SDK와 GitHub 소스 ZIP 준비

회사 개발 PC 시험에는 Windows x64 **.NET 8 SDK**와 GitHub 소스 ZIP을 사용했습니다. SDK가 없으면 조직에서 승인한 공식 Windows x64 SDK 설치본을 실행합니다. Windows PowerShell을 다시 열고 `dotnet --list-sdks`에서 SDK가 보이는지 확인합니다. [Microsoft .NET 8 SDK 다운로드](https://dotnet.microsoft.com/download/dotnet/8.0)

저장소의 빌드 타깃은 .NET 8이며 Microsoft 지원은 2026년 11월 10일에 종료됐습니다. [Microsoft 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

GitHub 저장소의 **Code → Download ZIP**에서 받은 파일을 풀어 `UeDtLauncher.sln`이 있는 폴더를 엽니다. 아래 예시에서는 다운로드한 파일명에 맞춰 `$SourceZip`과 압축 해제된 폴더명을 지정합니다. 준비와 서버 운영은 같은 PowerShell 창에서 진행합니다.

```powershell
$SourceZip = "$env:USERPROFILE\Downloads\UE-DT-LAUNCHER-main.zip"
$Assets = Join-Path $env:LOCALAPPDATA ('UE-DT-WinLab-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $Assets | Out-Null
Expand-Archive -LiteralPath $SourceZip -DestinationPath $Assets
Set-Location -LiteralPath "$Assets\UE-DT-LAUNCHER-main"
dotnet --list-sdks

dotnet publish src/UeDtLauncher.DistributionServer -c Release -r win-x64 --self-contained true -o "$Assets\server"
if ($LASTEXITCODE -ne 0) { throw '서버 게시 실패' }
dotnet publish src/UeDtLauncher -c Release -r win-x64 --self-contained true -o "$Assets\launcher"
if ($LASTEXITCODE -ne 0) { throw '런처 게시 실패' }

$Lab = Join-Path (Get-Location).Path 'tools\windows-lab\WindowsLab.cmd'
$Server = Join-Path $Assets 'server\UeDtLauncher.DistributionServer.exe'
$Win = Join-Path $Assets 'launcher\UeDtLauncher.exe'
$CaddyZip = Join-Path $Assets 'caddy_2.11.9_windows_amd64.zip'
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/caddyserver/caddy/releases/download/v2.11.9/caddy_2.11.9_windows_amd64.zip' -OutFile $CaddyZip -ErrorAction Stop
```

정상 출력은 두 게시 폴더의 EXE와 공식 Caddy ZIP입니다. 회사 PC의 `curl.exe`가 HTTPS 다운로드에서 코드 35 또는 `CRYPT_E_NO_REVOCATION_CHECK`로 실패했을 때 위 PowerShell 명령은 성공했습니다. 두 방식이 막히면 승인된 PC에서 같은 공식 ZIP을 받아 반입합니다. `Start`가 ZIP과 실행 파일의 SHA-256을 검증합니다.

## 2. 이 PC에서 루프백 연습

```powershell
$Root = Join-Path $Assets 'loopback'
& $Lab Start -Root $Root -Address 127.0.0.1 -ServerExe $Server -LauncherExe $Win -CaddyZip $CaddyZip
curl.exe --noproxy '*' -sS -o NUL -w '%{http_code}' 'http://127.0.0.1:18080/api/v1/catalog'
& $Lab Status -Root $Root
```

Caddy의 공개 주소는 `http://127.0.0.1:18080`이고 서버의 18500은 루프백입니다. 미등록 요청의 Catalog **401**과 두 프로세스를 확인합니다. 루프백 연습에는 방화벽 변경이 필요 없습니다.

## 3. Wi-Fi/LAN에 새 시험 서버 만들기

개발 PC에서 `Get-NetIPConfiguration`으로 연결된 시험 Wi-Fi 또는 유선 어댑터의 IPv4를 확인합니다. 아래 `192.0.2.10`을 그 주소로 바꾸세요. 루프백 서버를 멈춘 뒤 새 root로 시작합니다. root에는 origin과 서명키가 저장되므로 주소를 바꿀 때마다 새로운 시험 root를 사용합니다.

```powershell
& $Lab Stop -Root $Root
$LabIp = '192.0.2.10'
$Root = Join-Path $Assets 'lan'
& $Lab Start -Root $Root -Address $LabIp -ServerExe $Server -LauncherExe $Win -CaddyZip $CaddyZip
& $Lab Status -Root $Root
```

다른 PC에서 `Test-NetConnection 192.0.2.10 -Port 18080`을 실행해 `TcpTestSucceeded : True`를 확인합니다. 개발 PC가 연결을 받아야 하면 관리자에게 `Start`가 출력한 Private 프로필 방화벽 명령을 전달합니다. 허용 주소는 시험 대상 PC로 제한하고, 사용한 규칙 이름을 기록합니다. 백엔드 18500은 루프백에 둡니다.

## 4. 일반 런처 ZIP을 보내고 대상 PC 등록

개발 PC에서 자체 포함 게시 폴더를 ZIP으로 만듭니다. 대상 PC 두 대에 같은 실행 파일 묶음을 보내고, 설정과 요청 인증키는 PC마다 준비합니다.

```powershell
Add-Type -AssemblyName System.IO.Compression.FileSystem
$ClientZip = Join-Path $Assets 'launcher-win-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory("$Assets\launcher", $ClientZip, [IO.Compression.CompressionLevel]::Optimal, $false)
```

대상 PC에서는 받은 ZIP을 새 폴더에 풉니다. 아래 `lab-pc01`을 이 PC의 고유 시험 이름으로 지정하세요. 두 번째 PC는 예를 들어 `lab-pc02`를 사용합니다.

```powershell
$Client = Join-Path $env:LOCALAPPDATA ('UE-DT-WinLab-Client-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
Expand-Archive -LiteralPath .\launcher-win-x64.zip -DestinationPath $Client
Set-Location -LiteralPath $Client
$ClientId = 'lab-pc01'
.\UeDtLauncher.exe enroll prepare --name $ClientId --key-id "$ClientId-key" --client $ClientId --output .\enroll --storage portable | Out-Host
if ($LASTEXITCODE -ne 0) { throw '등록 요청 준비 실패' }
```

`lab-pc01.enroll.json`만 개발 PC로 보내세요. 개인키는 생성한 PC에 둡니다. 개발 PC에서는 전달받은 파일을 예시의 `$Assets\enroll` 아래에 두고, 대상 PC가 실제 사용하는 IPv4로 `192.0.2.21`을 바꿉니다.

```powershell
$Project = 'lab-demo'
$ClientId = 'lab-pc01'
& $Lab Add-Client -Root $Root -Enrollment "$Assets\enroll\$ClientId.enroll.json" -CredentialName $ClientId -ClientAddress 192.0.2.21 -Project $Project -ClientKind WindowsClient
```

준비 단계의 `--name`·`--client`, `-Enrollment`가 가리키는 파일명, `-CredentialName`의 등록 이름을 맞춥니다. 기존 등록 이름은 재사용하지 않습니다. 이름이 어긋나 `authentication-failed`가 표시되면 새 이름과 새 키로 준비부터 다시 등록합니다.

`Start` 때 선택한 root의 `client-lab-pc01`에서 `launcher.config.json`과 공개 PEM을 대상 PC의 런처 폴더로 보냅니다. 두 번째 PC에는 해당 PC용 공개 묶음을 보냅니다. 보내는 방법은 신뢰된 파일 전달 경로를 사용합니다.

## 5. Unreal v1과 v2 준비·게시

Unreal에서 두 버전을 각각 패키징합니다. 각 빌드의 `Windows` 폴더 안에 `Engine/`, 프로젝트 폴더 및 실행 파일이 들어 있어야 합니다. 기존 ZIP에 이 파일들이 최상위에 바로 나타나면 [새 Windows 폴더에 풀어서 다시 묶기](../reference/feature-workflow.md#ue-패키지-zip-준비)를 따릅니다.

예시의 `$PackagePath`를 첫 빌드의 `Windows` 폴더로 바꿉니다. `$Entry`는 그 폴더 기준 실행 파일입니다. v2에는 두 번째 빌드 경로(예: `C:\UE-Test\UE-v2\Windows`)와 `2.0.0`을 사용합니다. 매번 새 버전과 새 ZIP 이름을 사용하세요.

```powershell
$PackagePath = 'C:\UE-Test\UE-v1\Windows'
$Version = '1.0.0'
$Entry = 'Demo.exe'
$Zip = Join-Path $Assets "Demo-$Version.zip"
$PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
[IO.Compression.ZipFile]::CreateFromDirectory($PackagePath, $Zip, [IO.Compression.CompressionLevel]::Optimal, $true)
& $Lab Publish -Root $Root -Zip $Zip -Project $Project -Version $Version -PayloadRoot Windows -EntryPoint $Entry
```

서버가 검사를 마칠 때까지 `list`로 접수 상태를 봅니다. 이번 ZIP의 작업 ID와 `pending`을 확인한 뒤 `$JobId`를 바꿔 검사·승인합니다. 이어서 현재 revision을 읽고 승격합니다. v2에서도 이번 작업의 ID로 반복합니다.

```powershell
$ServerConfig = Join-Path $Root 'server.json'
$Track = @('--project-id',$Project,'--environment','prod','--channel','stable','--platform','windows-x64')
& $Server list --config $ServerConfig
$JobId = 'LIST에서-확인한-작업-ID'
& $Server inspect $JobId --config $ServerConfig
& $Server approve $JobId --config $ServerConfig
if ($LASTEXITCODE -ne 0) { throw '승인 실패' }
$current = (& $Server promotion inspect @Track --config $ServerConfig | ConvertFrom-Json)
& $Server promote @Track --version $Version --expected-revision $current.revision --reason 'Windows lab' --config $ServerConfig
```

v1을 승격한 뒤 6절의 첫 설치·실행을 끝냅니다. 그 다음 이 절로 돌아와 v2를 게시·승인·승격합니다. 회수 안내를 시험하려면 v2 실행을 끝낸 뒤 현재 revision을 다시 읽고 위 승격 명령의 버전을 `1.0.0`으로 지정합니다.

## 6. 대상 PC에서 확인하고 정리

첫 승격 후 대상 PC의 런처 폴더에서 실행합니다.

```powershell
.\UeDtLauncher.exe doctor --online --config .\launcher.config.json | Out-Host
.\UeDtLauncher.exe gui --config .\launcher.config.json
```

1. v1 추천에서 **설치**를 누릅니다. 설치가 끝나면 앱이 실행되고, 앱을 종료하면 실행 버튼과 화면이 자동으로 돌아옵니다.
2. v2가 승인·승격되면 **상태 확인**으로 새 추천을 읽고 **업데이트**를 누릅니다. 첫 설치에서는 압축을 푼 파일을 받고, 업데이트에서는 경로·크기·해시가 같은 파일을 복사·검증합니다. 나머지 파일을 내려받습니다.
3. v1을 다시 승격한 뒤 **상태 확인**을 누릅니다. 권장 버전 변경 안내와 v1을 확인합니다. 재승격은 관리자의 추천 변경입니다.

아래는 합성 시험 화면이며 캡처 파일 도입 커밋은 `f55f31c`입니다.

![합성 프로그램의 권장 버전 변경 안내와 실행 버튼](../images/windows-test-server/recommendation-change.png)

회사 개발 Windows PC의 시험에서는 실제 Unreal 패키지(압축 해제 약 1.72 GB)를 다른 PC 두 대에서 설치·실행했습니다. 이 절에서는 PC마다 설치·실행 여부와 확인한 버전을 기록하세요. 회사 Linux 운영 서버의 인수는 [운영 및 이관 가이드](../reference/commercial-deployment.md)를 따릅니다.

개발 PC에서 `& $Lab Stop -Root $Root` 뒤 `& $Lab Status -Root $Root`로 두 PID가 비었는지 확인합니다. 관리자가 시험 전용 방화벽 규칙을 추가했다면 같은 규칙만 회수합니다. 필요한 시험 로그를 보관하고 시험 데이터와 키는 조직 절차대로 정리합니다.

## 막히는 지점

| 증상 | 확인할 것 |
|---|---|
| Caddy 다운로드 코드 35 | 1절의 `Invoke-WebRequest`. 반입한 ZIP이면 `Start`의 SHA-256 검증까지 확인합니다. |
| 다른 PC가 연결되지 않음 | 서버의 Wi-Fi/LAN IPv4, 새 root의 origin과 포트 18080, 대상 IP에 대한 Private 방화벽 허용을 대조합니다. |
| `authentication-failed` | 등록용 JSON과 `--name`·`--client`·`-CredentialName`, 대상 PC의 실제 IP를 대조합니다. 이름 불일치가 있었다면 새 이름과 키로 재등록합니다. |
| payload root 또는 실행 파일 오류 | ZIP 첫 수준의 `Windows/`와 그 안의 상대 실행 경로를 확인합니다. |
| 진단은 통과하지만 설치할 버전이 없음 | 승인 뒤 명시 승격까지 했는지 확인합니다. |

나머지 옵션은 [WindowsLab 도구 레퍼런스](../reference/windows-lab/README.md)를 참고하세요.
