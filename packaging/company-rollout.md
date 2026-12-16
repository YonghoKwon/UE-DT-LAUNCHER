# DT 런처 {{VERSION}} 반영 가이드

{{PRIVATE_NOTICE}}

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

## 회사 값

**1. 표 채우기**

표의 **회사 값** 칸에 운영자가 확인한 값을 적습니다. 빈 칸은 이전에 저장한 값으로 채웁니다. 비밀번호, 키 암호, 토큰은 입력하지 마세요.
기존 Linux와 신규 Linux의 계정이나 설치 상위 폴더가 다르면 **Linux 새 PC 계정**, **Linux 새 설치 상위 폴더**를 따로 채웁니다. 기존 런처의 상위 폴더가 다른 계정의 홈이면 신규 상위 폴더를 별도로 지정합니다. 공용 PC를 쓰지 않으면 두 공용 PC 칸에는 예시 값을 적어도 됩니다. 공용 PC가 여러 대면 이번에 배치할 PC의 계정과 폴더를 지정합니다.

{{VALUE_TABLE}}

**2. 변환 파일 받기**

[변환 파일](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{{COMMIT}}/tools/Convert-CompanyRollout.ps1)을 열고 **Download raw file**로 받아 공개 가이드와 같은 폴더에 둡니다.

**3. 변환 실행**

그 폴더에서 Windows PowerShell을 열고 실행합니다.

```powershell
# [Windows PC] 로그인한 Windows 계정
powershell -NoP -EP Bypass -File .\Convert-CompanyRollout.ps1 -Guide .\UPDATE-GUIDE-{{VERSION}}.md
```

같은 버전의 회사용 가이드가 이미 있거나, 새로 적은 값과 이전 저장값을 섞어 쓰면 확인을 요청합니다. 사용될 값을 확인하고 저장하려면 `y`를 입력합니다.

정상 화면 · `회사용 가이드 · ...`

**4. 회사용 가이드 열기**

탐색기 주소 칸에 `%LOCALAPPDATA%\UE-DT-Launcher\CompanyRollout`을 입력하고 `COMPANY-UPDATE-{{VERSION}}.md`를 엽니다. 같은 폴더의 `site-values.json`은 다음 버전에서도 쓰는 회사 값입니다. 두 파일을 승인된 사내 위치에 보관합니다.

## 시작 버전과 바뀐 점

{{START_VERSION}}

## 서버에 올릴 파일 6개

서버 운영 계정 FTP에서 아래 6개를 모두 **`~/uedt-upload` 한 곳**에 바이너리 모드로 올립니다. 폴더가 없으면 FTP에서 만듭니다.

| 파일 |
|---|
| `ue-dt-server-rhel84.tar.gz` |
| `ue-dt-server-rhel84.tar.gz.sha256` |
| `ue-dt-launcher-{{VERSION}}-linux-x64.zip` |
| `ue-dt-launcher-{{VERSION}}-linux-x64.release.json` |
| `ue-dt-launcher-{{VERSION}}-windows-x64.zip` |
| `ue-dt-launcher-{{VERSION}}-windows-x64.release.json` |

🟦 패키징 서버 · 🟧 Linux 스트리밍 서버 · ⬜ Windows PC · ⬛ 개발 PC

## 목차

