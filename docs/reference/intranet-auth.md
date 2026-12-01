# 사내 HTTP + PC 요청 서명 설정

이 문서는 schema 3 `request-signature-v1`용이다. 기존 HTTPS/Bearer 설치는 그대로 유지되며 자동 이전하지 않는다. **HTTP 내용은 암호화되지 않는다.** 도청·실시간 중계 위험은 남고, 회사 운영 수용은 별도이다. 코드서명 인증서(MSI)와 무관한 기능이다.

2026-11-27 PROD-10 [로컬] 문서 대조. PROD-06B는 Rocky 8.4 합성 PC에서 dry-run 무변경, 키 4개 등록, 허용 2대 설치(각 2/2 파일 해시 일치), 폐기 401 및 새 키의 200을 관측했다. 회사 DHCP 변경, 서비스 계정 설치 및 회사 프록시는 미검증이다. [회사 T6/T8/T9](commercial-deployment.md#실환경-이관-체크리스트)

## A. 최초 준비 — 관리자 작업

서버 CLI 수명 관리: `client-key add ... --expires-at 2030-01-01T00:00:00Z`, `token-issue pc --expires-at ...`, `token-list`, `token-revoke-id --id 관리ID`. 생략하면 기존처럼 무기한이다. 새 자격 등록·실제 연결 성공 후 이전 자격을 폐기한다. 폐기·만료와 감사 이벤트는 HEAD 세대 하나에서 반영된다. 서버는 요청마다 같은 HEAD의 자격과 릴리스 색인을 확인한다. 정책 파일과 파일 저장소의 장애는 모두 503으로 응답하며 운영 계측에서는 원인을 구분한다. 관리 목록에는 token/hash를 출력하지 않는다. `maxApiRequestsPerSecond`/`maxConcurrentDownloads`는 기본 null(비활성), 명시한 양수 한도 초과는429/Retry-After다. 실제 HTTP 슬롯 반환·만료/audit 원자성의 로컬 검증과 회사 계정/프록시 인수를 구분한다.

### Portable PC 등록 마법사

배포 관리자는 승인된 사내 배포 경로로 런처와 `company-enrollment.json`을 함께 제공합니다. 프로필에는 서버 주소와 배포 서명 공개키가 들어갑니다. PC 사용자는 사내 배포 출처를 확인한 뒤 프로필을 사용합니다. 검증키를 교체할 때는 새 배포물과 지문을 기존 신뢰 경로로 안내합니다.

| 단계 | 담당과 위치 | 동작과 확인 |
|---|---|---|
| 1 | Windows PC의 일반 또는 개발자 사용자 | 런처 옆에 해당 에디션의 프로필을 두고 **이 PC 등록**을 엽니다. 서버·프로젝트·서명키 지문을 확인하고 PC 이름을 한 번 입력해 **등록 요청 만들기**를 누릅니다. |
| 1 | Windows PowerShell 또는 Linux PC 터미널 | 아래 `enroll prepare --profile` 명령으로 같은 요청을 만듭니다. |
| 2 | PC 사용자 | 표시된 `.enroll.json` 한 개를 승인된 사내 파일 경로로 운영자에게 전달합니다. `enrollment-session.json`과 개인키는 PC에 둡니다. |
| 3 | 서버 운영자 / Linux 터미널 | `UeDtLauncher.DistributionServer console --config server.json`의 **14 신규 PC 등록**을 엽니다. PC가 보고한 IP와 등록 요청이 서버에 도달한 주소가 나란히 표시됩니다. 허용 IP/CIDR을 별도로 확인해 입력합니다. 정확한 트랙들과 승인된 개발자 PC의 업로드 허용을 선택한 뒤 미리보기를 확인합니다. `REGISTER <PC 이름>`을 입력하면 적용됩니다. |
| 4 | 등록한 PC / GUI 또는 CLI | 운영자 등록 후 **등록 확인 및 진단** 또는 `enroll finish --profile … --session …`을 실행합니다. CLI는 준비에 사용한 승인된 원본 프로필을 다시 지정합니다. 서명된 Catalog 확인이 성공하면 운영 설정과 진단 결과를 저장합니다. Windows는 바탕화면과 시작 메뉴에 바로가기를 만듭니다. 만들지 못한 위치가 있으면 등록을 완료한 뒤 지원 ID를 표시합니다. 등록 대기나 연결 실패 후에는 같은 완료 동작을 다시 실행합니다. |

Windows PowerShell에서 다음 명령을 사용합니다. Linux에서는 `./UeDtLauncher`와 Linux 경로로 같은 인수를 전달합니다.

```powershell
.\UeDtLauncher.exe enroll prepare --profile .\company-enrollment.json --name lab-pc01 --output .\enrollment | Out-Host
.\UeDtLauncher.exe enroll finish --profile .\company-enrollment.json --session .\enrollment\enrollment-session.json --output .\launcher.config.json | Out-Host
```

Linux 설치기가 출력하는 두 명령도 같은 등록 마법사를 사용합니다. 예전 설치 안내에 따라 PC 이름과 같은 ID의 서명키가 이미 있으면 같은 이름으로 준비를 다시 실행해 그 키를 사용합니다. 구형 공개 요청이 있는 출력 폴더와 충돌하면 기존 요청을 보관하고 새 `--output` 폴더를 지정합니다. 그 폴더의 세션 파일을 완료 명령에 지정하세요. 다른 ID의 이름 충돌은 기존 키를 보존하고 운영자와 새 PC 이름을 확인해 진행합니다. [Linux portable 설치](service-mode.md#linux-사용자-소유-portable-설치)

서버 터미널에서 직접 실행할 경우 아래처럼 미리보기의 `fingerprint`를 사용합니다. 파일 경로는 PC가 전달한 실제 이름을 쓰고 승인된 개발자 PC의 업로드 권한을 함께 등록할 때는 두 명령에 `--allow-upload`를 추가합니다. 트랙은 `--grant`를 반복해 지정합니다.

```bash
./UeDtLauncher.DistributionServer client-enroll --request ./lab-pc01@192.0.2.44.enroll.json --address 192.0.2.44 --grant demo:prod:stable --config ./server.json --dry-run
./UeDtLauncher.DistributionServer client-enroll --request ./lab-pc01@192.0.2.44.enroll.json --address 192.0.2.44 --grant demo:prod:stable --config ./server.json --confirm '<fingerprint>'
```

서버는 기존 요청 서명 challenge 경로에서 등록 요청이 도달한 주소와 요청에 결속된 확인값을 반환합니다. nginx는 외부 주소 헤더를 교체하고 앱은 loopback 연결의 단일 전용 헤더를 사용합니다. 현재 배포에서는 백엔드에 연결할 수 있는 로컬 프로세스와 평문 HTTP의 중계·NAT 가능성이 있으므로 확인값은 최대 이틀 동안 참고 자료로 표시합니다. 허용 주소는 신뢰할 수 있는 별도 출처에서 확인해 콘솔에 입력하거나 두 CLI 명령의 `--address <IP/CIDR>`에 지정합니다. 서버는 이 작업에 sudo나 nginx 변경 없이 기존 운영 권한을 사용합니다.

프로필 예시는 다음과 같습니다. `publicKeyPem`에는 허용한 P-256 공개키 PEM을 넣고 `publicKeySha256`에는 그 키의 SPKI DER SHA-256을 64자리 16진수로 넣습니다. 예시의 자리표시자를 실제 배포 정보로 교체합니다. 일반 GUI 프로필은 `general`과 `prod/stable`, 개발자 GUI 프로필은 `developer`와 권한을 받을 기본 트랙을 지정합니다.

```json
{
  "schemaVersion": 1,
  "serverUrl": "http://updates.example.com",
  "projectId": "demo",
  "environment": "prod",
  "channel": "stable",
  "role": "general",
  "signingKeyId": "release-1",
  "publicKeyPem": "<P-256 PUBLIC KEY PEM>",
  "publicKeySha256": "<64 hex characters>"
}
```

OpenSSL 사용이 가능한 관리 환경에서 공개키 지문은 `openssl pkey -pubin -in release-public.pem -outform DER | openssl dgst -sha256`으로 확인할 수 있습니다. PEM은 JSON 문자열에서 줄바꿈을 이스케이프해 넣습니다. 기존 Agent 관리형과 대량 등록은 아래 절차를 사용합니다.

### PC 여러 대 일괄 등록

서버와 인증 모드가 준비된 뒤 실행한다. 아래 주소·ID는 예시다. 관리자 승인으로 배정한 ID와 공개키 출처를 확인한 뒤 입력 폴더에 넣는다.

| 순서 | 담당 / 실행 위치 | 동작 | 정상 결과 |
|---:|---|---|---|
| 1 | PC 관리자 / Windows PowerShell 또는 Linux 터미널 | PC별 `enroll prepare --name ue-dt-device --key-id pc-001-v1 --client pc-001 --output <수집 폴더>` | `pc-001.enroll.json`에 공개키·호스트명·관측 IPv4·생성 UTC를 기록한다. 같은 key ID로 다시 실행하면 키를 보존한다. 묶음 파일 교체는 `--force`가 필요하다. |
| 2 | 배포 관리자 / Linux 서버 | 공개키 묶음만 `/dt/keys/enroll/`로 전달. `client-enroll`을 `--dry-run`으로 확인하고 같은 입력으로 적용 | 모든 입력을 검사한 후 키를 등록하고 `/dt/config/access-policy.json`의 새 PC 항목을 한 번에 게시한다. 기존 PC의 주소와 grant는 유지한다. |
| 3 | PC 관리자 / Windows PowerShell 또는 Linux 터미널 | 배포 서명 공개키 `/dt/keys/release-public.pem`의 신뢰된 사본을 준비하고 `enroll finish` 실행 | 운영 설정과 `<output>.doctor.json`을 저장한다. Portable은 현재 사용자로 온라인 진단한다. 관리형은 Agent 재로딩 전 `deferred`로 기록한다. |

Windows PC 예시(관리형은 상승된 PowerShell, portable은 `--storage portable`을 두 명령 모두에 지정):

```powershell
.\UeDtLauncher.exe enroll prepare --name ue-dt-device --key-id pc-001-v1 --client pc-001 --output .\enroll
.\UeDtLauncher.exe enroll finish --server-url http://10.20.30.40 --project-id ue-dt-simulator --platform windows-x64 --credential-name ue-dt-device --signing-key-id release-1 --public-key "$env:ProgramData\UE-DT Launcher\config\release-public.pem" --output "$env:ProgramData\UE-DT Launcher\config\launcher.config.json"
```

Linux 서버 예시입니다. 회사 파일럿에서는 `dt2prod`가 공개 등록 묶음만 `/dt/keys/enroll/`에 모으고 활성 게시본을 지정합니다. [활성 서버 배치](distribution-workflow.md#dt2prod-설치와-nginx-전환)

```bash
Server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
"$Server" client-enroll --from /dt/keys/enroll/ --grant ue-dt-simulator:prod:stable --config /dt/config/server.json --dry-run
"$Server" client-enroll --from /dt/keys/enroll/ --grant ue-dt-simulator:prod:stable --config /dt/config/server.json
```

`--grant project:environment:channel`은 트랙마다 반복할 수 있다. `--address-source observed`는 기본값이다. NAT·DHCP 등으로 관측값을 사용할 수 없으면 `--address-source file:/dt/config/enroll-addresses.csv`를 두 서버 명령에 넣고, UTF-8 CSV에 `clientId,address` 헤더와 주소마다 `pc-001,10.10.20.15/32` 같은 행을 적는다. CSV에는 정규 형식 IP 또는 CIDR을 사용한다. IPv4는 네 개의 10진수 옥텟을 쓰고, CIDR은 정규 네트워크 주소와 앞자리 0 없는 prefix를 지정한다. CSV를 선택하면 모든 묶음에 관리자 지정 주소가 필요하다. 관리자는 묶음의 출처와 주소를 검토하고 적용 중 다른 정책 편집을 피한다.

검증 오류가 있으면 명령이 오류 목록과 함께 종료된다. 키 적용은 `client-key add`와 같은 쓰기 잠금에서 정책 교체까지 진행한다. Linux는 원래 정책의 소유자·그룹·모드·ACL을 검증한 뒤에만 키를 추가한다. 적용 중 키 등록 뒤 정책 교체에 실패하면 같은 입력으로 다시 실행한다. 이미 등록된 동일 PC·공개키는 재사용하고 정책 추가를 완료한다. 다른 PC 또는 다른 공개키에 같은 ID를 사용하면 거부한다. 폐기된 키 상태는 그대로 유지한다. 등록한 키의 배포 권한에는 정책 grant가 필요하다.

관리형 PC의 `finish --public-key`에는 관리자가 고정 위치에 미리 배치한 공개키의 절대 경로를 지정한다. Windows는 `%ProgramData%\UE-DT Launcher\config\release-public.pem`, Linux는 `/etc/ue-dt-launcher/release-public.pem`이다. 이 파일과 관리 경로의 쓰기 권한을 관리자에게 제한하고 업데이트 서비스 계정에는 읽기를 허용한다. 명령은 경로 링크와 보호되지 않은 소유권·쓰기 권한을 거부한다. Portable은 사용자 관리 경로의 공개키를 지정한다.

`finish`의 `--output`은 관리자가 미리 보호한 Agent 설정 위치 또는 portable 사용자 설정 경로를 사용한다. `--force`를 명시할 때 설정과 기존 진단 파일을 교체한다. 관리형 서비스 반영은 관리자 작업이다. 반영 후 선택 전용 화면 설정으로 `doctor --online`을 다시 실행한다. 화면 설정은 [기능 지도 A4](feature-workflow.md#a4-런처와-agent-설정--pc-관리자)를 참고한다.

### PC 개별 등록

| 순서 | 실행 위치 | 명령/작업 | 정상 결과 |
|---:|---|---|---|
| 1 | Linux 서버 관리자 | 기존 server.json의 `publicUrl`을 실제 사내 HTTP origin으로, `authenticationMode`를 `request-signature-v1`로 설정. `listenUrl`은 `http://127.0.0.1:18500` 유지 | 기존 root·서명키·policy 경로 보존. 변경 전 권위와 payload의 오프라인 백업, 구/신 서버 동시 실행 금지 |
| 2 | Linux 서버 관리자 | `packaging/linux/distribution-nginx-http-signature.conf`의 예시 IP를 실제 IP로 바꾸어 배치, `nginx -t` 후 운영 절차에 따라 반영 | 파일은 backend를 한 번만 통과. backend 원격 노출·공개 static alias 금지 |
| 3 | Windows PC의 관리자 PowerShell | 아래 키 생성 명령 실행 | 개인키는 보호된 저장소, 내보낸 JSON에는 공개키만 존재 |
| 4 | 관리자 간 신뢰된 경로 | `pc-001-public.json`을 배포 서버로 전달하고 공개키 fingerprint/출처 확인 | 개인키는 PC 밖으로 복사하지 않음 |
| 5 | Linux 서버 관리자 | `UeDtLauncher.DistributionServer client-key add --client pc-001 --public-key /dt/keys/enroll/pc-001-public.json --config /dt/config/server.json` | key ID 등록. 같은 ID 재등록/재배정 거부 |
| 6 | Linux 서버 관리자 | 기존 access-policy.json에 `pc-001`의 실제 IP/CIDR와 허용 프로젝트·환경·채널·버전 설정 | 등록만으로 권한이 부여되지 않으며 미등록/빈 grants는 거부 |
| 7 | 클라이언트 관리자 | 서버의 **배포 서명 공개키**를 신뢰된 경로로 받아 설정 옆 `release-public.pem`에 설치 | PC 요청 인증키와 다른 키임. 개인키를 설정에 넣지 않음 |
| 8 | 클라이언트 관리자 | 아래 sample-config 생성 → 검토 → Agent의 관리 설정 위치에 배치 | Windows 실제 ProgramData, Linux /etc 설정 사용. 기존 파일은 명시적 교체 전 보존 |
| 9 | 클라이언트 | Agent 시작 후 `UeDtLauncher doctor --config <설정 파일> --online` | credential 형식/접근, 공개키, 인증/서명 확인. 빈 허용 목록은 연결 장애와 구분 |

Windows 관리자 PowerShell 예시(실제 PC별 key ID 사용):

```powershell
.\UeDtLauncher.exe credential keygen --name ue-dt-device --key-id pc-001-v1 --public-out C:\Temp\pc-001-public.json
.\UeDtLauncher.exe sample-config --server-url http://10.20.30.40 --project-id ue-dt-simulator --platform windows-x64 --profile general --credential-name ue-dt-device --signing-key-id release-1 --public-key release-public.pem --output C:\Temp\launcher.config.json
.\UeDtLauncher.exe doctor --config "C:\ProgramData\UE-DT Launcher\config\launcher.config.json" --online
```

`C:\Temp`는 사전에 준비한다. sample-config는 실제 Windows ProgramData 위치를 사용한다. 저장소의 정적 예제는 표준 `C:` 배치용이므로 사용자 환경이 다르면 생성기를 사용한다.

Linux 관리형 예시(기존 RPM의 uedt 계정/폴더가 준비된 뒤 실행):

```bash
sudo /opt/ue-dt-launcher/UeDtLauncher credential keygen --name ue-dt-device --key-id server-001-v1 --public-out /tmp/server-001-public.json
/opt/ue-dt-launcher/UeDtLauncher sample-config --server-url http://10.20.30.40 --project-id ue-dt-simulator --platform linux-x64 --profile developer --public-key release-public.pem --output /tmp/launcher.config.json
sudo /opt/ue-dt-launcher/UeDtLauncher credential repair-permissions --name ue-dt-device --dry-run
```

관리형 키는 uedt 소유 0600, 부모는 root:uedt 0750이다. 변경이 필요하면 결과를 검토한 뒤 `--apply`를 명시한다. `chmod 644`로 해결하지 않는다. 신규 계정 생성·회사 서비스 재시작은 이 문서의 명령이 자동 실행하지 않는다.

portable은 `sample-config --deployment-mode portable`과 `credential keygen ... --storage portable`을 함께 사용한다. 개인키는 현재 사용자의 LocalApplicationData/UE-DT Launcher/credentials에 저장한다. 테스트용 `UE_DT_AGENT_DATA_ROOT`는 운영 환경에서 지정하지 않는다.

## B. 새 버전 배포 / C. 사용자 실행

ZIP + 외부 release.json 생성·접수·수동 승인 순서는 [기능 지도](feature-workflow.md)의 B와 동일하다. ZIP마다 PC 키를 만들지 않는다.

- 일반 사용자는 런처를 열어 상태 확인 후 설치/업데이트/실행 버튼을 사용한다. 자동 설치하지 않는다.
- 개발자 화면은 별도 `UeDtLauncher.Developer` 빌드로 실행한다. 같은 PC의 서버 허용 범위는 그대로 적용된다.
- 관리형 GUI는 목록·이미지·설치·진단을 Agent에 요청한다. GUI에 개인키 접근 권한을 부여하지 않는다.
- UI 설정과 Agent 운영 설정은 별개다. GUI는 `--config → 실행 파일 옆 화면 설정`만 탐색하며 서비스 설정으로 자동 전환하지 않는다. 화면에는 선택만 저장하고 서버 URL/credential/공개키/보호 경로는 Agent에 둔다. [최소 화면 설정](guide-03-launcher-usage.md)을 참고한다. exe 옆 파일로 Agent의 보호된 설정을 바꾸지 않는다.
- MSI는 `launcher.config.example.json`만 설치한다. 활성 설정을 자동 덮어쓰지 않는다. RPM은 `%config(noreplace)`로 기존 관리 설정을 보존한다.

## D. 문제 해결·키 교체

| 증상 | 확인/조치 |
|---|---|
| credential 검사 실패 | 관리자 `credential status --name …`로 유형·접근 확인. 관리형 `doctor`는 Agent 계정에서 검사 |
| `credential-name-mismatch` | 설정한 이름의 키 파일이 없고 그 이름을 key ID로 가진 보호된 키가 다른 이름으로 하나만 확인됨. 화면에 표시된 두 이름을 PC 관리자에게 전달하고 등록 정보를 대조 |
| `credential-missing` | 설정한 이름의 키가 없음. PC 관리자는 설정의 `credentialName`과 키를 준비할 때 사용한 `--name`을 대조하고 필요한 키를 준비 |
| `signing-key-mismatch` | 배포 서명 ID나 공개키 파일을 확인할 수 없음. PC 관리자는 배포 서버의 서명 ID와 신뢰된 공개키를 다시 대조 |
| 401 / `authentication-failed` | 로컬 점검이 통과하면 화면 또는 `doctor --online`에 표시된 설정 이름과 key ID를 관리자에게 전달. 서버 관리자는 `client-key list --config …`에서 key ID·폐기·만료 여부 확인 |
| 403 / 접근 거부 | PC 실제 IP/CIDR와 grants 확인. GUI 프로필 변경으로 해결하지 않음 |
| rate-limited / 429 | GET/HEAD는 서버가 안내한 시간만큼 자동 대기하고 서명 요청에는 새 challenge와 nonce를 사용합니다. 대기 한도를 넘겨 종료되면 잠시 후 재시도하세요. |
| stale-challenge | 자동 재발급1회 이후에도 실패. PC 시계·서버 재시작·프록시를 관리자가 확인. 인증키 미등록/폐기/만료 원인을 화면에 더 노출하지 않음 |
| 연결 정상, 허용 배포 없음 | 승인된 OS별 배포와 해당 PC grants 확인 |
| 서명/요청 결속 오류 | 배포 공개키·key ID·서버 주소 확인. 검증 옵션을 끄지 않음 |
| nonce 수용 한도 초과 | 만료를 기다리고 요청 폭주 원인 확인. 살아 있는 nonce를 삭제하지 않음 |
| 기존 HTTP/Bearer 설정 | HTTPS를 유지하거나 PC 키를 별도 등록한 schema 3 설정으로 명시적으로 이전 |

선택형 전체 GET/HEAD 요청률과 파일 동시 전송 슬롯, 주소별·프로세스별 challenge 요청률이 초과되면 서버는 `Retry-After: 1`을 보냅니다. 키당 10,000개 또는 프로세스 전체 100,000개의 살아 있는 서명 nonce가 찬 경우에는 현재 nonce가 만료될 때까지 최대 60초가 걸릴 수 있어 `Retry-After: 60`을 보냅니다. 새 런처는 해당 헤더가 없는 구 서버의 `auth-capacity` 429에서도 60초를 기다립니다. 다른 429에서 헤더가 없으면 1·2·4·8·16초로 대기합니다. 요청당 최대 5회, 누적 대기 180초이며 설치 작업은 파일 준비가 멈춘 상태의 누적 대기에 별도 상한을 적용합니다. 기본은 600초이며 Manifest 8,000개 단위(올림)당 90초가 더 큰 경우 그 값을 사용합니다.

`ee3ec99` 런처는 새 서버에 접속할 수 있습니다. nonce 포화로 그 버전의 Linux portable 설치가 종료되면 기존 설정에 `"performance": { "resumeCacheBytes": 4294967296 }`를 적용한 뒤 같은 사용자·셸·릴리스로 실행하세요. 이미 캐시를 켠 실행이 429로 종료됐다면 65초 후 같은 명령을 다시 실행합니다.

PC의 `credentialName`은 키 저장 이름이고, key ID는 요청 서명에 포함되는 서버 등록 식별자다. 값은 서로 다를 수 있다. 이름 조회가 제한되거나 후보가 확정되지 않으면 설정 이름으로 키를 열 수 있는지만 보고한다. PEM 파일에는 배포 서명 ID가 들어 있지 않다. 런처는 요청 전 공개키가 열리는지 점검하고, 응답에 사용된 서명 ID와 공개키는 Catalog와 Manifest의 서명 검증에서 확인한다.

서버 관리자는 요청 시각의 배포 서버 서비스 로그에서 `DeviceAuthenticationRejected`(이벤트 4101)의 `key-missing`, `key-revoked`, `key-expired`, `signature-mismatch`, `ip-mismatch`를 확인한다. 등록 상태는 `client-key list`로, 허용 주소는 접근 정책에서 대조한다. 사유 로그에는 코드만 기록한다. 401/403 응답 계약은 그대로 유지한다.

교체: **새 이름/key ID로 생성 → 공개키 등록 → 새 설정 연결 확인 → 이전 key ID 폐기**.

```bash
UeDtLauncher.DistributionServer client-key revoke --key-id pc-001-v1 --config /dt/config/server.json
```

`credential delete --name …`는 로컬 파일만 삭제한다. 서버 키 폐기와 구분한다. 키 수명 자동화·회사 API·무인 주기는 후속 범위이다.

### 등록 PC 조회·주소 변경·폐기

새 공개 묶음에 IP를 표시하려면 PC에서 `enroll prepare`에 `--address 192.0.2.10`을 추가합니다. 예를 들어 `pc-demo@192.0.2.10.enroll.json`이 생성됩니다. 묶음을 `pc-demo@192.0.2.10` 폴더에 모을 수도 있습니다. `clientId`, `keyId`, 관측 주소 JSON은 기존 값과 같습니다. 서버는 `--address-source`로 선택한 주소만 정책에 반영하며, 표시 주소가 선택한 네트워크에 속하지 않으면 등록 미리보기와 적용 결과에 경고를 표시합니다. 기존 묶음은 같은 이름으로 계속 사용할 수 있습니다.

서버 운영자는 시험 값 대신 승인된 PC ID와 주소를 넣어 실행합니다. 예제의 `$Server`는 게시 서버 실행 파일입니다.

```bash
"$Server" client list --config ./server.json
"$Server" client list --json --config ./server.json
"$Server" client set-address --client pc-demo --address 192.0.2.20/32 --dry-run --config ./server.json
"$Server" client set-address --client pc-demo --address 192.0.2.20/32 --config ./server.json
"$Server" client revoke --client pc-demo --dry-run --config ./server.json
"$Server" client revoke --client pc-demo --confirm --config ./server.json
```

콘솔 13번과 `client list`는 키별 등록·만료·폐기 상태, IP/CIDR, 배포 권한과 업로드 권한을 표시합니다. 키 등록일은 보존된 등록 감사 기록에서 가져옵니다. 마지막 성공 인증의 조사가 필요하면 운영 환경의 nginx 접근 로그에서 주소와 시각을 대조합니다.

`set-address`는 해당 PC의 허용 주소 목록을 한 주소 또는 CIDR로 교체합니다. 기존 키와 배포·업로드 권한은 유지합니다. 새 주소에서 `doctor --online`으로 인증을 확인합니다. `revoke`를 확인하면 해당 PC의 키와 토큰을 영구 폐기하고 주소·배포·업로드 권한을 비활성화합니다. 감사 이력과 ID는 보존합니다. 개별 `client-key revoke`는 선택한 키에 적용됩니다. 변경 감사의 대상은 `clientId/작업ID`입니다.

관리 명령과 서비스는 이 기능을 지원하는 같은 번들로 실행합니다. 중단된 주소 변경은 해당 PC에 503을 응답하고, 폐기 중에는 해당 PC에 401을 응답합니다. 동일한 인수의 관리 명령으로 완료한 뒤 이전 번들로 전환합니다.

## 호환·검증 한계

- 2026-11-12: CLI/doctor/GUI는 같은 오류 코드를 사용하고 기본 CLI 오류는 지원 ID·안전한 원인·조치를 출력한다. `--error-details`는 타입 체인만 추가한다. 리디렉션은 UTF-8이며 서명·해시·nonce·sequence·요청 결속·재발급1회 계약은 유지한다.
- 개발 PC `upload`의 SSH 전송은 HTTP 요청 서명 API와 별개이다. 서버 콘솔은 로컬 기존 승인/승격/retention 경로를 사용하며 HTTP 쓰기 API·업로드 계정의 권위 파일 조회를 추가하지 않는다. [최초 준비/반복 배포 순서](feature-workflow.md#b2-releasejson-만들기--개발-pc-powershell)
- release.json/Manifest/설치 경로/IPC v1 기존 필드는 유지한다. schema 3 설정은 구형 런처에 배포하지 않는다.
- 되돌리기 전 오프라인 백업 세대, 최신 생존 source와 Catalog 순번 보존을 확인한다. 구형·혼합·손상 root는 변경 없이 거부되며 새 배치는 빈 root로 시작한다.
- 실제 결과는 [검증 기록](archive/validation/intranet-auth-validation.md)에 구분한다. WSL/합성 테스트는 RHEL/Unreal/LocalService 운영 승인과 다르다.
