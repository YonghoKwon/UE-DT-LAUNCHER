<a id="linux-배포-서버-운영"></a>

# Linux 패키징 배포 서버 운영

서버 설치, 기존 서버 반영·복구, PC 승인, 3D 앱 게시·승격과 정비를 운영 계정으로 수행합니다. 회사 장비의 설정과 승인 파일은 [회사 반영 안내](company-update-guide.md)에서 받은 가이드를 사용합니다.

| 준비할 값 | 현재 값을 찾는 방법 |
|---|---|
| 운영 계정 | 승인 가이드에서 확인하고 `id -un`으로 대조. 아래 예시 이름을 바꿉니다. |
| 배포 볼륨·여유 공간 | `findmnt --target /dt -o TARGET,SOURCE,FSTYPE,OPTIONS`, `df -h /dt` |
| 활성 게시 경로·설정 | `readlink -f /dt/publish/dt-current`, `ls -l /dt/config/server.json` |
| 공개 서버 주소·nginx 설정 | 승인 설정의 `publicUrl`. nginx 담당자는 `nginx -T`로 위치·포트를 확인합니다. |
| 서명 자산·PC 요청 | 독립 승인 경로의 SHA-256과 확인 코드, 운영 계정의 `~/uedt-enroll` |

**Linux 패키징 배포 서버 · Linux Bash**에서 운영 계정으로 전환합니다. 예시는 회사 계정으로 바꿉니다.

```bash
su - uedt-distribution
```

```bash
id -un
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
command -v uedt-server
```

## 배치 방식과 파일시스템