기존 장비는 **1 → 3 → 5장**입니다. 새 서버는 **2장**, 새 Linux는 **4장**, 새 Windows는 **6장**입니다. 7장은 주의사항, 8장은 새 3D 앱 등록, 9장은 짧은 명령 모음, 10장은 제거와 복구입니다. 장 안의 번호만 순서대로 실행합니다. [부록](#package-fields)에 3D 앱 패키지 필드가 있습니다.
정상 화면의 `...`에는 실제 경로 등이 들어갑니다. 출력이 다르면 장비·호스트·계정, 마지막 결과 한 줄과 로그 경로를 기록해 전달하세요.

<!-- contents:begin -->
{{CONTENTS}}
<!-- contents:end -->

## 1. 패키징 서버 업데이트

> **🟦 패키징 서버** · 기존 서버와 런처 권장판 갱신

[장비 · 계정] 패키징 서버 · `demo-server-user`

### 1/2 파일 올리기

[장비 · 계정] FTP에서 패키징 서버 · `demo-server-user`

앞 표의 파일 6개를 `~/uedt-upload`에 올립니다.

정상 화면 · 6개 파일 전송 완료

### 2/2 서버와 런처 권장판 반영

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

SSH의 접속 대상이 **패키징 서버**인지 `hostname`으로 확인합니다. `su - demo-server-user`로 바꾼 뒤 `id -un`에서 계정을 확인합니다. 기존 시작 버전 도구는 첫 줄에 장비를 표시하지 않습니다. 현재판과 새 버전, 정리 계획을 확인한 뒤 `y`를 입력합니다. 키 백업 암호는 묻는 화면에서 입력합니다.

```bash
# [패키징 서버] demo-server-user
uedt-server update --code {{CODE}}
```

정상 화면 · `✅ update 완료 · 로그 ...`

암호화한 키 백업은 승인된 별도 저장소에 보관합니다. 중단되면 같은 명령을 다시 실행합니다. 명령이 PATH에 없으면 `~/bin/uedt-server`로 실행합니다.

여기까지 하면 이 장은 끝입니다.

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server update` | 승인 파일 반영과 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 2. 패키징 서버 처음 설치

> **🟩 처음 설치 · 🟦 패키징 서버** · 신규 서버 구성과 연결 점검

[장비 · 계정] 패키징 서버 · `demo-server-user` 및 nginx 관리자

Rocky/RHEL 8.4 x86-64(glibc 2.28), Python 3, GNU tar와 점검 도구(`awk`, `bash`, `curl`, `df`, `findmnt`, `getconf`, `install`, `loginctl`, `openssl`, `pgrep`, `realpath`, `ss`, `systemctl`)를 준비합니다. 운영 계정에 쓰기·실행 권한이 있고 여유 공간이 충분한 로컬 XFS의 `/dt`를 준비하고 사용자 systemd와 linger를 켭니다.

배포 서버용 18500번 포트는 비워 둡니다. 설치 전 **nginx 관리자(root)**가 다음을 준비합니다.

1. 시스템 nginx를 설치·시작하고 `nginx -T`로 80번 포트의 기본 서버(`default_server`)와 설정 파일 위치를 확인합니다. 다른 사이트가 이미 기본 서버를 쓰면 담당자가 먼저 정리 방법을 정합니다.
2. `/etc/nginx/conf.d/ue-dt-updates.conf`가 이미 있으면 링크가 아닌 일반 파일인지 확인합니다. 인계서 적용 시 기존 파일을 백업하고 교체합니다. 대상 파일이 없으면 승인 호스트의 사이트를 추가하며 별도 기본 사이트는 유지합니다.
3. `nginx -t`가 성공하면 `systemctl reload nginx`로 다시 읽고 80번 포트의 HTTP 응답을 확인합니다.

### 1/5 번들 준비

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 앞의 파일을 올린 뒤 실행하세요.

```bash
# [패키징 서버] demo-server-user
{{SERVER_INIT}}
```

정상 화면 · `✅ init 완료 · 로그 ...`

### 2/5 설정하고 설치

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어간 같은 운영 계정에서 계속합니다. 앞에서 표시한 `company-dt-setup.conf`를 엽니다. `operatorUser`는 `demo-server-user`,
`publicUrl`은 `http://updates.example.test:80`, `signingKeyId`는 `demo-signing-id`처럼 새로 만들 서명키의 이름을 넣습니다. `init apply`의 설치 단계가 서명키와 공개키를 만듭니다. 새 서버의 `/dt/keys`에 `signing.pem`이나 `release-public.pem`을 미리 배치하면 `Unmanaged destination`으로 설치가 중단됩니다.
새 서버는 `nginxMode`에 `cutover`, `legacyProbe`에는 `/catalogs/general/catalog.json`처럼 `/`로 시작하는 파일 경로를 넣습니다. 정적 배포를 병행하는 `coexist`는 설치 전에 기존 `/dt/ue-dt-updates`가 있고 점검 경로가 HTTP 200을 반환하는지 확인합니다.

```bash
# [패키징 서버] demo-server-user
b="$HOME/uedt-bundle/release-{{VERSION}}/ue-dt-server-rhel84"; d="$HOME/bin/uedt-server"
mkdir -p -m 700 "$HOME/bin" &&
[[ ! -L $HOME/bin && -O $HOME/bin ]] &&
[[ ! -L $d && ( ! -e $d || -f $d && -O $d ) ]] &&
cp -nT -- "$b/tools/uedt-server" "$d" &&
[[ ! -L $d && -f $d && -O $d ]] &&
cmp -s -- "$b/tools/uedt-server" "$d" &&
chmod 700 -- "$d" && "$d" init apply --version {{VERSION}}
```

정상 화면 · `✅ init apply 완료 · 로그 ...`

### 3/5 nginx 적용

[장비 · 계정] 패키징 서버 · nginx 관리자

설치 로그가 가리키는 `admin-request.txt`를 nginx 관리자에게 전달합니다. 관리자는 인계서대로 적용하고 `nginx -t` 성공 뒤 다시 읽힙니다.

정상 화면 · `nginx: configuration file ... test is successful`

### 4/5 연결 확인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 돌아옵니다.

```bash
# [패키징 서버] demo-server-user
~/bin/uedt-server init verify --version {{VERSION}}
```

정상 화면 · `✅ init verify 완료 · 로그 ...`. nginx 적용 뒤 이 검증의 로그에서 공개·루프백 Catalog는 HTTP 401, `legacyProbe`는 `cutover`일 때 404 또는 `coexist`일 때 200인지 확인합니다.

연결 확인을 마친 뒤 첫 배포 전에 새 서명키를 암호화해 백업하고 승인된 오프라인 위치에 보관합니다. [배포 서명키 백업](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{{COMMIT}}/docs/operations/server.md#배포-서명키)

### 5/5 첫 PC용 권장판 준비

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

PC를 등록하기 전에 [8장 첫 PC용 배포 준비](#first-server-apps)의 1~3번을 마칩니다.

정상 화면 · `✅ app status 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server init` | 새 서버 설정과 설치 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 3. Linux 런처 업데이트

> **🟧 Linux 스트리밍 서버** · 기존 런처 갱신과 온라인 확인

[장비 · 계정] Linux PC · `demo-linux-user`

### 1/1 런처 업데이트

[장비 · 계정] Linux PC Bash · `demo-linux-user`

1장이 끝난 뒤 SSH의 접속 대상이 **기존 Linux 스트리밍 서버**인지 `hostname`으로 확인합니다. `su - demo-linux-user`로 바꾼 뒤 `id -un`에서 계정을 확인합니다. 기존 시작 버전 도구는 첫 줄에 장비를 표시하지 않습니다. **등록된 런처가 여러 개 있습니다**가 표시될 때만 `uedt-linux setup`에서 대상을 선택하고 업데이트 명령을 다시 실행합니다.

```bash
# [Linux 스트리밍 서버] demo-linux-user
uedt-linux update
```

정상 화면 · `OK active={{VERSION}} doctor=ok log=...`

**다른 런처 업데이트가 진행 중입니다**가 나오면 작업이 끝난 뒤 같은 명령을 실행합니다. 명령이 PATH에 없으면 `~/bin/uedt-linux update`를 씁니다.

여기까지 하면 이 장은 끝입니다.

### [선택] 권한 오류가 나왔을 때만

[장비 · 계정] Linux PC Bash · `demo-linux-user`

짧은 명령에서 **런처 업데이트 확인 실패 · 업데이트 폴더의 위치 또는 권한 문제**가 나온 뒤 활성 런처 확인에 실패하면 아래 블록을 사용합니다.
`staging`이나 `launcher-update-state`에 그룹 쓰기 권한이 남아 있을 때 발생합니다. 위치가 바뀌었거나 다른 오류만 나오면 오류와 로그 경로를 운영자에게 전달합니다.
아래 블록은 런처 폴더, 설정 파일과 권한을 바꿀 폴더를 보여 줍니다. 같은 설치의 경로가 맞으면 터미널에서 `y`를 입력합니다. 경로가 다르면 입력하지 말고 취소한 뒤 회사 값을 확인합니다.
설치 폴더 안의 `staging`·런처 전용 경로 세 곳과 본인 전용으로 확인된 설정 폴더(본인 소유, 링크·마운트·`$HOME`·setgid·sticky 아님, 바로 아래 항목 모두 본인 소유)에서만 그룹·기타 쓰기를 없앱니다. 전용으로 확인되지 않은 설정 폴더는 권한을 바꾸지 않고 런처 폴더 복구만 진행합니다. 이 때문에 짧은 명령 확인이 보류되면 공용·공유 폴더 확인 안내가 표시됩니다. 내부의 다른 자료는 그대로 둡니다.

```bash
# [Linux 스트리밍 서버] demo-linux-user
{{LINUX_REPAIR}}
```

정상 화면 · `OK active={{VERSION}} doctor=ok log=...`




#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-linux update` | 런처 활성화와 온라인 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 4. Linux 런처 처음 설치

> **🟩 처음 설치 · 🟧 Linux 스트리밍 서버** · 배치·등록·앱 다운로드

[장비 · 계정] Linux 스트리밍 서버 · `demo-new-linux-user`

x86-64, glibc 2.28 이상, Python 3과 `readelf`가 필요합니다. 두 서버의 계정명이 같아도 접속 장비를 확인합니다.
새 서버의 첫 PC라면 [8장 첫 PC용 배포 준비](#first-server-apps)의 1~3번을 마쳤는지 확인합니다.
기존 서버에서 새 앱을 처음 실행할 PC라면 [8장](#8-3d-앱-패키지-올리기와-등록) 6/7에서 해당 앱의 권장판을 지정한 뒤 진행합니다.

### 1/8 반입 폴더 준비

[장비 · 계정] Linux 스트리밍 서버 Bash · `demo-new-linux-user`

`su - demo-new-linux-user`로 들어갑니다. 이 장비의 `~/uedt-upload`에 두 파일을 받을 준비를 합니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
mkdir -p -m 0700 -- "$HOME/uedt-upload"
```

정상 화면 · 오류 없이 종료되고 Linux 스트리밍 서버의 `~/uedt-upload`가 준비됩니다.

### 2/8 등록 프로필 발급

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. 콘솔에서 **19 등록 프로필 저장**, 프로젝트 ID, **1 일반** 순으로 선택합니다. **패키징 서버 운영 계정 홈**에 PC 이름을 넣은 새 파일로 저장합니다. 예를 들어 `company-enrollment-sample-client-01.json`의 전체 경로를 입력합니다. 같은 이름이 있으면 다른 새 이름을 지정합니다. **등록 프로필 저장**에 나온 전체 경로를 기록하고 `0`으로 나옵니다.

```bash
# [패키징 서버] demo-server-user
~/bin/uedt-server enroll
```

정상 화면 · `등록 프로필 저장 · .../company-enrollment-sample-client-01.json` 뒤에 `✅ enroll 완료`

### 3/8 파일 두 개 받기

[장비 · 계정] Linux 스트리밍 서버에 FTP 반입 · `demo-new-linux-user`

패키징 서버의 **등록 프로필 저장**에 방금 표시된 파일을 고릅니다. Linux 스트리밍 서버의 **`~/uedt-upload/company-enrollment.json`** 이름으로 올립니다. {{LINUX_INSTALL_ZIP_SOURCE}}도 같은 폴더에 올리고, 두 파일의 이름과 소유자를 확인합니다.

정상 화면 · Linux 스트리밍 서버의 `~/uedt-upload`에 두 파일이 보입니다.

### [선택] root 소유 상위 폴더 아래에 설치 폴더 준비

[장비 · 계정] Linux 스트리밍 서버 Bash · 관리자(root)

설치 상위 폴더는 `~/uedt-launchers`입니다. 이 폴더가 없고 바로 위가 root 소유여서 등록 계정이 만들 수 없을 때만 관리자가 실행합니다. 여러 단계가 누락됐다면 최초 누락 폴더부터 승인된 경로를 준비합니다.

```bash
# [Linux 스트리밍 서버] root
r=~demo-new-linux-user/uedt-launchers
mkdir -m 0700 -- "$r" && chown -- demo-new-linux-user "$r" && ls -ld -- "$r"
```

정상 화면 · 만든 폴더가 등록 계정 `demo-new-linux-user` 소유입니다. 기존 폴더에 권한 오류가 있으면 관리자에게 해당 경로를 전달합니다.

### 4/8 런처 설치와 공개 요청 만들기

[장비 · 계정] Linux 스트리밍 서버 Bash · `demo-new-linux-user`

`su - demo-new-linux-user`로 들어갑니다. 새 이름 `sample-client-01`과 설치 상위 폴더를 확인한 뒤 블록을 한 번 붙여넣습니다. 중단됐다면 같은 블록을 다시 붙여넣습니다. 설정은 **`~/uedt-launchers/<새-PC-이름>/launcher.config.json`**에 저장되고 폴더에는 PC 이름이 소문자로 들어갑니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
{{LINUX_NEW_INSTALL_COMMAND}}
```

정상 화면 · `공개 등록 요청 · <절대 경로>.enroll.json`과 `설치 완료 · 승인 후 '~/bin/uedt-linux enroll-finish'를 실행하세요.`가 표시됩니다. SHA-256이 다르면 같은 승인 묶음에서 ZIP을 다시 받습니다. 읽기 권한 오류가 나오면 등록 계정 소유의 ZIP을 다시 반입하거나 관리자에게 화면의 경로와 소유자를 확인해 달라고 요청합니다. 설치 폴더 권한 오류는 화면에 표시된 관리자 명령을 확인합니다.

### 5/8 공개 요청 파일 전달

[장비 · 계정] 패키징 서버에 FTP 반입 · `demo-server-user`

Linux 스트리밍 서버의 **`~/uedt-enroll/<새-PC-이름>/`**에서 화면이 가리킨 **`.enroll.json`만** 패키징 서버 운영 계정의 **`~/uedt-enroll/`**에 올립니다. 대상 폴더가 없으면 운영 계정 홈에서 만듭니다. `enrollment-session.json`은 Linux의 요청 폴더에 둡니다.

정상 화면 · 패키징 서버의 `~/uedt-enroll/`에 요청 파일 한 개가 보입니다.

### 6/8 패키징 서버에서 승인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. **14 신규 PC 등록**에서 `~/uedt-enroll/`에 올린 요청을 선택합니다. PC 이름과 키 지문을 대조하고 확인된 IP/CIDR과 3D 앱 트랙을 지정합니다. **1 다운로드·실행**을 고르고 요약을 확인한 뒤 `y`를 입력합니다. **신규 PC 등록 완료**를 보고 `0`으로 나옵니다. 승인 사실을 Linux 담당자에게 알립니다.

```bash
# [패키징 서버] demo-server-user
~/bin/uedt-server enroll
```

정상 화면 · `신규 PC 등록 완료` 뒤에 `✅ enroll 완료`. 승인 결과는 패키징 서버에 저장되고 다음 단계에서 온라인으로 확인합니다.

### 7/8 Linux 등록 마치기

[장비 · 계정] Linux 스트리밍 서버 Bash · `demo-new-linux-user`

승인 통보를 받고 Linux의 등록 계정으로 돌아옵니다. Linux 요청 폴더의 `enrollment-session.json`을 사용해 온라인으로 확인합니다. 정상 승인 경로에는 Linux로 옮길 응답 파일이 없습니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
~/bin/uedt-linux enroll-finish
```

정상 화면 · `등록 완료 · 온라인 점검 통과 · 이제 'uedt-linux run'으로 3D 앱을 실행할 수 있습니다.` 승인 대기 메시지가 나오면 운영자에게 요청과 허용 주소를 확인한 뒤 다시 실행합니다.

### [선택] 3D 앱을 다른 위치에 설치

[장비 · 계정] Linux 스트리밍 서버 Bash · `demo-new-linux-user`

1. 다운로드 전에 등록 계정이 쓸 수 있는 **앱 전용 상위 폴더**와 그 아래 빈 로컬 설치 폴더를 준비합니다. 런처는 설치 폴더 옆에 잠금 파일을 만들므로 빈 설치 폴더에만 쓰기 권한이 있으면 다운로드가 실패합니다. 기존 공유 폴더의 권한은 변경하지 마세요.
2. `/data/demo-app`을 준비한 설치 경로로 바꾸고 실행합니다. `simple`은 지정 폴더에, `versioned`는 버전별 하위 폴더에 설치합니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
~/bin/uedt-linux location set /data/demo-app --layout simple
```

정상 화면 · `설치 구조와 위치를 저장했습니다. /data/demo-app`

### 8/8 내려받고 설치 위치 확인

[장비 · 계정] Linux 스트리밍 서버 Bash · `demo-new-linux-user`

권장판을 내려받아 설치합니다. 앱 프로세스는 시작하지 않습니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
~/bin/uedt-linux run --no-launch
```

정상 화면 · `OK ... 업데이트 확인을 마쳤습니다. 프로그램 실행을 건너뛰었습니다. log=...` 뒤에 런처 버전 안내가 이어질 수 있습니다.

설치가 끝나면 실제 저장 위치를 확인합니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
~/bin/uedt-linux location show
```

정상 화면 · `단순 폴더 /data/demo-app` 또는 설치 구조와 선택한 배포의 경로가 표시됩니다.

- 단순 폴더나 짧은 폴더는 `단순 폴더` 또는 `짧은 폴더` 줄이 현재 경로입니다. `단순 폴더 /data/demo-app`과 `짧은 폴더 /dt/uedt/demo-city-fix2/app/demo-city/linux-x64`는 현재 경로 예시입니다. `직전 설치 폴더 /data/demo-app.previous`는 이전판 보관 위치입니다.
- 버전별 구조에서 `버전별 폴더`는 상위 폴더입니다. 정확한 배포를 지정해 `선택한 배포 경로`가 표시되면 그 경로를 확인합니다. 권장판을 쓰는 등록은 `트랙 demo-city/prod/stable/linux-x64`와 `버전별 폴더 /dt/uedt/demo-city-fix2/versioned-apps`처럼 트랙과 상위 폴더를 확인합니다. `~/bin/uedt-linux disk status`에서 내려받은 버전의 항목(예: `demo-city · prod/stable · 1.0.0`) 아래로 가서, 현재 상위 폴더에 속하는 경로(예: `/dt/uedt/demo-city-fix2/versioned-apps/demo-city/prod/stable/1.0.0/linux-x64`)를 기록합니다. 목록의 `이전 버전 보관` 항목은 이전판입니다.

가동 중인 서버는 여기서 끝내고 PC 이름, 현재 설치 경로, 마지막 `OK` 줄과 로그 경로를 기록합니다.

여기까지 하면 이 장은 끝입니다.

### [선택] 3D 앱 실행

[장비 · 계정] Linux 스트리밍 서버 Bash · `demo-new-linux-user`

앱 실행을 승인받은 서버에서 진행합니다.

```bash
# [Linux 스트리밍 서버] demo-new-linux-user
~/bin/uedt-linux run
```

정상 화면 · `OK ... 프로그램 시작 확인을 마쳤습니다. log=...`

### [선택] 거절된 요청 다시 보내기

[장비 · 계정] Linux PC Bash · `demo-new-linux-user`

새 PC 이름과 서버가 보낸 서명 거절 문구 전체를 확인한 뒤 `uedt-linux enroll-retry --name <새-PC-이름> --rejection '<서버-거절-문구>'`를 실행합니다. 초기화 화면에 `y`를 입력하라는 문구가 보여도 짧은 명령이 자동으로 응답합니다. 터미널에 따로 입력할 필요 없이 서버가 서명한 거절 문구 전체를 Linux 담당자에게 전달합니다. 새 공개 요청이 만들어지면 5/8부터 진행합니다.

정상 화면 · `운영자에게 새 .enroll.json을 전달하고 승인 후 'uedt-linux enroll-finish'를 실행하세요.`

### [선택] 수동 배포한 Linux 앱 넘겨받기

[장비 · 계정] Linux PC Bash · 런처 등록 계정

3D 앱과 스트리밍을 종료합니다. 설치 대상 바깥에서 실행하고, 예시 경로를 승인된 실제 경로로 바꿉니다.
`uedt-linux adopt /data/demo-app --layout simple`로 먼저 미리 봅니다. `simple`은 고정 폴더, `versioned`는 버전별 하위 폴더를 사용합니다.
앱 실행 여부를 확인할 수 없다고 나오면 운영자가 앱과 스트리밍 서비스의 종료를 직접 확인한 뒤 `--confirm-stopped`를 붙여 다시 미리 봅니다.
미리보기의 `빈 폴더`는 이미 있는 빈 폴더, `새 폴더`는 아직 없어서 적용할 때 만드는 폴더입니다. 수동 파일이 있으면 별도 위치에 보관한 뒤 같은 명령으로 다시 미리 봅니다. `mv -T --no-clobber -- ...`가 나오면 보관 명령의 예시를 화면에 표시한 것입니다. 설치할 대상이 비어 있거나 새 폴더임을 확인한 뒤 `--apply`를 붙여 적용합니다.

정상 화면 · 미리보기는 `OK path=...`로 시작합니다. 작업 폴더가 있으면 `작업 경로 ...`, 보관 명령을 표시할 수 있으면 `mv -T --no-clobber -- ...`가 마지막에 나옵니다. 적용 뒤 `OK path=... version=... · 보존한 작업 폴더 ...`를 확인하고, `uedt-linux location show`로 경로를 확인한 뒤 앱과 스트리밍을 시험합니다.

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server enroll` | 프로필 발급과 PC 요청 승인 |
| `uedt-linux enroll-finish` | 등록 완료 |
| 설치와 공개 요청 | [4장 설치 블록](#48-런처-설치와-공개-요청-만들기) |
| `uedt-linux location` | 앱 설치 위치 변경·확인 |
| `uedt-linux run` | 내려받기 또는 실행 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 5. Windows 런처 업데이트

> **⬜ Windows PC** · 기존 바로가기에서 갱신과 확인

[장비 · 계정] Windows PC · 기존 런처를 사용한 계정

### 1/1 화면에서 업데이트 확인

[장비 · 계정] Windows PC · 기존 런처를 사용한 계정

1. 1장이 끝나면 기존 바로가기로 런처를 엽니다.
2. **런처 업데이트 준비됨 — 완전 종료 후 다시 열면 적용** 안내가 나오면 진행 중인 작업을 마치고 알림 영역에서 **완전 종료**를 누릅니다.
3. 같은 바로가기로 런처를 다시 엽니다.
4. 메인 창에서 **새 버전 · 업데이트 확인**을 누릅니다. 버튼이 **업데이트 확인**으로 표시되면 그 버튼을 누릅니다.
5. 창의 **런처 버전**과 **커밋**을 `{{VERSION}}`, `{{COMMIT}}`과 대조합니다.

기존 런처가 이미 열려 있거나 준비 안내가 나오지 않으면 알림 영역의 **새 버전 확인**에서 다운로드 확인을 다시 시작합니다. **런처 업데이트 준비됨**으로만 표시될 수 있습니다. 메인 창과 알림 영역의 **업데이트 확인**은 실행 중인 런처와 온라인 연결을 점검합니다. 처음 설정 안내가 나오면 그 화면부터 마칩니다. 오류가 나오면 지원 ID를 기록하고 [7장 지원 절차](#7-주의사항)를 확인합니다.

정상 화면 · **활성 슬롯 · 검증 통과 ({{VERSION}})** / **온라인 연결 · 성공**

### [선택] 3D 앱 저장 공간 정리

[장비 · 계정] Windows PC · 앱을 설치한 등록 계정

**내 프로그램 → 프로젝트 상세**에서 현재 설치나 이전 보관의 **삭제**, 이 등록의 **모두 삭제**를 선택합니다. 종료됐거나 취소된 작업 기록만 남은 경우에도 삭제 확인을 진행할 수 있습니다. 진행 중인 작업이나 설치 복구가 남아 있으면 [10장](#10-제거와-복구)의 안내에 따릅니다.

정상 화면 · **3D 앱 삭제 완료**

여기까지 하면 이 장은 끝입니다.

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `업데이트 확인` | Windows 런처 상태 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 6. Windows 런처 처음 설치

> **🟩 처음 설치 · ⬜ Windows PC** · 일반 PC와 공용 PC 배치·등록

[장비 · 계정] Windows PC · 실제 사용자 → 서버 · `demo-server-user` → Windows PC · 같은 사용자

일반 PC는 1/4부터 시작합니다. 공용 PC는 아래 **[선택] 공용 PC 준비**에서 배치를 마친 후 2/4를 진행합니다.
새 서버의 첫 PC라면 [8장 첫 PC용 배포 준비](#first-server-apps)의 1~3번을 마쳤는지 확인합니다.
기존 서버에서 새 앱을 처음 실행할 PC라면 [8장](#8-3d-앱-패키지-올리기와-등록) 6/7에서 해당 앱의 권장판을 지정한 뒤 진행합니다.

운영자가 [4장의 프로필 저장 단계](#28-등록-프로필-발급)에서 Windows PC 이름을 넣은 새 파일을 저장합니다. **등록 프로필 저장**에 방금 나온 파일을 Windows 반입 폴더에 `company-enrollment.json` 이름으로 옮깁니다.

<a id="1단계--ftp-전송과-일반-pc-처음-설정"></a>

### 1/4 일반 PC에 압축 풀기

[장비 · 계정] Windows 일반 PC · 실제 사용자

1. 서버 운영자에게 {{WINDOWS_INSTALL_ZIP_SOURCE}}과 `company-enrollment.json`을 받습니다.
2. 반입 폴더에서 PowerShell을 열고 아래 명령을 붙여넣습니다.

   ```powershell
   # [Windows PC] 로그인한 Windows 계정
   if ((Get-FileHash -LiteralPath .\launcher-win-x64.zip -ErrorAction Stop).Hash -ieq
       '{{WINDOWS_SHA}}') { 'OK' } else { '다름' }
   ```

   정상 화면 · `OK`. `다름`이면 멈추고 승인 ZIP을 다시 받습니다.

3. ZIP을 오른쪽 클릭하고 **모두 압축 풀기**를 누릅니다.
4. 대상 칸에 `%LOCALAPPDATA%\UE-DT-Launcher\Windows`를 입력해 풉니다. 그곳에 이미 런처가 있으면 새 빈 폴더를 고릅니다.
5. 압축을 푼 폴더에 프로필을 넣고 `UeDtLauncher.exe`를 엽니다.

기존 런처가 남아 있으면 `%LOCALAPPDATA%\UE-DT-Launcher\Windows-{{VERSION}}`처럼 새 빈 폴더에 풀고 기존 런처와 앱 파일을 보존합니다.
승인된 D:·E:의 로컬 NTFS 사용자 폴더도 쓸 수 있습니다. 예를 들어 `C:\Demo Launcher`에 다른 계정의 쓰기 권한이 있으면 업데이트 파일의 바꿔치기를 막기 위해 거부됩니다. 현재 사용자 전용 LocalAppData 폴더를 사용하거나 운영자에게 전용 폴더를 확인합니다. 경로 오류가 나오면 표시된 경로와 지원 ID를 전달합니다.

런처 폴더에는 EXE와 업데이트 슬롯이 있고, 3D 앱은 프로젝트별 위치에 설치됩니다. **짧은 설치 폴더 선택**이 나오면 경로와 **남은 공간**·**필요한 공간**을 확인해 **이 폴더로 설치**를 누르거나 **다른 폴더 고르기**로 짧고 쓸 수 있는 빈 로컬 폴더를 지정합니다. 기존 3D 앱 설치는 현재 위치에 남습니다.

정상 화면 · **등록 계속**

회사에서 만든 서명 없는 프로그램을 처음 열 때 Windows 보호 경고가 뜰 수 있습니다. 운영자에게 승인한 파일인지, Windows 정책에 따라 어떻게 실행할지 확인하세요.

### 2/4 Windows에서 등록 요청 보내기

[장비 · 계정] Windows PC · 런처를 실제 사용할 계정

**프로필 파일 선택**에서 받은 프로필을 고르고 **등록 계속**을 누릅니다. 프로필 발급 출처 확인 화면에서 서명 키와 지문을 운영자에게 받은 값과 대조합니다. 배정받은 새 PC 이름으로 **등록 요청 만들기**를 누릅니다. **공개 요청 파일 만들기** 후 **폴더 열기**를 누르고 선택된 `.enroll.json`만 서버 운영자에게 전달합니다.

정상 화면 · **전달 후 등록 확인**

### 3/4 서버에서 승인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 받은 요청을 서버의 `~/uedt-enroll`에 올립니다. 폴더가 없으면 FTP에서 운영 계정의 홈에 `uedt-enroll`을 만듭니다.
**14 신규 PC 등록**에서 PC 이름·키 지문을 대조합니다. 운영자가 PC 화면의 주소와 서버 관측 주소를 대조한 뒤 IP/CIDR과 3D 앱 트랙을 입력합니다. 단일 IPv4 `192.0.2.24`를 승인할 때는 `192.0.2.24/32`를 씁니다. NAT나 여러 어댑터로 주소가 다르면 서버가 허용할 주소를 담당자에게 확인합니다. 이어서 **1 다운로드·실행**을 선택합니다. 요약을 확인한 뒤 `y`를 입력하고 **신규 PC 등록 완료**를 본 뒤 `0`으로 나옵니다.

```bash
# [패키징 서버] demo-server-user
~/bin/uedt-server enroll
```

정상 화면 · `✅ enroll 완료`

### 4/4 Windows에서 등록 확인

[장비 · 계정] Windows PC · 처음 요청한 계정

승인 통보 뒤 **전달 후 등록 확인**을 누릅니다. 이미 확인을 시도했다면 **등록 다시 확인**을 누릅니다.
**등록 완료 · 기본 런처 확인 완료**가 나오면 **바로가기 만들기**를 눌러 결과를 확인합니다.
같은 등록의 기존 바로가기는 백업 위치가 표시됩니다. 다른 등록의 같은 이름 바로가기는 보존되며 새 링크에 폴더 이름이 붙을 수 있습니다. 바탕 화면과 시작 메뉴에서 표시된 결과를 확인합니다.
**업데이트 확인**을 눌러 버전 {{VERSION}}을 확인합니다. 기본 런처 확인이 실패하면 지원 ID를 전달하고 **기본 런처 다시 확인**을 누릅니다.

정상 화면 · **신규 설치 · 기본 런처 확인** / **온라인 연결 · 성공**

**일반 PC는 여기까지.**

여기까지 하면 이 장은 끝입니다.

### [선택] 공용 PC 준비

[장비 · 계정] Windows 공용 PC · 폴더는 관리자 / 배치와 시작은 `DEMO\DemoUser`

관리자와 실제 사용자는 각각 자신의 PowerShell에서 아래 블록을 먼저 실행합니다. 승인 파일 반입 폴더에서 스크립트의 SHA-256을 대조하고 같은 바이트를 메모리에 불러옵니다. 이 방법은 Windows PowerShell에서 인터넷으로 받은 미서명 파일의 직접 실행이 제한되어도 파일 차단 표시나 실행 정책을 바꾸지 않습니다.

```powershell
# [Windows PC] 관리자 또는 DEMO\DemoUser
if ($true) {
  $uedtPrep = $null; $hasher = [Security.Cryptography.SHA256]::Create()
  try { $bytes = [IO.File]::ReadAllBytes((Join-Path $PWD 'prepare-launcher-folder.ps1'))
    $actual = [BitConverter]::ToString($hasher.ComputeHash($bytes)).Replace('-', '')
  } finally { $hasher.Dispose() }
  if ($actual -ine '{{WINDOWS_PREPARE_SHA}}') { throw '승인 준비 스크립트 SHA-256이 다릅니다.' }
  $uedtPrep = [scriptblock]::Create([Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF))
  'OK' }
```

정상 화면 · `OK`. SHA-256이 다르다는 오류가 나오면 승인 도구를 다시 받습니다.

관리자 PowerShell에서 승인 도구를 아래 예시처럼 실행해 빈 공용 설치 폴더의 권한을 준비합니다.

```powershell
# [Windows PC] 관리자 계정
$folder = 'D:\Demo Launcher'
$account = 'DEMO\DemoUser'
if ($uedtPrep -isnot [scriptblock]) { throw '먼저 준비 도구의 SHA-256을 대조하고 OK를 확인하세요.' } else {
  & $uedtPrep -LauncherFolder $folder -RunAsAccount $account
}
```

정상 화면 · `✅ 업데이트 폴더 권한 확인 완료 · ...`

관리자 창을 닫고 실제 사용자로 로그인합니다. 그 사용자의 일반 PowerShell에서 ZIP과 프로필이 있는 폴더로 이동해 위의 해시 대조 블록을 다시 실행합니다. `OK`를 확인한 같은 창에서 아래 `-Start` 절차를 진행합니다. 성공 뒤 2/4로 돌아갑니다.

```powershell
# [Windows PC] DEMO\DemoUser
$folder = 'D:\Demo Launcher'
$account = 'DEMO\DemoUser'
$sha = '{{WINDOWS_SHA}}'
$build = '{{VERSION}}+{{COMMIT}}'
if ($uedtPrep -isnot [scriptblock]) { throw '먼저 준비 도구의 SHA-256을 대조하고 OK를 확인하세요.' } else {
  & $uedtPrep -LauncherFolder $folder -RunAsAccount $account -Start `
    -InstallZip "$PWD\launcher-win-x64.zip" -InstallZipSha256 $sha -ApprovedBuild $build `
    -EnrollmentProfile "$PWD\company-enrollment.json" }
```

정상 화면 · `OK stage=windows-start exe=...`

### [선택] 서버가 등록을 거절한 경우

[장비 · 계정] Windows PC · 처음 요청한 계정

**서버 거절 결과 입력**에서 받은 서명 거절 결과를 붙여 넣고 **사유 표시**를 누릅니다. **요청 다시 만들기**를 누르고 `y`를 입력한 뒤 **초기화**를 누릅니다. 새 이름을 입력하고 2/4의 **등록 요청 만들기**부터 진행합니다.

정상 화면 · **전달 후 등록 확인**

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server enroll` | Windows 등록 요청 승인 |
| `업데이트 확인` | 처음 설정 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 7. 주의사항

> **🟫 주의사항** · 오류 대응과 지원 정보

[장비 · 계정] 서버 운영자와 런처를 쓰는 실제 사용자

### [선택] 실행 전에 확인

[장비 · 계정] 패키징 서버 · `demo-server-user` / Linux PC · `demo-linux-user` / Windows PC · 실제 사용자

- 서버 파일 6개는 `~/uedt-upload` 한 곳에 바이너리로 올립니다. 가이드에 적힌 버전과 파일명이 같아야 합니다.
- 서버와 Linux는 장에 적힌 계정을 사용합니다. 계정을 바꿀 때 `su - demo-server-user` 또는 `su - demo-linux-user`를 실행합니다.
- 서버나 Linux PC에서 반영이 중단되면 같은 계정에서 같은 반영 명령을 다시 실행합니다. 4장에서 처음 등록한 Linux는 같은 스트리밍 서버에 `demo-new-linux-user`로 돌아가 [4장의 해당 단계](#4-linux-런처-처음-설치)를 다시 확인합니다. Windows에서는 [5장](#5-windows-런처-업데이트)의 업데이트 확인을 사용합니다. 확인이 끝날 때까지 기존 파일을 옮기지 마세요.
- 서버 키 백업은 암호화 상태로 서버 밖 승인 저장소에 보관합니다.
- 제거와 서버·앱 권장판 복구는 [10장](#10-제거와-복구)을 사용합니다. 일반 반영이 끝나면 해당 장의 끝 표시에서 멈춥니다.
- 회사용 가이드와 저장된 회사 값은 사내 승인 경로에만 둡니다.

정상 화면 · 실행할 장에서 지정한 정상 결과

### [선택] 이런 화면이 나오면

[장비 · 계정] 오류가 표시된 장비와 실행한 계정

| 실제 문구 | 뜻 | 할 일 |
|---|---|---|
| `서버 번들이 없습니다 · ~/uedt-upload/ue-dt-server-rhel84.tar.gz` | 운영 계정 홈에 번들이 없습니다. | 1장의 폴더와 파일명을 확인하고 승인 파일을 다시 올립니다. |
| `SHA-256이 다릅니다 · 가이드와 파일을 확인하세요` | 가이드의 확인 값과 서버 번들이 다릅니다. | 승인 채널의 파일과 같은 버전 가이드를 다시 받습니다. |
| `런처 업데이트 확인 실패 · 업데이트 폴더의 위치 또는 권한 문제` | Linux 런처가 업데이트 폴더를 사용할 수 없습니다. | 3장의 권한 오류 단계에서 경로를 확인한 뒤 선택 블록을 실행합니다. |
| **설치·업데이트·복구 작업이 진행 중입니다** | Windows 앱 삭제 대상에 진행 중인 작업이 있습니다. | 작업이 끝난 뒤 같은 삭제 버튼을 누릅니다. 작업 ID·마지막 단계·시각을 기록합니다. |
| **복구가 필요한 설치 기록이 있습니다** | 설치 또는 재설치 복구가 남아 있습니다. | 창을 닫고 기존 위치에서 화면이 지정한 설치·복구를 마친 뒤 [10장](#10-제거와-복구)의 삭제를 다시 시도합니다. |
| `다른 작업에서 사용 중인 제거 대상입니다.` | 제거 대상의 사용이 끝나지 않았습니다. | 앱과 런처를 닫고 제거 계획부터 다시 확인합니다. |
| `승인 대기 중입니다. 서버에서 승인한 뒤 'uedt-linux enroll-finish'를 다시 실행하세요.` | 서버 승인이 아직 반영되지 않았습니다. | 운영자에게 공개 요청 파일을 전달했는지 확인하고 승인 통보 뒤 등록을 마칩니다. |
| `[failed] server-unavailable: 배포 서버에 연결할 수 없습니다.` | 등록 PC가 배포 서버에 연결하지 못했습니다. | 주소·네트워크·서버 서비스를 확인한 뒤 같은 등록에서 온라인 확인을 다시 실행합니다. |

정상 화면 · 원인을 해결한 뒤 해당 장의 정상 결과를 확인합니다.

### [선택] Windows 업데이트에 실패한 경우

[장비 · 계정] Windows PC · 기존 런처를 사용한 계정

**업데이트 확인** 또는 **설정 → 일반**에서 **업데이트 전으로 되돌리기**가 보이면 누릅니다. **다시 적용**이 표시되면 진행 중인 작업을 마치고 누릅니다. 런처가 다시 열리면 **업데이트 확인**에서 활성 버전과 온라인 상태를 확인합니다. 파일·서명 문제 또는 재시도 실패로 버튼이 보이지 않으면 표시된 이유와 지원 ID를 관리자에게 전달합니다.

정상 화면 · **업데이트 되돌림 · 다시 적용 가능** / 다시 적용 후 **온라인 연결 · 성공**

### [선택] Windows 로그와 지원 확인

[장비 · 계정] Windows PC · 런처를 쓰던 계정

실패 단계, 종료 코드, 화면의 지원 ID와 로그 경로를 기록합니다. 오류 묶음은 `===== 오류`부터 `===== 끝 =====`까지 복사합니다. 공유 전에 로그에 키·암호·토큰이 없는지 확인하고 승인된 채널을 사용합니다.
Windows에서 **업데이트 확인**의 버전·활성 슬롯·온라인 상태·지원 ID를 전달합니다. 지원 담당자가 정밀 확인을 요청하면 승인 활성 EXE와 설정의 절대 경로, 승인 버전과 전체 커밋을 각각 `$active`, `$config`, `$version`, `$commit`에 넣고 실행합니다.

```powershell
# [Windows PC] 로그인한 Windows 계정
& $active update-check --expect $version --commit $commit --config $config
```

정상 화면 · `OK active=... doctor=ok log=...` 또는 신규 설치의 `OK base=... doctor=ok log=...`

Windows 알림 영역의 **로그 파일 정리**는 목록과 용량을 확인한 뒤 **로그 파일 삭제**로 진행합니다. 서버와 Linux의 정리 방법은 [9장](#9-짧은-명령-모음)을 사용합니다.
서버는 `~/uedt-update-logs`와 결과에 나온 로그 경로를 확인합니다. Linux·Windows는 확인 화면과 명령 결과의 로그 경로를 사용합니다. Windows portable 런처의 충돌 로그는 기본 실행 파일 옆 `logs`에 있습니다. 실행 파일과 `launcher-base-approval.json`은 직접 교체하지 마세요.
Windows **내 프로그램**에서 프로젝트별 총 용량과 설치 위치를 확인합니다. 프로젝트 카드를 열면 이전 버전 보관 용량을 확인할 수 있고 **폴더 열기**로 위치를 엽니다. **설치 용량 계산 중**이면 기다리고 **설치 정보 읽기 실패**가 계속되면 **상태 확인** 후 지원 정보를 전달합니다. 런처 자동 적용은 **설정 → 일반 → 런처 업데이트 자동 적용**에서 관리하며 기본값은 꺼짐입니다.

여기까지 하면 이 장은 끝입니다.

## 8. 3D 앱 패키지 올리기와 등록

> **⬛ 개발자 패키지 · 🟦 패키징 서버** · 반입물 준비·승인·권장판 지정

[장비 · 계정] 패키징 서버 · `demo-server-user`

<a id="first-server-apps"></a>

#### 새 서버의 첫 PC용 배포 준비

새 서버의 2장 5/5에서 이 순서로 진행합니다. 기존 서버의 앱 추가는 아래 1/7부터 시작합니다.

1. 첫 PC와 OS가 같은 **Shipping** 3D 앱을 1/7~4/7에서 준비·게시합니다. 등록 PC가 아직 없으면 서버에 **등록 PC가 없습니다.**가 표시됩니다.
2. [서버에 올릴 파일 표](#서버에-올릴-파일-6개)에 있는 Linux·Windows 런처 업데이트 ZIP과 각각의 `.release.json`도 3/7과 4/7로 게시합니다.
3. 6/7에서 첫 3D 앱과 두 OS의 `ue-dt-launcher/prod/stable` 권장판을 지정합니다. 7/7에서 세 트랙의 권장판을 확인합니다.
4. 권장판을 확인하면 2장을 마칩니다. 이어서 4장 또는 6장에서 첫 PC를 같은 앱 트랙으로 등록하고 아래 해당 OS 절차대로 설치·실행합니다. 앱이 시작하지 않으면 추가 PC 등록을 멈추고 운영자에게 결과를 전달합니다.

### 1/7 패키지 만들기

[장비 · 계정] Windows 개발 PC · UE 패키지를 만든 계정

1. 승인된 portable ZIP을 푼 폴더를 엽니다.
2. UE ZIP이나 결과 폴더 하나를 **패키지 만들기.cmd**에 끌어다 놓습니다.
3. 프로젝트 번호를 입력합니다. 신규 프로젝트는 **새 프로젝트**를 골라 ID와 표시 이름을 입력합니다.
4. 버전을 입력합니다.
5. 요약에서 원본 경로·트랙·버전을 확인합니다. **파일 2개 만들기 · Enter로 확인**에서 Enter를 누릅니다.

신규 ID에는 영문·숫자·하이픈을 씁니다. 등록 목록을 읽을 수 없는 PC는 프로젝트를 직접 입력합니다. Shipping은 `prod/stable`, Development는 `dev/beta`를 사용합니다.

정상 화면 · `FTP로 올릴 파일 2개 · ... / ...`

### 2/7 결과 파일 두 개 확인

[장비 · 계정] Windows 개발 PC · UE 패키지를 만든 계정

UE ZIP이나 폴더 옆에 생긴 결과 폴더를 엽니다. `demo-city-2.4.0-windows-x64.zip`과 `demo-city-2.4.0-windows-x64.release.json`처럼 확장자 앞 이름이 같은 파일 두 개가 있는지 확인합니다.

4/7에서 서버가 ZIP의 SHA-256을 대조합니다. FTP 폴더 밖에 두 파일의 독립 사본을 보관하는 것을 권장합니다.

정상 화면 · 같은 이름으로 시작하는 ZIP과 .release.json 한 쌍

### 3/7 FTP로 전송

[장비 · 계정] FTP에서 패키징 서버 · `demo-server-user`

패키징 서버 Bash에서 `su - demo-server-user`로 들어가 `ls -ld -- /dt/store/ftp-inbox`로 반입 폴더를 확인합니다. FTP에서 같은 폴더를 열고 바로 아래에 두 파일을 바이너리 모드로 올립니다. FTP에서 보이는 경로는 로그인 시작 위치에 따라 다를 수 있습니다. 전송이 끝나면 두 파일의 이름과 크기를 확인합니다.

정상 화면 · 두 파일의 FTP 전송 완료

### 4/7 서버에서 게시

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. 전송한 패키지 번호를 고르고 프로젝트·트랙·플랫폼·버전과 SHA-256의 앞뒤 8자리를 대조한 뒤 `y`를 입력합니다. 서버는 ZIP 전체 해시를 대조하고 게시 결과를 확인한 뒤 일치하는 FTP 원본을 정리합니다. 보존된 원본이 있으면 로그를 확인합니다.

```bash
# [패키징 서버] demo-server-user
uedt-server app add
```

정상 화면 · `게시 확인 · ...`와 `✅ app add 완료 · 로그 ...`

신규 프로젝트가 표시되면 게시 뒤 승인된 검증 PC를 선택합니다. PC와 `프로젝트:환경:채널`을 대조해 다운로드·실행을 허용합니다. 등록된 PC에 나중에 권한을 주려면 이 장 끝의 트랙 권한 추가 절차를 씁니다. 새 PC는 4장 또는 6장에서 해당 트랙으로 승인합니다.

### 5/7 검증 PC에서 설치하고 실행

[장비 · 계정] 대상 OS의 검증 PC · 해당 트랙으로 등록한 계정

| 앱 종류 | 어느 PC에서 확인하나요? | 그런 PC가 없으면 어떻게 하나요? |
|---|---|---|
| 일반 Windows 앱 (`prod/stable`) | 해당 트랙이 보이는 Windows Developer에서 특정 버전을 승격 전에 확인합니다. | 6/7에서 이 앱을 권장판으로 지정합니다. 같은 트랙의 일반 Windows PC가 없으면 [6장](#6-windows-런처-처음-설치)에서 한 대를 등록합니다. 일반 Windows PC 한 대에서 아래 절차대로 지정한 버전을 설치·실행하고 7/7로 돌아갑니다. |
| Linux 앱 (`prod/stable`) | 같은 프로젝트·트랙을 쓰는 등록 Linux PC에서 확인합니다. 특정 버전으로 등록했다면 승격 전에 확인하고, 권장판을 쓰는 등록이라면 6/7 직후 확인합니다. | 기존 서버에서는 6/7에서 이 앱만 권장판으로 지정합니다. [4장](#4-linux-런처-처음-설치)에서 PC 한 대를 등록하고 지정한 버전의 실행을 확인한 뒤 7/7로 돌아갑니다. 새 서버의 첫 PC는 위 첫 PC용 배포 순서를 따릅니다. |
| 개발용 앱 (`dev/beta`) | 같은 OS의 개발자 등록 PC에서 해당 트랙과 게시 버전을 승격 전에 확인합니다. | 권장판 지정 전에 멈추고 해당 트랙으로 검증 PC를 준비합니다. |

Windows Developer에서는 **특정 버전**에서 게시 버전을 고른 뒤 **업데이트**와 **실행**을 누릅니다. Linux는 이 장 끝의 Linux PC 확인 절차를 사용합니다. 실패하면 추가 PC 적용을 멈추고 실행한 릴리스 ID와 결과를 운영자에게 전달합니다.

정상 화면 · Windows Developer의 **선택한 배포** 및 검증 PC의 앱 시작

### 6/7 권장판 지정

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. 플랫폼은 Linux `l` 또는 Windows `w`, 트랙과 버전은 화면의 번호로 선택합니다. 대상 릴리스 ID를 **변경할 권장판**과 대조한 뒤 `y`를 입력합니다.

일반 PC에서 먼저 확인하는 경우 화면의 **현재 권장판**을 기록합니다. **현재 권장판 · 없음**이면 이번이 첫 권장판입니다.

```bash
# [패키징 서버] demo-server-user
uedt-server app promote --select
```

정상 화면 · `권장판 · ...`와 `✅ app promote 완료 · 로그 ...`

권장판으로 검증하는 경우 5/7 표에서 고른 순서로 PC 등록 또는 설치·실행 확인을 마친 뒤 7/7로 진행합니다. 새 서버의 첫 PC는 위 첫 PC용 배포 순서를 따릅니다.

### 7/7 권장판 확인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. 트랙별 **권장** 및 **최근 게시**에 나온 릴리스 ID를 확인합니다. `dev/beta`와 `prod/stable`은 각각 권장판을 가집니다.

```bash
# [패키징 서버] demo-server-user
uedt-server app status
```

정상 화면 · 확인한 릴리스 ID가 해당 트랙의 **권장**에 표시되고 `✅ app status 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

### [선택] 일반 Windows PC 한 대에서 확인

[장비 · 계정] 일반 Windows PC 한 대 · 해당 트랙으로 등록한 계정

6/7 직후 기존 바로가기로 런처를 다시 엽니다. **내 프로그램**에서 대상 앱을 선택하고 **권장 버전**이 지정한 판인지 확인합니다. **설치** 또는 **업데이트**를 누릅니다. **설치된 버전**을 확인하고 **실행**으로 앱을 열어 종료까지 확인합니다. 짧은 설치 폴더를 요구하면 6장의 위치 안내를 사용합니다. 문제가 있으면 추가 PC 적용을 멈추고 운영자에게 결과를 전달합니다. 이전 권장판이 있으면 운영자가 [10장](#10-제거와-복구)의 **3D 앱 권장판**을 복구합니다.

정상 화면 · **설치된 버전**이 지정한 **권장 버전**과 같고 앱이 시작됨

### [선택] PowerShell에서 패키지 만들기

[장비 · 계정] Windows 개발 PC PowerShell 5.1 · UE 패키지를 만든 계정

승인된 EXE 폴더에서 작은따옴표 안 경로를 실제 UE ZIP 또는 폴더로 바꿔 실행합니다. 이름에 `%이름%`이 들어가면 탐색기에서 끌어다 놓거나 이 PowerShell 명령을 사용합니다. 요약의 원본 경로를 확인하고 2/7로 이어갑니다.

```powershell
# [개발 PC] UE 패키지를 만든 계정
.\UeDtLauncher.exe pack 'D:\Builds\Demo Windows.zip' | Out-Host
```

정상 화면 · **FTP로 올릴 파일 2개**와 SHA-256의 앞뒤 8자리

### [선택] Linux PC에서 설치하고 실행

[장비 · 계정] Linux 검증 PC Bash · `demo-linux-user`

4장에서 새로 등록한 PC는 그 스트리밍 서버에 `demo-new-linux-user`로 돌아가 [4장의 확인·실행](#88-내려받고-설치-위치-확인)을 사용합니다. 아래 블록은 기존 등록용입니다. `su - demo-linux-user`로 들어갑니다. 등록이 여러 개면 `uedt-linux setup`에서 같은 프로젝트·트랙의 등록을 고릅니다. `exact` 등록에서는 게시 버전을 확인한 뒤 실행하고, 권장판을 쓰는 등록에서는 6/7 직후 실행합니다. 개발용 앱은 해당 트랙으로 등록한 개발자 PC와 `exact` 등록에서 먼저 확인합니다.

```bash
# [Linux 스트리밍 서버] demo-linux-user
uedt-linux run
```

정상 화면 · `[Catalog] Selected`에서 대상 프로젝트와 버전 확인, `OK ... 프로그램 시작 확인을 마쳤습니다. log=...`와 실제 앱 시작

### [선택] 등록된 PC에 트랙 권한 추가

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. 예시의 트랙을 승인된 값으로 바꾸고 기존 PC를 선택합니다. 대상과 권한을 확인한 뒤 `y`를 입력합니다. PC에서 목록을 다시 열어 표시를 확인합니다.

```bash
# [패키징 서버] demo-server-user
uedt-server app grants --track demo-city:prod:stable
```

정상 화면 · **PC 트랙 권한 추가 완료**와 `✅ app grants 완료 · 로그 ...`

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server app` | 접수·승인·권장판 지정과 결과 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 9. 짧은 명령 모음

> **🟫 짧은 명령** · 장비별 운영 명령과 도움말

[장비 · 계정] 패키징 서버 · `demo-server-user` / Linux PC · `demo-linux-user` / Windows PC · 실제 사용자

| 장비 | 계정 | 명령 또는 화면 |
|---|---|---|
| 패키징 서버 | `demo-server-user` | `uedt-server` |
| Linux PC | `demo-linux-user` | `uedt-linux` |
| Windows PC | 실제 사용자 | 설정과 업데이트 확인 화면 |

### [선택] 도움말과 명령 경로

[장비 · 계정] 패키징 서버 Bash · `demo-server-user` / Linux PC Bash · `demo-linux-user`

다른 계정이면 서버는 `su - demo-server-user`, Linux는 `su - demo-linux-user`로 바꿉니다.
`command not found`가 나오면 `~/bin/uedt-server help` 또는 `~/bin/uedt-linux help`로 호출합니다.
이후에도 이름만 쓰려면 `~/.bash_profile`에 `export PATH="$HOME/bin:$PATH"`를 한 번 넣고 다시 로그인합니다.
{{HELP_ALIASES}}

정상 화면 · 마지막 도움말 줄에서 `help` 설명을 확인합니다.

### [선택] 자주 하는 일로 찾기

[장비 · 계정] 패키징 서버 Bash · `demo-server-user` / Linux PC Bash · `demo-linux-user`

| 하고 싶은 일 | 볼 곳 |
|---|---|
| 지금 버전과 연결 상태 확인 | 아래 서버 또는 Linux의 `status` |
| 3D 앱 설치 위치와 용량 확인 | 아래 Linux의 `disk status` |
| 오래된 로그 정리 | 아래 장비의 `log clean` |
| 새 PC 승인 | [4장](#4-linux-런처-처음-설치) 또는 [6장](#6-windows-런처-처음-설치)의 서버 승인 |
| 중간에 끊긴 업데이트 이어가기 | [1장](#1-패키징-서버-업데이트) 또는 [3장](#3-linux-런처-업데이트)의 같은 반영 줄 |

정상 화면 · 아래 해당 명령 행의 결과

### [선택] 패키징 서버 명령

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

| 명령 | 언제 쓰고 무엇이 바뀌나요 | 예시 또는 실행 위치 | 정상 마지막 줄 |
|---|---|---|---|
| `update` | 새 서버 묶음을 적용합니다. 서버와 권장판을 변경하고 성공 뒤 관리 폴더를 정리합니다. | [1장](#1-패키징-서버-업데이트) | `✅ update 완료 · 로그 ...` |
| `check` | 반영 전 준비와 입력 파일을 확인합니다. 조회만 합니다. | `uedt-server check --code {{CODE}}` | `✅ check 완료 · 로그 ...` |
| `verify` | 방금 반영한 서버와 권장판을 확인합니다. 조회만 합니다. | `uedt-server verify --version {{VERSION}}` | `✅ verify 완료 · 로그 ...` |
| `status` | 버전·서비스·권장판·등록 PC·용량을 봅니다. 조회만 합니다. | `uedt-server status` | `✅ status 완료 · 로그 ...` |
| `init` | 새 서버를 설치합니다. 적용 단계가 서버를 변경합니다. | [2장](#2-패키징-서버-처음-설치) | 준비 `✅ init 완료 · 로그 ...`, 설치 `✅ init apply 완료 · 로그 ...`, 확인 `✅ init verify 완료 · 로그 ...` |
| `enroll` | 프로필 발급, PC 승인, 등록 조회 메뉴를 엽니다. | [Linux 등록](#4-linux-런처-처음-설치) · [Windows 등록](#6-windows-런처-처음-설치) | `✅ enroll 완료` |
| `app` | 새 3D 앱을 접수·승인·권장판으로 지정합니다. 조회 외에는 게시 상태를 변경합니다. | `uedt-server app status`로 조회. 반영은 [8장](#8-3d-앱-패키지-올리기와-등록) | `✅ app <동작> 완료 · 로그 ...` (기본 `status`) |
| `log clean` | 오래된 점검 로그를 목록으로 보여 줍니다. `y`를 누르면 해당 로그를 삭제합니다. | 필요한 경우 `--keep 30`으로 남길 개수를 바꿉니다. | `✅ log clean 완료 · ...개 삭제 (...) · 최근 ...개 보존` 또는 `정리할 오래된 로그가 없습니다`. 취소하면 `로그 정리를 취소했습니다.` |
| `help` | 사용할 명령을 조회합니다. | `uedt-server help` | `명령별 설명: uedt-server help <명령>` |
| `rollback` | 서버를 직전판으로 복구합니다. OS별 런처 권장판은 복구 계획에 따라 변경하거나 유지합니다. | [10장](#10-제거와-복구) | `✅ rollback 완료 · 로그 ...` |

정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.

### [선택] Linux 런처 명령

[장비 · 계정] 기존 Linux PC Bash · `demo-linux-user`

4장에서 신규 등록한 Linux에서 아래 명령을 확인할 때는 그 스트리밍 서버에 `demo-new-linux-user`로 들어갑니다.

| 명령 | 언제 쓰고 무엇이 바뀌나요 | 예시 또는 실행 위치 | 정상 마지막 줄 |
|---|---|---|---|
| `update` | 런처를 업데이트한 뒤 접속을 확인합니다. 런처를 변경합니다. | [3장](#3-linux-런처-업데이트) | `OK active=... doctor=ok` (활성 슬롯 확인 시 ` log=...` 추가) |
| `status` | 등록과 런처 버전, 연결 상태를 조회합니다. | `uedt-linux status` | `저장한 파일 <경로>` |
| `disk status` | 설치된 앱의 위치·버전·용량을 조회합니다. | `uedt-linux disk status` | `합계 <용량>` |
| `location` | 설치 위치 조회·변경 | [4장 위치 변경](#선택-3d-앱을-다른-위치에-설치) | [4장 위치 확인](#88-내려받고-설치-위치-확인) |
| `setup` | 등록이 여러 개일 때 사용할 런처와 설정을 저장합니다. | `uedt-linux setup`을 실행해 번호 선택 | `저장 완료 · ...` |
| `enroll-finish` | 서버 승인 뒤 등록을 마칩니다. PC에 설정을 저장합니다. | [4장](#4-linux-런처-처음-설치) | `등록 완료 · 온라인 점검 통과 · ...` |
| `enroll-retry` | 서명 거절 결과가 있을 때 새 이름으로 요청을 만듭니다. | [4장의 거절 뒤 재시도](#선택-거절된-요청-다시-보내기) | `운영자에게 새 .enroll.json을 전달하고 승인 후 'uedt-linux enroll-finish'를 실행하세요.` |
| `run` | 3D 앱 다운로드·실행 | [4장 내려받기](#88-내려받고-설치-위치-확인) | [4장 실행](#선택-3d-앱-실행) |
| `adopt` | 승인된 수동 설치를 런처 관리로 넘겨받습니다. 설치 기록이 바뀝니다. | [4장의 수동 배포 넘겨받기](#선택-수동-배포한-linux-앱-넘겨받기) | 계획은 `빈 폴더` 또는 `새 폴더`를 구분합니다. 마지막 줄은 `OK path=...`, `작업 경로 ...` 또는 화면에 표시만 하는 `mv -T --no-clobber -- ...`. 설치는 `OK path=... version=... · 보존한 작업 폴더 ...`. |
| `log clean` | 오래된 런처 로그를 정리합니다. 표시된 로그를 삭제하려면 `y`를 입력합니다. | `uedt-linux log clean` | `OK removed=... freed=... kept=... skipped=... log=...` (기록이 없으면 `log=-`) |
| `help` | 사용할 명령을 조회합니다. | `uedt-linux help` | `명령별 설명: uedt-linux help <명령>` |
| `uninstall` | 계획을 확인하고 제거합니다. 지정한 항목을 삭제합니다. | [10장](#10-제거와-복구) | `완료 · 제거 기록 ...`. 짧은 명령의 `지움 · ...` 또는 `남김 · ...` 안내가 뒤따를 수 있습니다. |

`--launcher`와 `--config`는 등록을 이번 명령에서만 지정합니다.
짧은 명령을 다시 설치하려면 현재 버전의 승인된 런처에서 `UeDtLauncher install-cli --launcher <기본 런처> --config <설정>`을 실행합니다. 실행할 때와 같은 일반 계정에서 설치합니다.

정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.

### [선택] 이전 배포 명령 호환

[장비 · 계정] 패키징 서버 Bash · `demo-server-user` / Windows 개발 PC · UE 패키지를 만든 계정

| 호환 명령 | 이전 자동화에서 사용 |
|---|---|
| `prepare-package` | 프로필과 옵션으로 `package.zip` 및 `release.json`을 준비합니다. |
| `app start` → `app intake` → `app approve` | 완료 폴더와 기존 세션의 확인 문구로 접수하고 게시합니다. `app intake` 승인 전에 독립 사본을 보관합니다. |
| `app promote` · `app rollback` · `app status`의 `--session` | 기존 세션을 지정합니다. `app verify`는 그 세션의 게시 상태를 확인합니다. |

정상 화면 · 이전 작업의 결과는 아래 명령별 옵션 표에서 확인합니다.

### [선택] 명령별 옵션

[장비 · 계정] 패키징 서버 Bash · `demo-server-user` / Linux PC Bash · `demo-linux-user`

<!-- detailed-help:begin -->
{{DETAILED_HELP}}
<!-- detailed-help:end -->

정상 화면 · 도움말 끝에 예시와 정상 결과를 확인합니다.

여기까지 하면 이 장은 끝입니다.

## 10. 제거와 복구

> **⚠️ 제거·복구** · 대상과 승인 여부를 먼저 확인

[장비 · 계정] 각 PC의 등록 계정 또는 패키징 서버 · `demo-server-user`

### [제거] Linux

> **하면 안 되는 때** · 업데이트 중이거나 이 Linux PC에서 런처를 계속 쓸 때는 실행하지 마세요.

[장비 · 계정] Linux PC Bash · `demo-linux-user`

아래 블록은 회사 값의 **Linux 런처 폴더**와 **Linux 설정 파일**을 직접 지정하므로 3장의 기존 등록만 대상으로 합니다. 4장에서 새로 만든 등록은 해당 장비와 새 계정에서 대상 설정을 확인한 뒤 제거 계획을 따로 확인합니다. `su - demo-linux-user`로 바꿉니다. 런처와 앱을 닫은 뒤 계획을 읽고 실제 제거할 때만 `제거`를 입력합니다. 기본은 3D 앱과 로그를 남깁니다. 서버 등록은 운영자가 따로 확인합니다.

```bash
# [Linux 스트리밍 서버] demo-linux-user
(l='/home/demo-linux-user/uedt-launcher/UeDtLauncher'
c='/home/demo-linux-user/config/pc.json'
~/bin/uedt-linux uninstall --launcher "$l" --config "$c")
```

정상 화면 · `완료 · 제거 기록 ...` 뒤에 마지막 등록의 원본 짧은 명령을 지웠다면 `지움 · .../bin/uedt-linux · 마지막 등록 제거 후 짧은 명령 삭제`가 나옵니다. 다른 등록이나 변경된 파일을 보존하면 `남김`이 표시될 수 있습니다.

### [제거] Windows

> **하면 안 되는 때** · 업데이트 중이거나 이 Windows PC에서 런처를 계속 쓸 때는 실행하지 마세요.

[장비 · 계정] Windows PC · 처음 등록한 계정

**설정 → 일반 → 런처 제거...**에서 계획을 확인한 뒤 **런처 제거**를 누릅니다. **제거할까요?**에서 계획을 다시 확인하고 진행하려면 **예, 제거합니다**를 누릅니다. 기본은 3D 앱과 확인·지원 로그 보존입니다. 서버 등록 정리가 필요하면 결과의 PC 이름을 운영자에게 전달합니다.
런처 폴더에 `uninstall-launcher.cmd`가 있으면 같은 화면을 열 수 있습니다. 이 절차는 휴대용 런처에 적용합니다. 결과가 **일부 남음**이면 파일을 쓰는 프로그램을 닫고 **다시 시도**합니다.

정상 화면 · 제거 결과와 남은 항목

### [제거] Windows 3D 앱

[장비 · 계정] Windows 일반 PC · 앱을 설치한 등록 계정

앱을 종료하고 **내 프로그램**에서 프로젝트 카드를 엽니다. 버전 옆 **삭제**는 표시된 한 버전을, **모두 삭제**는 이 등록이 관리하는 해당 프로젝트의 모든 트랙·버전과 이전 보관을 정리합니다. 확인 창에서 버전·경로·용량을 확인합니다. **런처 제거...**는 런처를 제거할 때 쓰는 별도 메뉴입니다.

드라이브 바로 아래의 짧은 설치 폴더도 앱을 설치한 Windows 계정에서 삭제할 수 있습니다. PC의 다른 계정도 쓸 수 있는 폴더라도 Saved 같은 사용자 데이터와 권한을 따로 잠근 파일은 기본으로 남습니다. 소유자나 설치 기록을 확인할 수 없으면 확인 창에 표시된 원인을 먼저 확인합니다.

앱 설정·로그·저장 파일, 직접 넣은 파일과 내용이 바뀐 설치 파일은 기본으로 남습니다. **앱이 만든 설정·로그·저장 파일과 직접 넣은 파일도 삭제**를 선택하면 이 파일도 삭제 대상입니다. 이전 보관에서 남긴 파일은 같은 드라이브의 보존 폴더에 남습니다. 결과의 **폴더 열기**로 위치를 확인합니다.

다시 설치할 때 **남긴 파일과 새 설치 경로가 겹칩니다**가 나오면 표시된 파일을 다른 곳으로 옮기거나 삭제한 뒤 같은 설치 버튼을 누릅니다.

이전 보관과 **모두 삭제**에도 같은 작업 확인을 적용합니다. 진행 중인 설치·업데이트·복구가 표시되면 해당 작업을 끝내고 다시 시도합니다. **복구가 필요한 설치 기록이 있습니다**가 나오면 확인 창을 닫은 뒤 기존 설치 위치에서 화면이 안내한 설치·복구를 마칩니다. 재설치 안내가 나오면 같은 폴더를 골라 재설치를 마칩니다. 표시된 작업 ID, 마지막 단계, 마지막 기록 시각과 지원 ID를 기록하면 담당자가 해당 작업을 찾을 수 있습니다. 앱 삭제는 끝난 작업 기록을 건너뜁니다. **기록 정리**는 설치 위치 변경이 중단된 작업 기록으로 막혔을 때 해당 위치 변경 창에서 사용합니다.

정상 화면 · **3D 앱 삭제 완료**. **3D 앱 삭제 · 일부 남음**이면 파일을 쓰는 프로그램을 닫고 같은 삭제 버튼을 다시 누릅니다.

### [복구] 서버와 런처 권장판

> **하면 안 되는 때** · 운영 책임자가 서버 복구를 승인하지 않았으면 실행하지 마세요.

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 현재 서버와 되돌릴 버전을 대조합니다. 화면에서 Windows·Linux 권장판의 변경·유지 계획 또는 서버만 복구한다는 안내를 확인한 뒤 표시된 `복구 <버전>`을 입력합니다. 이미 새 런처를 받은 PC는 설치된 버전을 계속 사용합니다.

3D 앱 권장판도 복구할 때는 아래 **3D 앱 권장판**을 먼저 실행합니다. 반영된 서버의 짧은 명령을 사용합니다.

```bash
# [패키징 서버] demo-server-user
uedt-server rollback
```

정상 화면 · `✅ rollback 완료 · 로그 ...`

명령이 PATH에 없으면 `~/bin/uedt-server rollback`으로 실행합니다.

### [복구] 3D 앱 권장판

> **하면 안 되는 때** · 운영 책임자가 앱 복구를 승인하지 않았으면 실행하지 마세요.

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 들어갑니다. 플랫폼은 Linux `l` 또는 Windows `w`를 입력합니다. 8장 등록 기록과 현재·대상 권장판을 대조해 번호를 고르고 `y`로 승인합니다.

```bash
# [패키징 서버] demo-server-user
uedt-server app rollback --select
```

정상 화면 · `✅ app rollback 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

[저장소 README](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{{COMMIT}}/README.md)에서 운영·개발 문서로 이동합니다.

<a id="package-fields"></a>

## 부록 · 3D 앱 패키지 정보

| 필드 | 의미 |
|---|---|
| `schemaVersion` | `.release.json`과 선택형 `project.json` 각각의 파일 형식 번호입니다. 두 파일의 현재 형식 번호는 `1`입니다. |
| `projectId` | 서버가 프로젝트를 찾는 고정 ID입니다. 예시는 `demo-city`입니다. |
| `displayName` | 사용자 화면에 보이는 프로젝트 이름입니다. |
| `environment` (환경) | 배포 환경입니다. 예시는 운영 `prod`와 개발 `dev`입니다. |
| `channel` (채널) | 환경 안의 배포 트랙을 구분합니다. 예시는 `stable`과 `beta`입니다. |

`pack`은 로컬 반입 파일 두 개를 만듭니다. `app add`는 FTP 파일을 검증·게시하고 `app grants`는 선택한 등록 PC에 트랙을 허용합니다. `app promote --select`와 `app rollback --select`는 권장판을 바꾸고 `app status`는 적용 상태를 조회합니다.

[목차로](#목차)

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->
