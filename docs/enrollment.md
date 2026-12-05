# PC 등록

> **이 PC에 맞게 바꿀 값**
>
> PC 이름과 승인 트랙·역할, 승인 채널에서 받은 같은 에디션의 런처와 `company-enrollment.json`, 사용자 작업·설정 폴더를 준비합니다. 운영자는 실제 요청 받은 편지함, 현재 서버 EXE·JSON, 승인된 PC 접속 주소 또는 CIDR을 확인합니다.

**처음 등록하는 PC**는 [Windows 런처 배치](clients/windows.md#시작과-바로가기) 또는 [Linux 런처 설치](clients/linux.md#설치와-실행)부터 시작합니다. 실행할 계정에서 Windows의 `Get-Location`, `Get-PSDrive -PSProvider FileSystem` 또는 Linux의 `pwd`, `id -un`, `command -v UeDtLauncher`로 작업 위치를 확인합니다. Windows [바로가기 조회](clients/windows.md#시작과-바로가기) 또는 Linux `readlink -f`로 이미 배치된 실행 파일을 확인할 수 있습니다.

서버가 준비된 뒤 PC 사용자는 자신이 쓰는 실행 환경에서 요청 인증키를 만들고, 서버 운영자는 공개 요청의 출처·접근 주소·트랙을 확인합니다. 이 절차는 schema 3 요청 서명용입니다. 기존 HTTPS/Bearer 배치는 기존 설정과 인증을 사용합니다. 요청 서명 HTTP의 본문은 평문입니다.

| 상황 | 등록 방법 |
|---|---|
| Windows 또는 Linux portable 1대 | [승인 프로필과 마법사](#portable-등록) |
| 여러 PC 또는 관리형 | [일괄 등록](#일괄-등록) |
| 개별 보호 설정의 수동 구성·키 교체 | [직접 등록과 키 교체](#직접-등록과-키-교체) |

**서버 운영자 / Linux 서버 Bash**는 아래 서버 명령을 실행할 터미널에서 현재 게시본과 설정 경로를 지정합니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
readlink -f -- "$server"
ls -l -- "$server" "$config"
```

## Portable 등록

준비와 요청 생성은 PC에서 보통 5분, 등록 확인은 승인 후 보통 1~3분 걸립니다. 관리자의 승인 대기 시간은 별도입니다. CLI의 준비·확인·초기화는 같은 PC·계정에서 실행하며, 같은 셸의 앞 단계에서 지정한 값을 사용합니다.

**1. 배포 관리자**는 승인 채널로 같은 에디션의 런처와 `company-enrollment.json`을 전달합니다. 프로필이 없으면 [서버에서 재생성](operations/server.md#등록-프로필과-pc-관리)합니다. 일반 에디션의 기본값은 `general`과 `prod/stable`입니다. 개발자용은 승인된 초기 트랙과 `developer`를 사용합니다. Windows는 파일을 EXE 옆에 놓고, Linux는 실행 파일 옆에 둔 뒤 `--profile`로 지정합니다. `✅ 프로필 준비` 또는 `❌ 프로필 없음`을 확인합니다.

**2. 이름 확인**은 운영자 콘솔 **21 PC 이름 확인**에서 합니다. 이름은 1~128자이며 첫 글자는 영문 또는 숫자입니다. 이후 영문·숫자·점·밑줄·하이픈을 쓸 수 있습니다. 이미 사용 중이거나 폐기된 이름은 쓸 수 없습니다. 예를 들어 `company-pc01`을 썼다면 새 요청에는 `company-pc01b`처럼 다른 이름을 배정합니다.

**Windows 실제 실행 사용자 / 런처**. 관리자 배치 후 평소 사용할 계정으로 로그인합니다. 같은 에디션의 프로필을 EXE 옆에 둡니다. **이 PC 등록**에서 배포 대상을 확인하고 **프로필 발급 출처 확인**에서 서명 키와 지문을 대조합니다. **1 요청 만들기**에서 운영자가 배정한 PC 이름을 입력해 **등록 요청 만들기**를 누릅니다. **2 관리자에게 전달**에서 이름을 확인하고 **공개 요청 파일 만들기**를 누릅니다. **요청 파일 경로 복사**로 `.enroll.json`의 위치를 찾고 해당 파일을 운영자에게 전달합니다. 창을 닫았다가 열면 저장된 요청으로 이어집니다. 이 계정의 LocalAppData에 키와 마법사 설정을 저장합니다. 다른 관리자 계정에서 시작한 요청은 그 계정에 결속됩니다. 표준 사용자는 자신의 이름으로 다시 등록합니다.

**Windows 실제 실행 사용자 / PowerShell**. CLI로 등록하려면 [현재 경로 확인](clients/windows.md#시작과-바로가기)에서 EXE, LocalAppData, TEMP 위치를 확인하고 이 사용자에게 쓰기 권한이 있는 작업 폴더를 지정합니다. 준비와 완료를 같은 계정에서 실행합니다.

```powershell
# 이 PC에 맞게 바꿀 값
$Launcher = 'E:\DT\Launcher\UeDtLauncher.exe'
$Profile = 'E:\DT\Launcher\company-enrollment.json'
$UserWork = 'E:\DT\UserSetup'
$PcName = 'demo-pc'
# 등록 요청 만들기
$RequestFolder = Join-Path $UserWork 'enrollment'
& $Launcher enroll prepare --profile $Profile --name $PcName --output $RequestFolder | Out-Host
```

**Linux 사용자 / 런처를 설치한 같은 계정의 Bash**. [설치 단계](clients/linux.md#설치와-실행)에서 지정한 실행 폴더, 프로필, 설정 경로를 사용합니다. 다른 터미널을 열었다면 아래 값을 실제 경로에 맞게 다시 지정합니다.

```bash
# 이 PC에 맞게 바꿀 값
install_dir="$HOME/uedt/launcher"
profile="$install_dir/company-enrollment.json"
config="$HOME/uedt/pc/launcher.config.json"
pc_name=demo-pc

launcher="$install_dir/UeDtLauncher"
request_dir="$config.enrollment"
ls -l -- "$launcher" "$profile" &&
  "$launcher" enroll prepare --profile "$profile" --name "$pc_name" --output "$request_dir"
```

표시된 `.enroll.json` 한 개만 운영자에게 전달합니다. 개인키와 `enrollment-session.json`은 등록한 PC에 보관합니다. 출력 경로 충돌 시 이전 요청을 보존하고 새 폴더를 지정하세요. CLI 완료 시 같은 폴더의 세션 파일을 사용합니다.

**운영자 / Linux 서버 Bash**. [현재 서버 게시본](operations/server.md)을 사용하는 터미널에서 요청과 실제 PC의 허용 주소를 확인합니다. 관측 주소는 NAT·중계 주소일 수 있습니다.

```bash
"$server" console --config "$config"
```

1. 운영 계정이 관리하는 `~/uedt-enroll`에 받은 `*.enroll.json`을 복사합니다. 다른 폴더를 쓰려면 서버 JSON의 `consoleEnrollmentInbox`에 절대 경로를 지정합니다.
2. **14 신규 PC 등록**은 등록 ID, PC 이름, 보고 IP와 수신 추정 시각을 최신순으로 표시합니다. 시각은 서버 파일 수정 시각(UTC)입니다. 번호를 입력하거나 Enter로 1번을 선택합니다. `0`은 메뉴로 돌아갑니다. 파일의 전체 경로를 직접 입력할 수도 있습니다. 목록이 비어 있으면 빈 줄로 돌아갑니다.
3. 별도로 검증한 IP/CIDR와 다운로드·실행 트랙을 입력합니다. 현재 공개된 트랙의 번호나 `project:environment:channel`을 쉼표로 이어 입력합니다. `ue-dt-launcher:prod:stable`은 기본 포함되며, 빼려면 다른 트랙과 함께 `-launcher`를 입력합니다. 예를 들어 `1,-launcher`를 입력하면 1번 트랙을 부여합니다. 공개 트랙이 하나면 Enter로 1번을 선택하고, 그 외에는 Enter로 런처 트랙만 선택합니다. 공개 전 트랙도 직접 입력할 수 있습니다.
4. **1 다운로드·실행**은 Enter로 선택합니다. 승인된 개발자 PC에서 FTP 없이 `publish-package`로 올리게 하려면 **2 승인된 개발자 PC 업로드 추가**를 선택합니다. 등록 요약에서 키 SHA-256과 허용 IP/CIDR, 다운로드·실행 및 업로드 트랙을 대조하고 `y`를 입력합니다.

등록이 완료되면 받은 편지함에서 선택한 파일을 그 안의 `done/`으로 옮깁니다. 보관 이름에는 요청 SHA-256이 포함되며 기존 파일은 덮어쓰지 않습니다. 경로에 심볼릭 링크나 접합점이 있으면 선택할 수 없습니다. 받은 편지함 밖에서 직접 선택한 파일은 원래 위치에 둡니다.

**등록 완료 · 파일 보관 필요**가 나오면 표시된 경로와 폴더 권한을 확인하세요. 받은 편지함에 남은 원래 파일은 같은 주소와 권한으로 미리보기와 확인을 반복해 보관을 재시도할 수 있습니다. 활성 키와 정책이 요청과 일치하면 **이미 등록됨**으로 표시합니다. 요청 해시가 기록돼 있으면 대조하고, 기록이 없으면 해시를 저장한 뒤 보관합니다. 동시 교체로 메시지에 이동한 파일의 경로가 표시되면 최초 요청과 대조하세요.

직접 CLI를 쓸 때는 출력된 fingerprint를 같은 인수의 확인 명령에 전달합니다. 단일·폴더 등록에서 런처 트랙은 기본으로 포함됩니다. 다른 트랙만 허용하려면 `--no-launcher-track`을 추가하세요. 기본으로 들어가는 런처 트랙은 다운로드·실행용입니다. 아래 주소는 문서용입니다.

```bash
args=(--request /dt/keys/enroll/demo-pc@192.0.2.44.enroll.json --address 192.0.2.44 --grant demo:prod:stable --config "$config")
"$server" client-enroll "${args[@]}" --dry-run
```

같은 Bash에서 아래 한 줄로 fingerprint를 입력합니다.

```bash
read -r -p '미리보기 fingerprint: ' fingerprint
```

```bash
"$server" client-enroll "${args[@]}" --confirm "$fingerprint"
```

**PC 사용자 / 처음 요청한 같은 PC와 계정**. 등록 완료 통보를 받고 GUI의 **전달 후 등록 확인**을 누르면 **3 등록 확인**이 시작됩니다. CLI 사용자는 각 OS의 준비 단계에서 지정한 런처와 프로필, 요청을 생성한 폴더의 세션 파일을 사용합니다.

```powershell
# 이 PC에 맞게 바꿀 값
$ConfigName = 'launcher.config.json'
# 등록 확인 및 사용자 설정 저장
$Config = Join-Path $UserWork $ConfigName
$Session = Join-Path $RequestFolder 'enrollment-session.json'
& $Launcher enroll finish --profile $Profile --session $Session --output $Config | Out-Host
```

```bash
# 다른 터미널이면 준비 단계와 같은 절대 경로를 다시 지정합니다.
session="$request_dir/enrollment-session.json"
ls -l -- "$launcher" "$profile" "$session" &&
  "$launcher" enroll finish --profile "$profile" --session "$session" --output "$config"
```

서명된 Catalog 확인이 통과하면 설정과 진단 결과가 저장됩니다. Windows 바로가기 생성만 실패하면 등록 완료와 지원 ID가 함께 표시됩니다. 등록 확인이 실패하면 **진단 보고서 경로 복사**로 보고서 위치를 확인하세요. 운영자가 **13 등록 PC**에서 키·주소·정확한 트랙을 확인한 뒤 **등록 다시 확인**을 누르면 됩니다. 실패 보고서가 같은 요청에 속하면 창을 다시 열어도 3단계로 돌아옵니다. 새 요청을 만든 경우 2단계에서 해당 공개 요청 파일을 전달하세요. 확인 중 요청이 바뀌었다는 안내가 뜨면 창을 닫고 다시 열어 요청 파일과 승인 대상을 확인하세요.

### 요청 다시 만들기

1. 이름 오타나 트랙 변경을 알아차렸고 공개 요청 파일이 아직 만들어지지 않았다면 **요청 다시 만들기**에서 초안을 초기화한 뒤 새 이름을 입력합니다.
2. 공개 요청이 만들어졌다면 **전달 후 등록 확인**을 먼저 누릅니다. 승인 여부가 불확실하면 운영자가 현재 등록을 조회합니다. 이름 충돌 등으로 서버가 해당 요청을 거절했다면 콘솔 **14 신규 PC 등록** 또는 단일 `client-enroll --request`가 표시한 서버 서명 거절 결과를 받습니다.
3. **서버 거절 결과 입력**으로 같은 요청의 결과를 검증하고 **요청 다시 만들기**를 진행합니다. 승인된 요청이나 일치하는 거절 결과를 확인할 수 없는 요청은 기존 세션과 키를 사용합니다. 운영자는 오래된 대기 요청을 **20 대기 요청**에서 확인·정리할 수 있습니다. 대기 파일 삭제와 서명 거절 확인은 별도입니다.

CLI는 준비와 등록 확인에 사용한 프로필·세션·설정을 지정합니다. `enroll reset --profile <프로필> --session <세션> --output <설정> --rejection '<서버 거절 결과>'`를 사용한 뒤 새 이름으로 `enroll prepare`를 실행합니다. 공개 전 초안은 `--rejection` 없이 초기화할 수 있습니다.

### 완전히 새로 등록하는 경우

새 PC에서는 승인된 ZIP이나 설치 번들을 준비하고 새 이름을 배정받은 뒤 위 등록 순서를 따릅니다. 기존 PC에서 런처 폴더를 지우고 다시 등록하려면 DT와 런처를 종료한 뒤 런처 폴더를 먼저 보관합니다. Windows는 런처 폴더를 삭제해도 `%LOCALAPPDATA%\UE-DT Launcher\profiles\<hash>\`에 등록 설정이 남습니다. 같은 경로에 다시 풀면 기존 설정을 읽을 수 있으므로 새 런처 경로를 쓰거나, 기존 설정과 키를 보존한 채 별도 `--config` 경로를 지정합니다. Linux도 별도 설정과 세션 폴더를 사용합니다. 설치 파일과 UE 사용자 데이터를 지우지 않습니다. 새 등록과 다운로드·실행이 확인되면 운영자가 [옛 등록을 폐기](#주소-변경과-pc-폐기)합니다.

## 일괄 등록

**PC 관리자 / Windows 관리자 PowerShell**. 관리형 설치 및 보호된 설정 경로를 먼저 준비하고 PC마다 다른 ID와 키 ID를 사용합니다. Linux 관리형에서는 설치된 CLI와 `/etc/ue-dt-launcher/`의 보호된 경로를 사용합니다.

```powershell
.\UeDtLauncher.exe enroll prepare --name ue-dt-device --key-id demo-pc-v1 --client demo-pc --output .\enroll | Out-Host
```

**서버 운영자 / Linux 서버 Bash**. 출처를 확인한 공개 요청만 준비 폴더에 모읍니다. 관리자 확인 주소를 명시하려면 UTF-8 CSV에 `clientId,address` 헤더와 각 PC의 정확한 주소를 기록합니다. 예시 데이터는 `demo-pc,192.0.2.44/32`입니다.

```bash
args=(--from /dt/keys/enroll --grant demo:prod:stable --address-source file:/dt/config/enroll-addresses.csv --config "$config")
"$server" client-enroll "${args[@]}" --dry-run
"$server" client-enroll "${args[@]}"
```

모든 요청이 검사되고 새 키·권한이 기록됩니다. 정책 교체가 중간 실패하면 기존 인수로 다시 실행하여 같은 공개키를 재사용합니다. 충돌한 이름에 다른 키가 있으면 보존하고 등록 대상을 확인합니다.

**PC 관리자 / 처음 요청한 PC**. 승인된 배포 서명 공개키를 관리 설정 폴더에 배치한 뒤 등록을 완료합니다. 아래 origin은 문서용입니다.

```powershell
$cfg = Join-Path $env:ProgramData 'UE-DT Launcher\config'
.\UeDtLauncher.exe enroll finish --server-url http://updates.example.com --project-id demo --platform windows-x64 --credential-name ue-dt-device --signing-key-id release-1 --public-key "$cfg\release-public.pem" --output "$cfg\launcher.config.json" | Out-Host
```

```bash
sudo /opt/ue-dt-launcher/UeDtLauncher enroll finish --server-url http://updates.example.com --project-id demo --platform linux-x64 --credential-name ue-dt-device --signing-key-id release-1 --public-key /etc/ue-dt-launcher/release-public.pem --output /etc/ue-dt-launcher/launcher.config.json
```

관리형의 초기 진단은 Agent 반영까지 `deferred`일 수 있습니다. 반영 후 [관리형 점검](clients/managed.md)에 따라 서비스 계정의 인증 조회를 확인하세요. 사용자 portable CLI의 직접 등록은 `prepare`·`finish`에 `--storage portable`을 지정하고 사용자 소유의 공개키와 설정 경로를 사용합니다.

## 직접 등록과 키 교체

**PC 관리자 / Windows 관리자 PowerShell**에서 승인된 새 PC 이름과 키 ID로 공개 파일을 만듭니다. Linux 관리형은 `sudo /opt/ue-dt-launcher/UeDtLauncher credential keygen`과 Linux 경로를 사용합니다. Portable 키는 실행 사용자가 `--storage portable`로 생성합니다.

```powershell
.\UeDtLauncher.exe credential keygen --name ue-dt-device-next --key-id demo-pc-v2 --public-out .\demo-pc-v2-public.json | Out-Host
```

**서버 운영자 / Linux 서버 Bash**에서 출처와 지문을 확인한 공개 파일을 등록하고 실제 PC IP·릴리스 grant를 대조합니다.

```bash
"$server" client-key add --client demo-pc --public-key /dt/keys/enroll/demo-pc-v2-public.json --config "$config"
"$server" client-key list --config "$config"
```

PC는 위 `enroll finish`에서 새 저장 이름을 지정해 보호 설정을 준비합니다. 기존 파일을 교체할 때는 백업 후 명시적으로 `--force`를 사용합니다. 새 키 인증에 성공한 뒤 운영자가 이전 키만 폐기합니다.

```bash
"$server" client-key revoke --key-id demo-pc-v1 --config "$config"
```

키의 로컬 저장 이름과 서버 key ID는 다를 수 있습니다. 직접 등록·키 교체에 실패하면 [인증 오류](troubleshooting.md#연결과-권한)에서 Agent의 읽기 권한과 등록 상태부터 확인하세요.

## 주소 변경과 PC 폐기

**운영자 / Linux 서버 Bash**에서 `client list` 또는 콘솔 **13 등록 PC**로 현재 키, 주소와 권한을 확인합니다. `client list`의 **런처 트랙** 열에서 등록 PC의 런처 다운로드 권한을 확인합니다.

1. 콘솔 **13 등록 PC**에서 목록 번호를 입력합니다. 등록 ID로 선택할 때는 `id:<등록 ID>`를 입력합니다. 키가 여러 개면 같은 PC 아래 표시됩니다.
2. **허용 IP/CIDR 교체**는 현재 주소 전체를 입력한 IP 또는 CIDR 하나로 교체합니다. **트랙 추가**와 **트랙 제거**에는 정확한 `project:environment:channel`을 입력합니다. 새 트랙의 다운로드·실행 권한은 현재와 미래 버전에 적용되며, 기존 트랙의 버전 제한은 유지됩니다. 트랙을 제거하면 해당 업로드 권한도 미리보기에 표시한 뒤 함께 제거합니다. 업로드 부여는 [별도 승인](operations/release.md#선택형-서명-http-업로드)을 사용합니다.
3. 변경 전후의 주소·다운로드·업로드 권한을 대조하고 `y`로 확인합니다. 적용 직전에 정책이 바뀌었다면 다시 미리 봅니다. 적용 결과는 감사 기록에 남고 콘솔에 현재 상태가 표시됩니다.
4. 적용 도중 중단된 경우 콘솔 13번에서 같은 PC를 다시 선택합니다. 표시된 작업을 확인하고 `y`를 입력해 완료합니다. 주소 교체 후에는 새 주소에서 등록 PC의 온라인 진단을 확인합니다.

주소 교체는 기존 CLI에서도 실행할 수 있습니다. 아래 주소는 문서용입니다.

```bash
"$server" client list --config "$config"
"$server" client set-address --client demo-pc --address 192.0.2.45/32 --dry-run --config "$config"
"$server" client set-address --client demo-pc --address 192.0.2.45/32 --config "$config"
```

허용 주소 목록이 교체됩니다. 새 주소에서 온라인 진단을 확인합니다. PC를 폐기할 때는 아래 미리보기와 확인을 적용합니다.

```bash
"$server" client revoke --client demo-pc --dry-run --config "$config"
"$server" client revoke --client demo-pc --confirm --config "$config"
```

폐기는 해당 PC의 키·토큰을 영구 폐기하고 권한을 비활성화하며 감사 기록을 남깁니다. 중단되면 현재 게시본에서 동일한 관리 명령으로 완료한 뒤 서버 원복을 검토하세요.

## 기존 PC에 런처 트랙 추가

**운영자 / Linux 서버 Bash**에서 콘솔 **17 런처 트랙 일괄 추가**를 선택하거나 아래 명령을 실행합니다.

```bash
"$server" client add-launcher-track --dry-run --config "$config"
```

대상을 확인한 뒤 같은 Bash에서 아래 한 줄만 실행하고 승인합니다.

```bash
"$server" client add-launcher-track --config "$config"
```

대화형 명령에 표시된 추가 대상을 확인하고 `y`를 입력합니다. 기존에 런처 트랙이 있으면 버전 제한을 유지합니다. 등록 자격이 만료·폐기됐거나 권한 정책이 없는 PC는 제외 사유가 표시됩니다. 변경 직전에 정책이나 등록 상태가 바뀌면 명령을 다시 실행해 대상을 확인하세요. 변경한 PC마다 감사 기록이 남습니다. 적용이 중단됐다면 같은 명령이나 콘솔 17로 진행 중인 작업을 확인하세요. 완료 후 `client list`에서 런처 트랙을 확인합니다.