운영 계정에서 `uedt-server`를 실행합니다. 새 로그인 셸의 PATH를 확인하는 방법은 [명령 경로](../../packaging/company-rollout.md#선택-도움말과-명령-경로)를 참고하세요.

번들은 Linux x86-64 RHEL 8.4 계열의 로컬 XFS를 대상으로 합니다. `/dt`는 쓰기와 실행이 가능해야 합니다. nginx는 외부 요청을 loopback의 Linux 패키징 배포 서버로 전달합니다.

별도 수동 설치는 전용 로컬 XFS 또는 ext4와 OS 잠금·원자 교체를 실제 배치에서 검증합니다. [저장소 플랫폼 조건](../../tools/AuthorityHarness/PLATFORM.md)

## 번들 설치와 nginx 전환

짧은 명령을 설치한 뒤 `uedt-server -help`에서 자주 쓰는 `status`, `update`, `app`, `rollback`과 전체 목록을 확인합니다. `help`, `--help`, `-help`, `-h`, `-?`를 사용할 수 있습니다. `uedt-server help update`와 `uedt-server update --help`는 같은 도움말을 표시합니다. 하위 명령은 `uedt-server help app add`처럼 지정합니다.

설치 전 **nginx 관리자(root)**는 시스템 nginx를 설치·시작하고 `nginx -T`로 80번 기본 서버(`default_server`)와 설정 파일 위치를 확인합니다. 인계서는 링크가 아닌 기존 일반 파일 `/etc/nginx/conf.d/ue-dt-updates.conf`를 백업한 뒤 교체합니다. 기본 블록이 RHEL/Rocky의 `nginx.conf` 안에 있으면 원본을 백업하고 그 블록을 해당 파일로 옮깁니다. 다른 사이트가 이미 80번 기본 서버를 쓰면 담당자가 먼저 정리 방법을 정합니다. `nginx -t` 성공 뒤 다시 읽고 80번 포트의 HTTP 응답을 확인합니다.

1. **운영자 / 비root 계정**. 신규 회사 설치는 사용자 systemd와 linger를 전제로 합니다. Linux 패키징 배포 서버용 18500번 포트는 비워 둡니다. 승인 번들과 체크섬, 운영 설정을 받은 뒤 짧은 명령이 설치되지 않은 새 서버는 회사 반영 가이드의 최초 설치를 사용합니다. 이 경로는 실행할 도구와 검증한 번들 위치를 안내합니다. crond 신규 배치가 필요하면 운영 담당자에게 문의하세요.
2. **운영자 / 같은 계정**. 짧은 명령이 준비돼 있으면 `uedt-server init --code <승인 코드>`로 번들을 확인하고 설정 예제를 만듭니다. 운영 계정과 배포 주소, 새 서명키 이름 `signingKeyId`를 적습니다. `legacyProbe`에는 `/catalogs/general/catalog.json`처럼 `/`로 시작하는 파일 경로를 입력합니다. `coexist`는 설치 전에 기존 `/dt/ue-dt-updates`와 점검 경로의 HTTP 200 응답을 확인합니다. `uedt-server init apply --version <승인 버전>`의 설치 단계가 키를 생성합니다. `/dt/keys`에 `signing.pem`이나 `release-public.pem`이 있으면 새 서버 설치가 중단됩니다. 설치 로그의 nginx 인계서를 관리자에게 전달합니다.
3. **nginx 담당자 / 승인 관리자 계정**. 인계서의 후보 설정·백업 위치를 대조하고 기존 설정을 백업합니다. `nginx -t`가 성공한 뒤 `systemctl reload nginx`를 실행합니다. 실패 시 인계서에 기록한 원본을 복원하고 구문·reload를 다시 확인합니다.
4. **운영자 / 같은 계정**. nginx 적용 뒤 `uedt-server init verify --version <승인 버전>`에 적용과 같은 버전을 넣습니다. 검증 로그에서 공개·루프백 Catalog는 HTTP 401, `legacyProbe`는 `cutover`일 때 404 또는 `coexist`일 때 200인지 확인합니다. 등록 PC의 결과는 [운영 인수](operational-acceptance.md)에 기록합니다.

연결 확인이 끝나면 첫 배포 전에 [배포 서명키](#배포-서명키) 절차로 암호화 백업을 만들고 승인된 오프라인 위치에 사본을 보관합니다.

짧은 명령이 PATH에 없고 서버 번들에서 직접 실행할 때는 검증한 번들 안의 `tools/uedt-server`를 지정합니다. 최초 설치만 마친 서버와 이미 갱신한 서버는 명령 설치 위치가 다를 수 있습니다. 갱신 후 홈의 `~/bin`이 PATH에 빠졌다면 `export PATH="$HOME/bin:$PATH"`를 실행합니다.

사용자 systemd 서비스는 `journalctl --user -u ue-dt-distribution.service`로 진단하며 버전은 `uedt-server status`로 확인합니다. 기존 crond 배치는 [설치 방식별 상태 조회](#반영-뒤-빠른-확인)를 사용합니다.

- **정상 결과** — 공개·루프백 Catalog에서 미인증 요청의 `401`이 나오고, 등록 PC에서는 승인된 목록이 열립니다.
- **안 되면** — 구문·재시작에 실패하면 인계서에 기록한 기존 nginx 설정을 복원합니다. 연결이 다르면 번들 검증 로그를 확인합니다.

## 병행 종료와 cutover 승인

**네트워크·배포·nginx 담당자 / 승인된 클라이언트와 Linux 서버**가 같은 후보와 실제 origin에서 확인합니다. 병행 설정의 일반 정적 경로는 PC별 백엔드 정책 없이 제공되고, 기존 개발자 정적 경로의 Basic 자격은 HTTP에서 평문으로 전송됩니다. 요청 서명과 메타데이터 서명을 적용한 HTTP에서도 네트워크 관측자는 요청 메타데이터와 다운로드 본문을 볼 수 있습니다.

회사가 승인한 접속 범위를 방화벽·네트워크 배치에서 확인하고 관측·실시간 중계 잔여 위험의 승인자를 기록합니다. 기밀성이 필요한 트랙은 승인된 TLS 종단 또는 네트워크 격리 방안을 확정한 뒤 배치합니다.

| 순서 | 담당자 확인 | 통과 조건과 실패 조치 |
|---|---|---|
| 1 | 배포 운영자가 기존 일반·개발자 Catalog와 파일의 실사용자, 전환 대상 PC, 확인용 기존 URL 및 점검 시간대를 기록 | 서명 경로로 이관할 PC와 실제 검증 대상이 확정됨. 기존 소비자가 남으면 종료 승인을 보류 |
| 2 | 운영자가 cutover 인계서를 준비하고 nginx 담당자가 기존 설정 원본·복원 명령을 확인합니다. 운영 책임자가 병행 종료를 승인합니다. | 기존 경로 종료, 승인된 네트워크 범위, 평문 관측·중계 위험의 결정과 담당자를 기록 |
| 3 | nginx 담당자가 root 셸에서 cutover 인계서의 후보 적용·구문 검사·reload를 수행합니다. 운영자는 비root 운영 계정으로 번들 검증을 실행합니다. | 기존 일반·개발자 정적 Catalog 및 다운로드 URL에서 **404**. vhost·프록시·응답이 다르면 승인한 원복 절차 실행 |
| 4 | PC 운영자가 허용된 계정·주소·트랙과 거부 대상의 Catalog·직접 파일·Range를 검증 | 허용 PC가 서명 검증 후 조회·다운로드하고 허용 Range는 206. 미등록·폐기 키, 권한 밖 트랙·주소에는 파일 본문이 전달되지 않음. 미인증 Catalog는 401 |
| 5 | 운영 책임자가 [운영 인수](operational-acceptance.md)의 T2 및 T8 증거를 대조 | 적용 시간, 호스트별 모드, 승인 범위, 응답 코드, 증거 위치와 실패 시 복구 결과를 비공개 기록에 남김 |

**운영자 / 검증한 번들 폴더의 Bash**에서 `"nginxMode": "cutover"`를 지정한 설정 사본으로 인계서를 생성합니다. 설정의 `legacyProbe`는 전환할 기존 정적 파일 중 하나를 지정합니다. 운영 책임자의 승인 후 nginx 담당자가 인계서에 따라 적용하면 운영자가 같은 설정으로 검증합니다.

```bash
# 이 PC에 맞게 바꿀 값
setup_config=/dt/config-approved/dt-setup-cutover.conf
./dt-setup.sh admin-request --config "$setup_config" && :
# nginx 담당자가 적용 및 reload를 완료한 뒤 실행
./dt-setup.sh verify --config "$setup_config" && :
```

전환 후 동일한 클라이언트 위치에서 이전 정적 URL마다 응답 코드를 기록합니다. 아래 명령은 본문과 자격을 출력하지 않습니다. 등록 PC의 서명 경로는 [Windows의 연결 진단](../clients/windows.md#연결-점검)이나 [Linux의 목록 조회](../clients/linux.md#허용-배포와-설치-상태-조회) 후 승인된 설치 입력으로 확인합니다.

```bash
read -r -p '검증할 이전 정적 URL: ' legacy_url
```

같은 Bash에서 입력한 URL을 조회합니다.

```bash
curl --silent --show-error --output /dev/null --write-out '%{http_code}\n' "$legacy_url"
```

- **정상 결과** — 기존 정적 URL은 `404`이고 승인 PC의 서명 조회와 파일 전송이 통과합니다.
- **안 되면** — 표의 승인·응답 조건을 충족하지 못하면 병행 종료를 보류하고 인계서의 원복 절차를 실행합니다.

## 업데이트와 원복

> [!IMPORTANT]
> 아래 `uedt-server check`, `uedt-server update`, `uedt-server verify`, `uedt-server rollback`은 사용자 systemd 서비스가 전제입니다. crond 배치에는 이 반영 경로를 지원하지 않습니다. crond에서 systemd로 이관하는 제품 절차도 제공하지 않으므로 운영 담당자에게 문의하세요.

**운영자 / 위 Linux 계정의 대화형 터미널**에서 합니다. 적용할 회사용 가이드의 승인 코드와 같은 빌드의 파일을 사용합니다.

승인 자산 6개를 같은 계정의 `~/uedt-upload`에 바이너리 모드로 전송합니다. 아래에서 `VERSION`은 승인 릴리스의 버전입니다.

| 묶음 | 파일 |
|---|---|
| 서버 번들 | `ue-dt-server-rhel84.tar.gz`, `ue-dt-server-rhel84.tar.gz.sha256` |
| Windows 런처 권장판 | `ue-dt-launcher-VERSION-windows-x64.zip`, `ue-dt-launcher-VERSION-windows-x64.release.json` |
| Linux 런처 권장판 | `ue-dt-launcher-VERSION-linux-x64.zip`, `ue-dt-launcher-VERSION-linux-x64.release.json` |

런처 자산을 기존 FTP inbox에 이미 올렸다면 도구가 찾은 OS별 전송 위치를 확인합니다. 파일의 사용자 소유권과 전송 완료 여부를 확인합니다. 확인 코드는 **승인된 가이드**에 적힌 16자리 또는 64자리 16진수 값입니다. 아래 예시 값은 실제 승인 코드로 바꿉니다.

```bash
code=0123456789abcdef
uedt-server check --code "$code"
```

```bash
uedt-server update --code "$code"
```

`check`는 반영 전 점검입니다. `update`는 계획, 승인, 키 백업 암호 입력, 반영과 검증을 이어서 진행합니다. 사본의 체크섬만으로 진위를 판단하지 않습니다.

코드를 생략했다면 도구가 요청할 때 승인 가이드의 코드를 입력합니다. 그룹 쓰기가 가능한 전송 파일은 소유권과 파일이 일치하는 경우 도구가 정리합니다. 경로 또는 해시가 다르다는 오류가 나오면 표시된 파일과 릴리스를 대조합니다.

서버와 런처 권장판, 제거 예정인 오래된 도구·번들 경로를 승인 화면에서 확인합니다. 완료하면 화면에 `✅ update 완료`와 로그 위치가 나옵니다. 반영과 검증이 모두 성공한 뒤 현재판과 **실제로 복구에 사용할 직전판**을 남깁니다.

도구가 만든 원본과 다른 폴더는 보존하고 알려 줍니다. 중단 후에는 같은 업로드와 코드로 `uedt-server update`를 다시 실행하고 이어갈 작업을 확인합니다.

```bash
uedt-server verify
uedt-server status
```

복구가 필요하면 아래 한 줄을 실행합니다. 화면의 대상과 복구 확인 문구를 대조합니다.

```bash
uedt-server rollback
```

반영 기록에는 이전 서버와 OS별 런처 권장판이 포함됩니다. 화면에 나온 Windows·Linux 권장판의 변경·유지 계획을 확인한 뒤 표시된 `복구 <버전>`을 입력합니다. PC가 이미 받은 새 런처 파일은 그대로 유지됩니다.

`uedt-server status`로 서버와 두 권장판을 다시 확인하고 등록 PC에서 온라인 목록을 점검합니다. 실패한 경우 표시 로그와 기존 백업을 보존합니다.

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="../diagrams/server-update-phone-dark.png">
  <source media="(max-width: 560px)" srcset="../diagrams/server-update-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="../diagrams/server-update-dark.png">
  <img width="900" src="../diagrams/server-update-light.png" alt="서버 파일 6개 준비, 코드 확인, 승인과 반영, 확인, 중단과 원복 갈래">
</picture>

복구 기록에 이전 런처 권장판이 없으면 서버만 되돌립니다. 이때 두 OS의 런처 권장판과 PC가 받은 파일은 그대로입니다.

- **정상 결과** — `✅ verify 완료 · 로그 <경로>`와 `✅ status 완료 · 로그 <경로>`를 확인하고 두 OS의 런처 권장판과 서버 버전을 대조합니다. 복구 후에는 같은 방법으로 이전 상태를 확인합니다.
- **안 되면** — 오류의 경로와 로그를 보존합니다. 중단 시 동일 업로드와 코드로 작업을 이어가고, 복구에 실패하면 기존 백업을 보존합니다.

## 등록 프로필과 PC 관리

**운영자 / Linux 패키징 배포 서버**에서 `uedt-server enroll`로 콘솔을 엽니다. **19 등록 프로필 저장**으로 승인된 일반 또는 개발자 트랙의 프로필을 내보내고 실제 사용자에게 전달합니다. **21 PC 이름 확인**에서 기존 사용 또는 폐기 여부를 조회합니다. 이름은 영문·숫자로 시작하며 점·밑줄·하이픈을 포함해 최대 128자입니다. 사용 중이거나 폐기된 이름은 재등록에 사용할 수 없습니다.

1. PC에서 받은 `.enroll.json`을 `~/uedt-enroll`에 둡니다. 폴더가 없으면 FTP에서 운영 계정의 홈에 `uedt-enroll`을 만듭니다. 콘솔 **14 신규 PC 등록**에서 요청 이름과 서버가 관측한 주소를 대조합니다. NAT나 프록시가 주소를 바꿀 수 있으므로 허용할 주소는 별도로 확인합니다.
2. 허용한 다운로드·실행 트랙을 번호나 `project:environment:channel`로 지정합니다. 런처 트랙은 기본 포함됩니다. 필요한 경우에만 승인된 개발 PC에 업로드 권한을 추가합니다.
3. 키 지문, 주소, 트랙을 다시 읽고 `y`로 승인합니다. 받은 편지함에서 처리한 요청은 `done/`으로 이동합니다. **등록 완료 · 파일 보관 필요**가 뜨면 표시 경로와 권한을 확인하고 같은 입력으로 보관을 재시도합니다.
4. PC 사용자에게 승인 여부를 알립니다. 거절했다면 콘솔의 서명 거절 문구 전체를 전달합니다. 서명은 그 요청에서만 검증됩니다. 등록 완료 뒤 PC에서 승인된 목록을 볼 수 있어야 합니다.

**8 자격 현황**과 **13 등록 PC**는 폐기된 등록을 기본으로 숨깁니다. 숨김 건수가 표시되면 **a 모두 보기**로 펼쳐 확인합니다. 자격은 **사용 중 / 폐기됨 / 만료**로 표시됩니다. **13 등록 PC**에서 기존 정책을 확인하고 **20 대기 요청**에서 보관·정리 대상을 조회합니다. [등록 PC 주소·권한 조정](client-registration-admin.md#등록-pc-주소와-트랙-조정)과 [등록 폐기](client-registration-admin.md#대상-확인과-폐기)는 대상과 영향 범위를 각각 확인합니다. 관리형 신규 PC는 [직접·일괄 등록](../clients/managed.md#관리형-pc-직접-등록)을 사용합니다.

- **정상 결과** — 요청이 `done/`으로 이동하고 등록 PC에서 승인된 목록을 열 수 있습니다.
- **안 되면** — 보관 실패는 출력 경로와 권한을 확인하고 재시도합니다. 거절에는 해당 요청의 서명 결과를 사용자에게 전달합니다.

## 3D 앱 게시와 승격

**배포 개발자 / FTP 클라이언트**에서 ZIP과 `.release.json` 두 파일의 전송이 끝났는지 확인하고 독립 사본을 보관합니다. [UE 패키지 준비·반입](release.md#기본-ftp-반입과-게시)

아래 명령은 `su - demo-server-user`로 전환한 **Linux 패키징 배포 서버 운영 계정의 대화형 Bash**에서 실행합니다. `demo-server-user`는 운영 계정 예시입니다.

| 순서 | 명령 | 결과와 다음 확인 |
|---|---|---|
| 게시 | `uedt-server app add` | 패키지 번호를 고르고 트랙·OS·버전과 해시 앞뒤 8자리를 대조해 `y`를 입력합니다. 서버는 전체 해시를 대조한 뒤 게시하고 확인된 FTP 원본을 정리합니다. |
| 신규 트랙 권한 | `uedt-server app grants --track demo-city:prod:stable` | 필요할 때 승인된 기존 PC를 선택하고 다운로드·실행 권한을 확인합니다. `app add`의 신규 프로젝트 안내에서도 선택할 수 있습니다. 신규 PC는 [등록 승인](#등록-프로필과-pc-관리)을 사용합니다. |
| 개발자 검증 | [특정 버전 설치·실행](release.md#정확한-버전-검증) | 검증 PC에서 앱 시작·대표 동작·종료와 정확한 릴리스 ID를 확인합니다. |
| 권장판 지정 | `uedt-server app promote --select` | Linux `l` 또는 Windows `w`를 입력하고 트랙과 검증을 마친 버전을 고릅니다. **변경할 권장판**을 대조해 `y`를 입력합니다. |
| 상태 확인 | `uedt-server app status` | 트랙별 권장판·최근 게시·진행 작업을 확인합니다. |
| 승인된 원복 | `uedt-server app rollback --select` | 현재와 이전 권장판을 대조해 `y`로 승인합니다. 이전 권장판이 없거나 아카이브됐으면 중단됩니다. |

- **정상 결과** — 각 명령은 `✅ app <동작> 완료 · 로그 ...`를 출력합니다. `dev/beta`의 승격은 해당 트랙에만 적용됩니다.
- **안 되면** — 같은 파일을 다시 보내기 전에 `app status`와 현재 로그를 확인합니다. 이미 진행 중인 작업은 `app add`의 재개 안내를 따릅니다. 이전 작업 세션은 [CLI 호환 명령](../reference/cli.md#uedt-server)에서 확인합니다.

## 반영 뒤 빠른 확인

| 설치 방식 | 실행 상태와 로그 |
|---|---|
| 사용자 systemd | `uedt-server status`와 `journalctl --user -u ue-dt-distribution.service`를 사용합니다. |
| crond | 운영 계정에서 `python3 -B /dt/tools/dt-setup-cron.py status`를 실행하고 `/dt/.dt-setup/cron.log`를 확인합니다. `0`은 실행 중, `1`은 실행 중임을 확인하지 못한 상태입니다. `uedt-server status`의 사용자 systemd 서비스 판정은 이 설치 방식에 적용되지 않습니다. |

서버 프로그램의 `usage --capacity-only`로 여유 공간을 확인합니다. 설치 점검은 사용률 70% 이상에 경고하고 85% 이상이면 중단합니다. 운영 용량 점검은 사용률 80% 이상 또는 여유가 최대 ZIP의 3배 미만이면 경고합니다. 사용률 90% 이상 또는 여유가 최대 ZIP의 1.5배 미만이면 위험입니다.

`uedt-server log clean`은 종류별 삭제 목록과 용량을 보여 줍니다. 검토한 뒤 `y`를 입력합니다. 기본으로 최근 20개를 남기며 `--keep`으로 개수를 지정합니다. 반영·복구 기록, 감사 기록, 키 백업과 진행 중인 작업은 보존합니다.

- **정상 결과** — 설치 방식에 맞는 상태 명령에서 서비스 실행을 확인하고 승인 PC에서 목록을 조회할 수 있습니다.
- **안 되면** — 상태에 맞는 로그와 연결 응답을 먼저 대조합니다. 단순 조회를 위해 서비스를 중지할 필요는 없습니다.

### 오프라인 정비 전제

새 제출을 멈추고 기존 업로드·FTP·다운로드 상태를 확인합니다. 서비스 중지와 재시작은 승인된 오프라인 정비 창에서만 합니다.

| 설치 방식 | 정비 전 중지 | 정비 후 시작 |
|---|---|---|
| 사용자 systemd | `systemctl --user stop ue-dt-distribution.service` | `systemctl --user start ue-dt-distribution.service` |
| crond | `python3 -B /dt/tools/dt-setup-cron.py stop` | `python3 -B /dt/tools/dt-setup-cron.py start` |

crond의 `stop` 종료 코드 `0`은 중지됐거나 실행 중인 서비스가 없음을 뜻합니다. `start`의 `0`은 실행 상태 확인까지 성공한 결과이며, 실패는 `1`입니다.

- **정상 결과** — 시작 뒤 설치 방식에 맞는 상태와 번들 검증을 통과하고 기존 등록 PC에서 서명된 목록이 열립니다.
- **안 되면** — 로그와 정비 기록을 보존하고 서비스가 실행 중인지 해당 설치 방식으로 다시 확인합니다.

## 오프라인 백업과 복원

**저장소 소유자 / Linux 서버 Bash**. 변경 창에서 새 백업 위치를 선택합니다. 서명 개인키는 별도 보호 백업에 보관합니다.

```bash
backup="$HOME/uedt-backup-$(date -u +%Y%m%dT%H%M%SZ)"
"$server" backup plan --config "$config" &&
  "$server" backup create --output "$backup" --config "$config" &&
  "$server" backup verify --backup "$backup" --config "$config"
```

검증은 권위 HEAD·감사·이벤트·권한 정책과 파일 inventory 및 해시를 확인합니다. 백업·복원이 중단되거나 정비 journal이 남으면 원본과 계획을 보존합니다.

**같은 운영자**가 비어 있는 새 대상 경로와 생존 원본의 설정을 지정합니다. 일반 복원 활성화에는 같은 origin·서명자 및 최신 생존 원본이 필요합니다.

```bash
target=/dt/store-restore
"$server" restore stage --backup "$backup" --target "$target" --config "$config"
```

Stage 결과와 payload를 확인합니다. 승인된 최신 원본이 없거나 확인되지 않은 파일·서명·권한·순번 차이가 있으면 staged 상태에서 원인을 조사하세요.

```bash
"$server" restore activate --target "$target" --confirm --config "$config"
```

성공 시 staged fence가 해제됩니다. 출력된 `policyPath`와 새 root를 승인된 운영 설정에 반영하고 보호 서명키를 별도로 준비합니다. 기존 인증 PC에서 목록·Range·해시를 재확인합니다. 원본 전손 복구와 RPO/RTO는 [운영 인수](operational-acceptance.md)에 계획과 실측을 남깁니다.

- **정상 결과** — 백업과 복원 대상의 사전 검증을 통과하고, 등록 PC에서 목록·Range·해시를 재확인할 수 있습니다.
- **안 되면** — 확인되지 않은 파일·권한·순번 차이가 있으면 복원 사본을 보호 상태로 두고 원본과 계획을 보존합니다.

## 배포 서명키

**운영자 / Linux 서버의 검증된 번들 폴더**에서 별도 보호 위치와 암호를 준비합니다. 아래 명령의 `--config ./company-dt-setup.conf`는 초기 설치에서 만든 설정입니다. 다른 설정을 사용한 서버는 승인된 경로로 바꿉니다.

```bash
install -d -m 0700 "$HOME/uedt-key-backups"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
./dt-setup.sh key-backup --config ./company-dt-setup.conf --output "$HOME/uedt-key-backups/signing.pem"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '출력된 백업 PEM 경로: ' key_backup
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
./dt-setup.sh key-verify --config ./company-dt-setup.conf --backup "$key_backup"
```

출력된 암호화 PEM과 SHA-256을 대조하고 승인된 오프라인 사본을 보관합니다. 키 유실 시에는 기존 설치 기록·배포 공개키와 0600의 검증된 암호화 PEM을 준비하고 서비스를 멈춘 뒤 미리보기와 확인을 진행합니다. 복원은 설치된 권위 저장소와 일치하는 공개키를 사용합니다.

```bash
./dt-setup.sh key-restore --config ./company-dt-setup.conf --backup "$key_backup"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
./dt-setup.sh key-restore --config ./company-dt-setup.conf --backup "$key_backup" --confirm
```

키가 유실된 경로의 정상 복원은 0400입니다. 서명자 또는 공개키 미일치 시 중단합니다. 서비스를 시작한 뒤 `verify`와 기존 PC의 신뢰 조회를 확인합니다.

- **정상 결과** — 암호화 사본과 SHA-256을 승인된 오프라인 위치에서 대조할 수 있습니다.
- **안 되면** — 키 유실이나 파일 확인 실패 시 기존 설치 기록과 배포 공개키를 확보하고 복원 미리보기를 먼저 확인합니다.

## 실패 접수 정리

**서버 운영자 / Linux 서버 Bash**에서 위치와 작업을 식별합니다. 후보는 승인된 failed/rejected와 참조 없는 processing 자료입니다. 공개·승격·pending·활성 작업은 보호됩니다.

```bash
"$server" retention inspect --config "$config"
```

같은 창에서 다음 한 줄을 실행해 입력하거나 암호를 확인합니다.

```bash
read -r -p '정리 승인 대상의 작업 ID: ' job
```

입력 후 같은 창에서 계속합니다.

```bash
plan="$HOME/retention-$job.json"
"$server" retention plan --jobs "$job" --output "$plan" --config "$config"
```

계획의 ID·경로·파일 항목을 검토한 후 정비 창에서 적용합니다.

```bash
"$server" retention apply --plan "$plan" --confirm --config "$config"
```

콘솔 **7 저장 공간·정리**에서도 같은 범위와 계획 ID를 확인하고 `y`를 입력합니다. I/O 중단 시 원인을 해결한 뒤 같은 계획과 journal로 이어서 처리합니다. 남겨진 자료를 수동 재수집하거나 재귀 삭제하기 전에 보존 상태를 확인하세요.

콘솔 정리 미리보기에는 계획 ID와 보존·처리 대상이 표시됩니다. 7번에 후보가 하나면 Enter로 계획을 확인합니다. 9번의 Enter는 트랙 상한 정리 계획을 조회합니다.

11번에서 정책 값을 입력할 때 Enter는 현재 값을 유지합니다. 적용은 각 요약을 검토한 뒤 확인합니다.

- **정상 결과** — 확인한 실패 접수만 변경되고 남겨 둘 작업과 원본을 다시 조회할 수 있습니다.
- **안 되면** — 계획과 실행 결과가 다르면 작업 ID와 정비 기록을 보존하고 다시 미리보기합니다.

## 공개 릴리스 보관과 기간 만료

**서버 운영자 / Linux 서버 Bash**. 콘솔 **11 버전 보관 정책**에서 트랙당 기본 10개·7일과 프로젝트별 설정을 확인합니다. 개수 0은 제한 없음이며 보관 0일은 별도 purge 계획을 즉시 만들 수 있는 상태입니다. 미리보기 변경안을 확인한 뒤 `y`를 입력해 저장합니다. 설정을 저장한 뒤 적용 계획은 별도로 만듭니다.

```bash
"$server" retention-policy show --config "$config"
"$server" release prune --dry-run --config "$config"
```

현재·직전 권장판 및 pending/processing 참조를 보호합니다. 정비 창에서 진행 중 작업이 끝났는지 확인하고 첫 archive 전에 [오프라인 백업](#오프라인-백업과-복원)을 검증하세요. 콘솔 **9 버전 정리**에서 보관과 영구 삭제의 계획을 각각 검토하고 `y`로 확인합니다.

### 공개판 보관

```bash
prune="$HOME/prune-$(date -u +%Y%m%dT%H%M%SZ).json"
"$server" release prune --plan "$prune" --config "$config"
```

미리보기의 `plan.planId`, 대상 버전, 보호 사유와 파일 목록을 확인합니다. 적용을 승인한 경우 같은 셸에서 다음 블록을 실행하고 검토한 ID를 직접 입력하세요. 저장된 계획의 ID가 입력과 일치하면 서버가 `--plan`의 지문과 현재 저장소를 다시 검증합니다.

```bash
read -r -p '검토한 보관 계획 ID: ' plan_id || plan_id=''
```

같은 Bash에서 입력한 계획 ID를 대조합니다.

```bash
  python3 -c 'import json, sys; from pathlib import Path; sys.exit(0 if json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))["planId"] == sys.argv[2] else "Plan ID mismatch")' "$prune" "$plan_id" &&
  "$server" release prune --apply --plan "$prune" --confirm --config "$config"
```

- **정상 결과** — 확인한 보관 대상만 회수되고 보호할 권장판이 유지됩니다.
- **안 되면** — 대상이 바뀌었거나 리비전이 일치하지 않으면 목록부터 다시 조회합니다.

### 기간 만료 영구 삭제

보관 기간이 지난 자료의 영구 삭제는 새 계획으로 준비합니다.

```bash
purge="$HOME/purge-$(date -u +%Y%m%dT%H%M%SZ).json"
"$server" release purge --plan "$purge" --config "$config"
```

미리보기의 `plan.planId`, 대상과 보존 기한을 확인합니다. 영구 삭제를 승인한 경우 같은 셸에서 검토한 삭제 계획 ID를 직접 입력하세요. ID가 일치하고 서버의 지문·저장소 검증이 통과해야 적용됩니다.

```bash
read -r -p '검토한 영구 삭제 계획 ID: ' plan_id || plan_id=''
```

같은 Bash에서 입력한 계획 ID를 대조합니다.

```bash
  python3 -c 'import json, sys; from pathlib import Path; sys.exit(0 if json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))["planId"] == sys.argv[2] else "Plan ID mismatch")' "$purge" "$plan_id" &&
  "$server" release purge --apply --plan "$purge" --confirm --config "$config"
```

콘솔 **9 버전 정리**에서는 표시된 계획 ID와 대상을 확인하고 `y`를 입력합니다. 계획 ID 직접 입력은 위 CLI 예시의 대조 단계입니다. 특정 판의 보관은 `release delete`에 프로젝트·환경·채널·플랫폼·버전과 계획 파일을 지정합니다. 정상 보관은 payload를 archive로 이동하며 ID·승격·감사 이력을 보존합니다.

ID가 일치하지 않으면 검토한 계획 파일을 확인합니다. 오래된 계획은 현재 HEAD를 다시 조회해 검토합니다. 중단 journal이 있으면 지원하는 서버로 같은 계획을 복구합니다.

첫 archive는 권위 형식 1을 2로 올리며 이미 형식 3인 저장소는 3을 유지합니다. 구 서버 원복 전에 형식 지원을 확인합니다. 활성화할 백업은 현재 archive 상태를 포함해야 합니다. [프로젝트 정보의 형식 호환](server.md#프로젝트-이름과-이미지)

- **정상 결과** — 승인한 만료 대상만 지워지고 대상과 결과가 기록됩니다.
- **안 되면** — 보존 대상이 섞여 있거나 확인 값이 달라지면 적용을 중지하고 새 계획을 확인합니다.

## 저장소 형식 조회

**운영자 / Linux 서버 Bash**에서 현재 설정과 활성 서버의 지원 형식을 조회합니다.

```bash
"$server" release format --config "$config"
"$server" promotion migrate --dry-run --config "$config"
```

현재 파일 저장소에서 승격 형식 확인은 `ready=true`, `applyRequired=false`를 반환합니다. 구형·혼합·손상 root가 보고되면 현재 자료와 백업을 보존하고 별도 이관 계획을 검토하세요.

- **정상 결과** — 현재 저장소 상태가 표시되고 조회 결과에서 승인된 경로와 형식을 대조할 수 있습니다.
- **안 되면** — 기존·혼합·손상 형식이 표시되면 변경을 중지하고 대상과 백업 상태를 확인합니다.

## 프로젝트 이름과 이미지

### 미리보기와 적용

**서버 운영자 / Linux 서버 Bash**에서 작업합니다. 운영 설정과 현재 서버 게시본을 사용하고, 프로젝트에 사용할 PNG 또는 JPEG 원본을 승인 경로로 준비하세요. hero와 thumbnail은 각 5 MiB, 각 축 4096px까지입니다. 콘솔에서는 **15 프로젝트 정보**를 선택할 수 있습니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
"$server" project-info show --project demo --config "$config"
"$server" project-info set --project demo --display-name 'DT Simulator' \
  --hero /dt/store/ftp-inbox/demo-hero.png --thumbnail /dt/store/ftp-inbox/demo-thumb.jpg --config "$config"
```

현재 값과 변경 후 이름·이미지의 해시 및 크기를 비교하고 프로젝트 ID를 입력합니다. `set`에 생략한 값은 유지됩니다. 다음 목록 조회에서 권한 있는 일반·개발자 런처가 바뀐 정보를 표시합니다.

표시가 지연되면 목록 조회, 정확한 프로젝트와 권한, 현재 이미지 해시를 확인합니다. 표시 대체는 로컬 설정과 내장 화면을 따릅니다. 서버가 변경 중이거나 미리보기가 오래됐다면 현재 게시본으로 다시 시작하세요.

- **정상 결과** — 조회 결과와 다음 런처 목록에 의도한 이름·이미지가 나타납니다.
- **안 되면** — 서명, 대상 프로젝트와 현재 리비전을 확인하고 미리보기를 다시 실행합니다.

### 해제와 원복

**같은 운영자·서버 세션**에서 현재 표시값을 확인한 뒤 아래 중 필요한 명령 하나를 선택합니다. `unset`의 `--field` 생략은 세 값 모두 해제이며 `rollback`은 해당 프로젝트의 직전 설정을 적용합니다. 둘 다 미리보기와 프로젝트 ID 확인을 거칩니다.

```bash
"$server" project-info unset --project demo --field hero --config "$config"
"$server" project-info rollback --project demo --config "$config"
```

정상 결과는 서버 조회와 다음 런처 목록에서 의도한 표시를 확인하는 것입니다. 동시 변경 거부 시 대상의 현재 상태를 다시 확인하세요. 반입 원본은 운영자가 관리합니다.

- **정상 결과** — 표시 정보가 지정한 상태로 돌아오고 서버와 런처에서 같은 결과를 확인할 수 있습니다.
- **안 되면** — 동시 변경이 거부되면 현재 리비전과 상태를 다시 확인합니다.

### 업데이트와 원복 호환

최초 실제 변경은 서버 권위 HEAD와 Catalog를 형식 3으로 올립니다. 클라이언트에 전송되는 서명 Catalog는 형식 2입니다. 서버 업데이트·원복은 같은 배타 잠금에서 형식 호환성을 확인하며, 형식 2까지만 읽는 서버 후보는 서비스 중지 전에 거부됩니다.

최초 릴리스 archive가 먼저 형식 2를 게시했어도 프로젝트 정보 변경 이후에는 형식 3을 사용합니다. [서버 업데이트](server.md#업데이트와-원복) · [백업과 보관](server.md)

기존 인증, IP/CIDR와 릴리스 grant를 통과한 PC에 현재 이미지 해시만 제공됩니다. 백업·복원은 현재 및 직전 이미지 inventory와 해시를 확인합니다.

### 로컬 표시 설정

**PC 관리자 / 사용자 화면 설정**에서 서버 프로젝트 ID와 일치한 항목에 로컬 대체 값을 지정할 수 있습니다. 상대 경로의 기준은 화면 설정 파일입니다.

```json
{
  "projects": [{
    "projectId": "demo",
    "displayName": "DT Simulator",
    "heroPath": "assets/projects/demo/hero.png",
    "thumbnailPath": "assets/projects/demo/thumbnail.png",
    "isPinned": true,
    "sortOrder": 0
  }]
}
```

이름·이미지는 서버 프로젝트 정보 → 릴리스 외부 JSON → 로컬 설정 순서를 따릅니다. 서버 이미지 검증 실패 시 로컬 이미지나 이름 타일이 표시됩니다. 로컬 파일은 PNG/JPG/JPEG/WebP, 파일당 최대 20 MiB를 사용합니다.

목록 정렬은 고정 항목, sortOrder, 표시 이름순입니다. `visibleToProfiles`는 로컬 필터입니다. 설정을 다시 읽어 허용 프로젝트에 적용되고 있는지 확인하세요.

- **정상 결과** — 설정을 다시 읽은 뒤 등록 범위에서 이름·이미지의 변경 결과를 확인할 수 있습니다.
- **안 되면** — 서버 이미지 검증, 로컬 파일 경로와 사용자 설정을 확인합니다.

## 서버 시작과 접수 오류

실패 시 오류 묶음에서 단계·종료 코드·전달용 로그·지원 ID를 확인합니다. 키와 등록 설정 전문은 공유하지 않고 도구가 표시한 전달용 로그를 사용합니다. [증상별 진단](../troubleshooting.md#서버와-반입-문제)

### 목록 조회가 503으로 끝날 때

런처가 배포 목록 요청에서 503을 받으면 최대 세 번 더 요청합니다. 15초 한도는 첫 503을 받은 시점부터 재요청의 응답 헤더를 받을 때까지입니다. 최초 요청, 목록 본문과 서명 검증은 기존 시간 제한을 따릅니다. 1초, 2초, 4초의 기본 간격과 서버가 보낸 대기 시간 중 더 긴 값에 최대 0.4초를 더합니다. 계산한 간격이 남은 시간 안에 들어갈 때 다시 요청합니다. 서버 writer 대기 상한은 30초입니다. 한 번의 대기 실패를 복구할 기회를 주되 같은 지연을 반복해서 기다리지 않도록 재시도 시간을 정했습니다.

**Linux 패키징 배포 서버 / 운영 계정**에서 서비스 로그의 `DistributionStorageUnavailable`을 발생 시각과 대조합니다. `writer-contention`은 쓰기 잠금이 대기 한도 안에 풀리지 않은 경우입니다. `storage-error`는 단계와 오류 종류를 확인하고 저장소 권한·용량·마운트와 서비스 상태를 점검합니다. 런처에서 계속 실패하면 표시된 지원 ID를 함께 기록합니다.

### 자동 접수 중 수동 접수가 실패할 때

**Linux 패키징 배포 서버 / 운영 계정**에서 `uedt-server app status`로 진행 작업과 게시 상태를 확인합니다. 호환용 `ingest`를 썼다면 같은 서버 설정으로 서버 프로그램의 `list`와 `inspect <작업 ID>`도 확인합니다. 프로젝트·환경·채널·OS·버전과 패키지 해시를 원본 기록과 대조합니다.

- 같은 패키지가 접수됐으면 기존 작업 ID로 검사·승인 또는 이미 진행 중인 `app add` 세션을 이어갑니다. 이미 게시됐다면 권장판을 확인합니다.
- 작업이나 게시 기록을 찾을 수 없으면 이전 로그와 원본 또는 보존 경로를 먼저 확인합니다. 자동 접수가 끝난 뒤 원본이 남아 있는 경우에만 기존 접수 절차를 다시 실행합니다.

## 번들 제작

**배포 도구 담당 / Linux 또는 WSL의 저장소 루트**에서 .NET 8 SDK와 Python 3을 사용합니다. Microsoft의 .NET 8 지원은 2026년 11월 10일에 종료됐습니다. [공식 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

```bash
dotnet publish src/UeDtLauncher.DistributionServer -c Release -r linux-x64 --self-contained true -o publish/dt-server
dotnet publish src/UeDtLauncher -c Release -r linux-x64 --self-contained true -o publish/dt-cli
python3 tools/build-dt-setup-bundle.py --server publish/dt-server --cli publish/dt-cli --output publish/dt-bundle
```

번들과 SHA-256을 전달합니다. 제작기에서 ELF나 glibc 검사가 실패하면 대상 OS 및 게시본의 아키텍처·네이티브 의존성을 확인합니다. [Rocky 재현 절차](../../tools/docker/prod-server/README.md)

- **정상 결과** — 번들과 SHA-256이 생성됩니다.
- **안 되면** — ELF나 glibc 확인에 실패하면 게시본의 아키텍처와 대상 OS 의존성을 확인합니다.
