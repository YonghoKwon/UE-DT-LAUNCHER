# DT 런처 {{VERSION}} 반영 가이드

{{PRIVATE_NOTICE}}

태그 {{TAG}} · 대상 커밋 `{{COMMIT}}`

## 회사 값

**1. 표 채우기**

표의 **회사 값** 칸에 운영자가 확인한 값을 적습니다. 빈 칸은 이전에 저장한 값으로 채웁니다. 비밀번호, 키 암호, 토큰은 입력하지 마세요.
공용 PC를 쓰지 않으면 두 공용 PC 칸에는 예시 값을 적어도 됩니다. 공용 PC가 여러 대면 이번에 배치할 PC의 계정과 폴더를 지정합니다.

{{VALUE_TABLE}}

**2. 변환 파일 받기**

[변환 파일](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{{COMMIT}}/tools/Convert-CompanyRollout.ps1)을 열고 **Download raw file**로 받아 공개 가이드와 같은 폴더에 둡니다.

**3. 변환 실행**

그 폴더에서 Windows PowerShell을 열고 실행합니다.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Convert-CompanyRollout.ps1 `
  -Guide .\UPDATE-GUIDE-{{VERSION}}.md
```

같은 버전의 회사용 가이드가 이미 있거나, 새로 적은 값과 이전 저장값을 섞어 쓰면 확인을 요청합니다. 사용될 값을 확인하고 저장하려면 `y`를 입력합니다.

정상 화면 · `회사용 가이드 · ...`

**4. 회사용 가이드 열기**

탐색기 주소 칸에 `%LOCALAPPDATA%\UE-DT-Launcher\CompanyRollout`을 입력하고 `COMPANY-UPDATE-{{VERSION}}.md`를 엽니다. 같은 폴더의 `site-values.json`은 다음 버전에서도 쓰는 회사 값입니다. 두 파일을 승인된 사내 위치에 보관합니다.

## 시작 버전과 바뀐 점

| 지금 쓰는 버전 | 이번에 함께 바뀌는 점 |
|---|---|
| 1.2.0 | 1.2.1의 Windows 첫 설정 안내, 1.2.2의 3D 앱 위치·용량 조회와 런처 제거, 이번 버전의 아래 변경이 들어옵니다. |
| 1.2.1 | 1.2.2의 3D 앱 위치·용량 조회와 런처 제거, 이번 버전의 아래 변경이 들어옵니다. |
| 1.2.2 | 서버 파일을 한 곳에 올리고 서버·Linux의 짧은 명령을 사용합니다. Windows 최초 설치는 화면에서 완료합니다. |

1.2.0 이상에서 {{VERSION}}으로 바로 올립니다. 1.2.0 미만이면 지원 버전까지 올리는 경로를 운영 담당자에게 확인하세요. 이미 {{VERSION}} 이상이면 업데이트 장을 건너뜁니다.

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

🟦 패키징 서버 · 🟧 Linux PC · 🟥 Windows PC · 🟩 처음 설치 · 🟫 주의사항·명령 · ⬛ 개발자 패키지 · ⚠️ 제거·복구

## 목차

기존 장비는 **1 → 3 → 5장**입니다. 새 서버는 **2장**, 새 Linux는 **4장**, 새 Windows는 **6장**입니다. 7장은 주의사항, 8장은 새 3D 앱 등록, 9장은 짧은 명령 모음, 10장은 제거와 복구입니다. 장 안의 번호만 순서대로 실행합니다.
정상 화면의 `...`에는 실제 경로 등이 들어갑니다. 출력이 다르면 멈추고 오류와 로그 경로를 전달하세요.

<!-- contents:begin -->
{{CONTENTS}}
<!-- contents:end -->

## 1. 패키징 서버 업데이트

> **🟦 패키징 서버** · 기존 서버와 런처 권장판 갱신

Rocky 격리 시험에서 반영·확인 진행 표시의 경과 시간은 약 14~27초였습니다. 파일 전송 시간은 이 수치에 포함되지 않습니다.

[장비 · 계정] 패키징 서버 · `demo-server-user`

### 1/2 파일 올리기

[장비 · 계정] FTP에서 패키징 서버 · `demo-server-user`

앞 표의 파일 6개를 `~/uedt-upload`에 올립니다.

정상 화면 · 6개 파일 전송 완료

### 2/2 처음 한 번만 서버 준비와 반영

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

다른 계정이면 `su - demo-server-user`로 바꿉니다. 아래 블록을 한 번에 붙여넣습니다.
승인 화면이 나오면 현재 → 새 버전과 정리할 폴더를 확인한 뒤 진행하려면 `y`를 입력합니다. 키 백업 암호는 묻는 화면에서 입력합니다.
중단되면 같은 블록으로 이어갑니다. 암호화한 키 백업은 승인된 별도 저장소에 보관합니다.

```bash
{{SERVER_BOOT}}
```

정상 화면 · `✅ update 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

### [선택] 다음 버전부터

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

다음 가이드의 코드로 `uedt-server update --code <코드>` 한 줄을 실행합니다. 이번 코드는 `{{CODE}}`입니다.
명령을 찾지 못하면 `~/bin/uedt-server`로 실행합니다. 승인 화면이 나오면 반영 계획을 확인하고 `y`로 승인합니다. 키 백업 암호는 묻는 화면에서 입력합니다.

정상 화면 · `✅ update 완료 · 로그 ...`

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server update` | 승인 파일 반영과 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 2. 패키징 서버 처음 설치

> **🟩 처음 설치 · 🟦 패키징 서버** · 신규 서버 구성과 연결 점검

[장비 · 계정] 패키징 서버 · `demo-server-user` 및 nginx 관리자

Rocky/RHEL 8.4 x86-64, Python 3, GNU tar, 로컬 XFS의 `/dt`, 사용자 systemd와 linger를 준비합니다.

### 1/4 번들 준비

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 앞의 파일을 올린 뒤 실행하세요.

```bash
{{SERVER_INIT}}
```

정상 화면 · `✅ init 완료 · 로그 ...`

### 2/4 설정하고 설치

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

앞에서 표시한 `company-dt-setup.conf`를 엽니다. `operatorUser`는 `demo-server-user`,
`publicUrl`은 `http://updates.example.test:80`, `signingKeyId`는 승인된 기존 키의 `demo-signing-id`를 넣습니다.
새 서버는 `nginxMode`에 `cutover`를 넣고 기존 배포 점검 경로인 `legacyProbe`가 404인지 확인합니다. 정적 배포를 병행할 서버는 `coexist`와 기존 점검 경로를 씁니다.

```bash
b="$HOME/uedt-bundle/release-{{VERSION}}/ue-dt-server-rhel84"
d="$HOME/bin/uedt-server"
mkdir -p -m 700 "$HOME/bin" &&
[[ ! -L $HOME/bin && -O $HOME/bin ]] &&
[[ ! -L $d && ( ! -e $d || -f $d && -O $d ) ]] &&
cp -nT -- "$b/tools/uedt-server" "$d" &&
[[ ! -L $d && -f $d && -O $d ]] &&
cmp -s -- "$b/tools/uedt-server" "$d" &&
chmod 700 -- "$d" && "$d" init apply --version {{VERSION}}
```

정상 화면 · `✅ init apply 완료 · 로그 ...`

### 3/4 nginx 적용

[장비 · 계정] 패키징 서버 · nginx 관리자

설치 로그가 가리키는 `admin-request.txt`를 nginx 관리자에게 전달합니다. 관리자는 인계서대로 적용하고 `nginx -t` 성공 뒤 다시 읽힙니다.

정상 화면 · `nginx: configuration file ... test is successful`

### 4/4 연결 확인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 돌아옵니다.

```bash
~/bin/uedt-server init verify --version {{VERSION}}
```

정상 화면 · `✅ init verify 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

### [선택] 새 PC를 받기 전 권장판 게시

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

완전히 새 서버에는 PC를 등록하기 전에 사용자에게 제공할 앱과 런처 권장판이 있어야 합니다.
[8장](#8-3d-앱-패키지-올리기와-등록) 순서로 배포할 3D 앱을 등록합니다. 두 OS의 런처 ZIP과 각 `.release.json`도 같은 순서로 등록합니다. 런처 프로젝트 ID는 `ue-dt-launcher`입니다.

정상 화면 · `✅ app verify 완료 · 로그 ...`

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-server init` | 새 서버 설정과 설치 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 3. Linux 런처 업데이트

> **🟧 Linux PC** · 기존 런처 갱신과 온라인 확인

[장비 · 계정] Linux PC · `demo-linux-user`

### 1/1 런처 업데이트

[장비 · 계정] Linux PC Bash · `demo-linux-user`

1장이 끝난 뒤 시작합니다. 다른 계정이면 `su - demo-linux-user`로 바꿉니다. 아래 줄을 함께 붙여넣으세요.
한 계정에 여러 등록이 있어도 표에 적은 런처와 설정으로 반영합니다. 반영한 등록이 다음 실행의 기본 선택으로 저장될 수 있습니다.
첫 실행에서 **런처 업데이트 준비됨 — 완전 종료 후 다시 열면 적용**이 나오면, 두 번째 실행에서 준비된 런처의 적용을 확인합니다.

```bash
(cd '/home/demo-linux-user/uedt-launcher' &&
c='/home/demo-linux-user/config/pc.json' &&
./UeDtLauncher run --no-launch --config "$c" && ./UeDtLauncher run --no-launch --config "$c" &&
~/bin/uedt-linux update --launcher "$PWD/UeDtLauncher" --config "$c")
```

정상 화면 · `OK active={{VERSION}} doctor=ok log=...`

**다른 런처 업데이트가 진행 중입니다**가 나오면 진행 중인 작업이 끝난 뒤 같은 블록을 다시 실행합니다.

여기까지 하면 이 장은 끝입니다.

### [선택] 권한 오류가 나왔을 때만

[장비 · 계정] Linux PC Bash · `demo-linux-user`

**런처 업데이트 확인 실패 · 업데이트 폴더의 위치 또는 권한 문제**가 나오면 아래 선택 블록을 실행합니다.
이때 마지막 줄이 `/bin/bash: line 2: /home/demo-linux-user/bin/uedt-linux: No such file or directory`일 수 있습니다. 같은 경고나 이 마지막 줄을 보면 이 블록을 실행합니다.
`stat -c '%a %n' '/home/demo-linux-user/uedt-launcher/staging'`의 결과가 `775 .../staging`이면 이 권한 문제에 해당합니다.
아래 블록은 런처 폴더, 설정 파일과 권한을 바꿀 폴더를 보여 줍니다. 같은 설치의 경로가 맞으면 터미널에서 `y`를 입력합니다. 경로가 다르면 입력하지 말고 취소한 뒤 회사 값을 확인합니다.
설치 폴더 안의 `staging`·런처 전용 경로 세 곳과 본인 전용으로 확인된 설정 폴더(본인 소유, 링크·마운트·`$HOME`·setgid·sticky 아님, 바로 아래 항목 모두 본인 소유)에서만 그룹·기타 쓰기를 없앱니다. 전용으로 확인되지 않은 설정 폴더는 권한을 바꾸지 않고 런처 폴더 복구만 진행합니다. 이 때문에 짧은 명령 확인이 보류되면 공용·공유 폴더 확인 안내가 표시됩니다. 내부의 다른 자료는 그대로 둡니다.

```bash
{{LINUX_REPAIR}}
```

정상 화면 · `OK active={{VERSION}} doctor=ok log=...`

### [선택] 다음 버전부터

[장비 · 계정] Linux PC Bash · `demo-linux-user`

등록이 하나면 `uedt-linux update`를 실행합니다. 명령을 찾지 못하면 `~/bin/uedt-linux update`를 씁니다. 등록이 여러 개면 `uedt-linux setup`으로 대상 등록을 확인하거나 위의 `--launcher`와 `--config` 두 옵션을 함께 지정합니다.

정상 화면 · `OK active=... doctor=ok` (활성 슬롯을 확인하면 ` log=...`가 붙습니다.)

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `uedt-linux update` | 런처 활성화와 온라인 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 4. Linux 런처 처음 설치

> **🟩 처음 설치 · 🟧 Linux PC** · 배치·등록·첫 실행

[장비 · 계정] Linux PC · `demo-linux-user` → 서버 · `demo-server-user` → Linux PC · `demo-linux-user`

x86-64, glibc 2.28 이상, Python 3과 `readelf`가 필요합니다.

### 1/4 파일 받기

[장비 · 계정] 서버 Bash · `demo-server-user` / Linux PC FTP · `demo-linux-user`

`su - demo-server-user`로 바꿉니다. 콘솔의 **19 등록 프로필 저장**에서 프로젝트 ID와 **1 일반**을 고르고 새 `company-enrollment.json`의 경로를 입력합니다.
발급한 `company-enrollment.json`과 승인된 `launcher-linux-x64.zip`을 Linux PC의 `~/uedt-upload`에 올립니다. 콘솔은 `0`으로 나옵니다.

```bash
~/bin/uedt-server enroll
```

정상 화면 · `✅ enroll 완료` / FTP 파일 2개 전송 완료

### 2/4 설치하고 요청 만들기

[장비 · 계정] Linux PC Bash · `demo-linux-user`

`su - demo-linux-user`로 바꿉니다. `sample-client-01`에는 운영자가 배정한 새 이름을 씁니다. 표시된 `.enroll.json`만 서버 운영자에게 전달합니다.

```bash
(cd "$HOME/uedt-upload" && umask 077 || exit
T=$(mktemp -d "$HOME/.uedt-install.XXXXXXXX") || exit; trap 'rm -rf -- "$T"' EXIT
Z="$T/approved.zip"; cp -- launcher-linux-x64.zip "$Z" || exit
printf '%s  %s\n' '{{LINUX_SHA}}' "$Z" | sha256sum -c --strict || exit
python3 -I -B -m zipfile -e "$Z" "$T" || exit
i='/home/demo-linux-user/uedt-launcher'
c='/home/demo-linux-user/config/pc.json'
python3 -I -B "$T/rollout-linux-install.py" "$T" "$PWD" "$i" "$c" \
  "$HOME/uedt-enroll" 'sample-client-01'
)
```

정상 화면 · `설치 완료 · 등록 요청을 운영자에게 전달하고 승인 후 같은 명령을 다시 실행하세요.`

### 3/4 서버에서 승인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 받은 요청 파일을 서버의 `~/uedt-enroll`에 올립니다.
**14 신규 PC 등록**에서 PC 이름과 키 지문을 대조하고 확인된 IP/CIDR과 3D 앱 트랙을 지정합니다.
**1 다운로드·실행**을 고르고 요약을 확인한 뒤 `y`를 입력합니다. **신규 PC 등록 완료**를 본 뒤 `0`으로 나옵니다.

```bash
~/bin/uedt-server enroll
```

정상 화면 · `✅ enroll 완료`

### 4/4 등록 마치고 실행

[장비 · 계정] Linux PC Bash · `demo-linux-user`

`su - demo-linux-user`로 돌아옵니다. 운영자의 승인 통보를 받은 뒤 실행합니다.

```bash
~/bin/uedt-linux enroll-finish
```

정상 화면 · `등록 완료 · 온라인 점검 통과 · 이제 'uedt-linux run'으로 3D 앱을 실행할 수 있습니다.`

위 줄을 확인한 뒤 3D 앱을 실행합니다. 승인 대기 중이면 서버 운영자에게 문의하고 등록 확인부터 다시 합니다.

```bash
~/bin/uedt-linux run
```

정상 화면 · `OK ... 프로그램 시작 확인을 마쳤습니다. log=...`에서 앱 실행을 확인합니다. 런처가 최신판이면 뒤이어 `런처 최신 버전 사용 중`이 나올 수 있습니다.

여기까지 하면 이 장은 끝입니다.

### [선택] 거절된 요청 다시 보내기

[장비 · 계정] Linux PC Bash · `demo-linux-user`

새 PC 이름과 서버가 보낸 서명 거절 문구 전체를 확인한 뒤 `uedt-linux enroll-retry --name <새-PC-이름> --rejection '<서버-거절-문구>'`를 실행합니다. 초기화 화면에 `y`를 입력하라는 문구가 보여도 짧은 명령이 자동으로 응답합니다. 터미널에 따로 입력할 필요 없이 새 파일로 3/4부터 진행합니다.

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
| `uedt-linux run` | 3D 앱 실행 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 5. Windows 런처 업데이트

> **🟥 Windows PC** · 기존 바로가기에서 갱신과 확인

[장비 · 계정] Windows PC · 기존 런처를 사용한 계정

### 1/1 화면에서 업데이트 확인

[장비 · 계정] Windows PC · 기존 런처를 사용한 계정

1장이 끝나면 기존 런처를 엽니다. 알림 영역에서 **새 버전 확인**을 누릅니다. **런처 업데이트 준비됨**이 표시되면 **완전 종료**를 선택하고 같은 바로가기로 다시 엽니다.
알림 영역의 **업데이트 확인**을 누릅니다. **런처 버전**과 **커밋**을 각각 `{{VERSION}}`, `{{COMMIT}}`과 대조합니다. 처음 설정 안내가 나오면 그 화면을 먼저 마칩니다. 오류가 나오면 지원 ID를 전달합니다.

정상 화면 · **활성 슬롯 · 검증 통과 ({{VERSION}})** / **온라인 연결 · 성공**

여기까지 하면 이 장은 끝입니다.

#### 이 장에서 쓰는 명령

| 명령 | 하는 일 |
|---|---|
| `업데이트 확인` | Windows 런처 상태 확인 |

[9장 짧은 명령 모음](#9-짧은-명령-모음)

## 6. Windows 런처 처음 설치

> **🟩 처음 설치 · 🟥 Windows PC** · 일반 PC와 공용 PC 배치·등록

[장비 · 계정] Windows PC · 실제 사용자 → 서버 · `demo-server-user` → Windows PC · 같은 사용자

일반 PC는 1/4부터 시작합니다. 공용 PC는 아래 **[선택] 공용 PC 준비**에서 배치를 마친 후 2/4를 진행합니다.

<a id="1단계--ftp-전송과-일반-pc-처음-설정"></a>

### 1/4 일반 PC에 압축 풀기

[장비 · 계정] Windows 일반 PC · 실제 사용자

서버 운영자에게 승인된 `launcher-win-x64.zip`과 `company-enrollment.json`을 받습니다. 프로필이 없으면 운영자가 [4장의 프로필 저장 단계](#14-파일-받기)를 사용합니다.
압축을 풀기 전에 반입 폴더의 PowerShell에서 ZIP의 SHA-256을 대조합니다.

```powershell
if ((Get-FileHash -LiteralPath .\launcher-win-x64.zip -ErrorAction Stop -Algorithm SHA256).Hash -ieq
    '{{WINDOWS_SHA}}') { 'OK' } else { '다름' }
```

정상 화면 · `OK`. `다름`이면 멈추고 승인 ZIP을 다시 받습니다.

ZIP을 오른쪽 클릭해 **모두 압축 풀기**를 선택합니다. 대상 칸에 `%LOCALAPPDATA%\UE-DT-Launcher\Windows`를 넣습니다.
승인된 D:·E:의 로컬 NTFS 사용자 폴더도 쓸 수 있습니다. 경로 오류가 나오면 화면의 경로와 지원 ID를 전달합니다.
풀린 폴더에 프로필을 넣고 `UeDtLauncher.exe`를 실행합니다.

정상 화면 · **등록 계속**

회사에서 만든 서명 없는 프로그램을 처음 열 때 Windows 보호 경고가 뜰 수 있습니다. 운영자에게 승인한 파일인지, Windows 정책에 따라 어떻게 실행할지 확인하세요.

### 2/4 Windows에서 등록 요청 보내기

[장비 · 계정] Windows PC · 런처를 실제 사용할 계정

**프로필 파일 선택**에서 받은 프로필을 고르고 **등록 계속**을 누릅니다. 프로필 발급 출처 확인 화면에서 서명 키와 지문을 운영자에게 받은 값과 대조합니다. 배정받은 새 PC 이름으로 **등록 요청 만들기**를 누릅니다. **공개 요청 파일 만들기** 후 **폴더 열기**를 누르고 선택된 `.enroll.json`만 서버 운영자에게 전달합니다.

정상 화면 · **전달 후 등록 확인**

### 3/4 서버에서 승인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 받은 요청을 서버의 `~/uedt-enroll`에 올립니다. **14 신규 PC 등록**에서 PC 이름·키 지문을 대조합니다. 확인한 IP/CIDR와 3D 앱 트랙을 입력하고 **1 다운로드·실행**을 선택합니다. 요약을 확인한 뒤 `y`를 입력하고 **신규 PC 등록 완료**를 본 뒤 `0`으로 나옵니다.

```bash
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
if ($true) {
  $uedtPrep = $null; $hasher = [Security.Cryptography.SHA256]::Create()
  try {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $PWD 'prepare-launcher-folder.ps1'))
    $actual = [BitConverter]::ToString($hasher.ComputeHash($bytes)).Replace('-', '')
  } finally { $hasher.Dispose() }
  if ($actual -ine '{{WINDOWS_PREPARE_SHA}}') { throw '승인 준비 스크립트 SHA-256이 다릅니다.' }
  $uedtPrep = [scriptblock]::Create([Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF))
  'OK'
}
```

정상 화면 · `OK`. SHA-256이 다르다는 오류가 나오면 승인 도구를 다시 받습니다.

관리자 PowerShell에서 승인 도구를 아래 예시처럼 실행해 빈 공용 설치 폴더의 권한을 준비합니다.

```powershell
$folder = 'D:\Demo Launcher'
$account = 'DEMO\DemoUser'
if ($uedtPrep -isnot [scriptblock]) { throw '먼저 준비 도구의 SHA-256을 대조하고 OK를 확인하세요.' } else {
  & $uedtPrep -LauncherFolder $folder -RunAsAccount $account
}
```

정상 화면 · `✅ 업데이트 폴더 권한 확인 완료 · ...`

관리자 창을 닫고 실제 사용자로 로그인합니다. 그 사용자의 일반 PowerShell에서 ZIP과 프로필이 있는 폴더로 이동해 위의 해시 대조 블록을 다시 실행합니다. `OK`를 확인한 같은 창에서 아래 `-Start` 절차를 진행합니다. 성공 뒤 2/4로 돌아갑니다.

```powershell
$folder = 'D:\Demo Launcher'
$account = 'DEMO\DemoUser'
$zip = Join-Path $PWD 'launcher-win-x64.zip'
$enrollmentFile = Join-Path $PWD 'company-enrollment.json'
$sha = '{{WINDOWS_SHA}}'
$build = '{{VERSION}}+{{COMMIT}}'
if ($uedtPrep -isnot [scriptblock]) { throw '먼저 준비 도구의 SHA-256을 대조하고 OK를 확인하세요.' } else {
  & $uedtPrep -LauncherFolder $folder -RunAsAccount $account -Start `
    -InstallZip $zip -InstallZipSha256 $sha -ApprovedBuild $build -EnrollmentProfile $enrollmentFile
}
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
- 서버나 Linux PC에서 반영이 중단되면 같은 계정에서 같은 반영 명령을 다시 실행합니다. Windows에서는 [5장](#5-windows-런처-업데이트)의 업데이트 확인을 사용합니다. 확인이 끝날 때까지 기존 파일을 옮기지 마세요.
- 서버 키 백업은 암호화 상태로 서버 밖 승인 저장소에 보관합니다.
- 제거와 복구는 [10장](#10-제거와-복구)에만 있습니다. 일반 반영이 끝나면 해당 장의 끝 표시에서 멈춥니다.
- 회사용 가이드와 저장된 회사 값은 사내 승인 경로에만 둡니다.

정상 화면 · 실행할 장에서 지정한 정상 결과

### [선택] 이런 화면이 나오면

[장비 · 계정] 오류가 표시된 장비와 실행한 계정

| 실제 문구 | 뜻 | 할 일 |
|---|---|---|
| `서버 번들이 없습니다 · ~/uedt-upload/ue-dt-server-rhel84.tar.gz` | 운영 계정 홈에 번들이 없습니다. | 1장의 폴더와 파일명을 확인하고 승인 파일을 다시 올립니다. |
| `SHA-256이 다릅니다 · 가이드와 파일을 확인하세요` | 가이드의 확인 값과 서버 번들이 다릅니다. | 승인 채널의 파일과 같은 버전 가이드를 다시 받습니다. |
| `런처 업데이트 확인 실패 · 업데이트 폴더의 위치 또는 권한 문제` | Linux 런처가 업데이트 폴더를 사용할 수 없습니다. | 3장의 권한 오류 단계에서 경로를 확인한 뒤 선택 블록을 실행합니다. |
| `다른 작업에서 사용 중인 제거 대상입니다.` | 제거 대상의 사용이 끝나지 않았습니다. | 앱과 런처를 닫고 제거 계획부터 다시 확인합니다. |
| `승인 대기 중입니다. 서버에서 승인한 뒤 'uedt-linux enroll-finish'를 다시 실행하세요.` | 서버 승인이 아직 반영되지 않았습니다. | 운영자에게 공개 요청 파일을 전달했는지 확인하고 승인 통보 뒤 등록을 마칩니다. |
| `[failed] server-unavailable: 배포 서버에 연결할 수 없습니다.` | 등록 PC가 배포 서버에 연결하지 못했습니다. | 주소·네트워크·서버 서비스를 확인한 뒤 같은 등록에서 온라인 확인을 다시 실행합니다. |
| `--output-dir must name a new folder under an existing directory.` | Windows에서 개발자 패키지의 출력 폴더가 이미 있거나 상위 폴더가 없습니다. | 8장의 개발자 명령에서 기존 폴더 아래 새 출력 폴더 이름을 지정합니다. |

정상 화면 · 원인을 해결한 뒤 해당 장의 정상 결과를 확인합니다.

### [선택] 로그와 Windows 지원 확인

[장비 · 계정] 문제가 생긴 장비에서 런처를 쓰던 계정

실패 단계, 종료 코드, 화면의 지원 ID와 로그 경로를 기록합니다. 오류 묶음은 `===== 오류`부터 `===== 끝 =====`까지 복사합니다. 공유 전에 로그에 키·암호·토큰이 없는지 확인하고 승인된 채널을 사용합니다.
Windows에서 **업데이트 확인**의 버전·활성 슬롯·온라인 상태·지원 ID를 전달합니다. 지원 담당자가 정밀 확인을 요청하면 승인 활성 EXE와 설정의 절대 경로, 승인 버전과 전체 커밋을 각각 `$active`, `$config`, `$version`, `$commit`에 넣고 실행합니다.

```powershell
& $active update-check --expect $version --commit $commit --config $config
```

정상 화면 · `OK active=... doctor=ok log=...` 또는 신규 설치의 `OK base=... doctor=ok log=...`

Windows 알림 영역의 **로그 파일 정리**는 목록과 용량을 확인한 뒤 **로그 파일 삭제**로 진행합니다. 서버와 Linux의 정리 방법은 [9장](#9-짧은-명령-모음)을 사용합니다.
서버는 `~/uedt-update-logs`와 결과에 나온 로그 경로를 확인합니다. Linux·Windows는 확인 화면과 명령 결과의 로그 경로를 사용합니다. Windows portable 런처의 충돌 로그는 기본 실행 파일 옆 `logs`에 있습니다. 실행 파일과 `launcher-base-approval.json`은 직접 교체하지 마세요.
Windows에서 **설정 → 일반 → 설치된 3D 앱**을 열면 버전·위치·용량을 볼 수 있습니다. **폴더 열기**로 경로를 확인합니다. 런처 자동 적용은 **설정 → 일반 → 런처 업데이트 자동 적용**에서 관리하며 기본값은 꺼짐입니다.

여기까지 하면 이 장은 끝입니다.

## 8. 3D 앱 패키지 올리기와 등록

> **⬛ 개발자 패키지 · 🟦 패키징 서버** · 반입물 준비·승인·권장판 지정

[장비 · 계정] 패키징 서버 · `demo-server-user`

### [선택] 개발자 PC에서 반입 파일 만들기

[장비 · 계정] Windows 또는 Linux 개발 PC · Developer 런처를 쓰는 개발자

승인된 `project.json`과 UE 패키징을 마친 폴더 또는 ZIP을 준비합니다. 아래 예시에서 앱 경로와 버전을 실제 값으로 바꾸고 해당 OS의 블록 하나만 실행합니다. `ftp-ready`는 아직 없는 출력 폴더여야 합니다. 큰 ZIP은 검사하거나 만드는 동안 몇 분 동안 화면 출력이 조용할 수 있습니다.

```powershell
$source = '.\DemoCity\Windows'
.\UeDtLauncher.Developer.exe prepare-package --project-profile .\project.json `
  --source $source --version 2.4.0 --output-dir .\ftp-ready | Out-Host
```

정상 화면 · `전송 완료 후 운영자가 실행할 명령: ...`

```bash
./UeDtLauncher.Developer prepare-package --project-profile ./project.json \
  --source ./DemoCity/Linux --version 2.4.0 --output-dir ./ftp-ready
```

정상 화면 · `전송 완료 후 운영자가 실행할 명령: ...`

`ftp-ready`에 생긴 **`package.zip`과 외부 `release.json`**을 사용합니다. SHA-256은 `release.json`의 `packageSha256`에서 봅니다. 두 파일을 원래 이름으로 바이너리 전송합니다. 완료 폴더의 예는 `/dt/store/ftp-inbox/upload-demo-city-2.4.0-prod-stable-linux-x64`입니다. 실제 전송 위치는 화면의 **FTP로 package.zip과 release.json을 옮길 위치**에서 확인합니다. 다음 절부터 운영 절차를 진행합니다.
마지막 줄에 `uedt-intake.sh`가 표시되어도 접수는 아래 2/5의 `uedt-server app intake`로 진행합니다. 완료 폴더와 두 파일은 운영 계정 소유이고 다른 계정에 쓰기 권한이 없어야 합니다.

### 1/5 파일 올리고 준비

[장비 · 계정] 패키징 서버 FTP와 Bash · `demo-server-user`

`/dt/store/ftp-inbox` 아래 앱 전용 완료 폴더에 `package.zip`과 `release.json`을 올립니다. `su - demo-server-user`로 바꾼 뒤 아래 두 명령 중 하나만 실행합니다. 프로젝트 ID, 앱 버전, 플랫폼과 FTP 완료 폴더 이름을 입력합니다.

운영용 Shipping 빌드의 기본 환경과 채널은 `prod/stable`입니다.

```bash
~/bin/uedt-server app start
```

정상 화면 · `✅ app start 완료 · 로그 ...`

Development 빌드는 `~/bin/uedt-server app start --env dev --channel beta`로 시작합니다. 명령의 환경·채널은 `release.json`의 값과 같아야 접수됩니다. `dev/beta`에 등록하거나 권장판으로 지정해도 `prod/stable`에 자동 배포되지 않습니다.

### 2/5 접수

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

폴더와 승인된 ZIP의 SHA-256을 대조하고 `접수 <완료 폴더 이름> <ZIP SHA-256 64자리>`를 입력합니다. 형식 예시는 `접수 upload-demo-city-2.4.0-prod-stable-linux-x64 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef`입니다. 마지막 값은 실제 `packageSha256`을 넣습니다.
접수에 성공하면 FTP 완료 폴더의 원본이 지워질 수 있습니다. 실행하기 전에 개발 PC에 ZIP과 `release.json` 사본이 있는지 확인합니다.

```bash
~/bin/uedt-server app intake
```

정상 화면 · `✅ app intake 완료 · 로그 ...`

### 3/5 승인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

2/5 접수 결과의 작업 ID를 기록합니다. 아래 명령이 표시하는 **접수 작업 ID**와 일치하면 같은 ID를 그대로 입력합니다.

```bash
~/bin/uedt-server app approve
```

정상 화면 · `✅ app approve 완료 · 로그 ...`

### 4/5 권장판 지정

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

승인 다음에 Developer 런처에서 프로젝트와 **대상 버전**을 선택해 설치·실행을 확인합니다. 현재 권장판을 기록하고 프로젝트, OS, 앱 버전을 다시 확인한 뒤 화면에 표시된 `승격 <릴리스ID>`를 입력합니다.

```bash
~/bin/uedt-server app promote
```

정상 화면 · `✅ app promote 완료 · 로그 ...`

### 5/5 확인

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

```bash
~/bin/uedt-server app verify
```

정상 화면 · `✅ app verify 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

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
| `enroll` | PC 승인과 프로필 발급 메뉴를 엽니다. 승인하면 등록을 변경합니다. | [6장](#6-windows-런처-처음-설치) | `✅ enroll 완료` |
| `app` | 새 3D 앱을 접수·승인·권장판으로 지정합니다. 조회 외에는 게시 상태를 변경합니다. | `uedt-server app status`로 조회. 반영은 [8장](#8-3d-앱-패키지-올리기와-등록) | `✅ app <동작> 완료 · 로그 ...` (기본 `status`) |
| `log clean` | 오래된 점검 로그를 목록으로 보여 줍니다. `y`를 누르면 해당 로그를 삭제합니다. | 필요한 경우 `--keep 30`으로 남길 개수를 바꿉니다. | `✅ log clean 완료 · ...개 삭제 (...) · 최근 ...개 보존` 또는 `정리할 오래된 로그가 없습니다`. 취소하면 `로그 정리를 취소했습니다.` |
| `help` | 사용할 명령을 조회합니다. | `uedt-server help` | `명령별 설명: uedt-server help <명령>` |
| `rollback` | 서버를 직전판으로 복구합니다. OS별 런처 권장판은 복구 계획에 따라 변경하거나 유지합니다. | [10장](#10-제거와-복구) | `✅ rollback 완료 · 로그 ...` |

`--code`에는 승인된 서버 번들의 16자리 또는 64자리 확인 값을 넣습니다.
`--version`은 확인 또는 복구할 반영 기록의 버전입니다. 생략하면 명령이 기록에서 대상을 찾습니다.
`init`의 단계는 `extract`(기본), `apply`, `verify`입니다. `app`의 단계는 `start`, `intake`, `approve`,
`promote`, `verify`, `status`, `rollback`입니다. 앱 복구는 [10장](#10-제거와-복구)에 있습니다.
`--keep`은 로그 종류별 보관 개수이며 기본은 20개입니다. 복구 기록, 감사와 키 백업은 보존합니다.
서비스·nginx·디스크 자체를 확인해야 하면 각각 `systemctl --user status ue-dt-distribution.service`,
`nginx -t`(nginx 관리자), `df -h /dt`를 사용합니다.

정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.

### [선택] Linux 런처 명령

[장비 · 계정] Linux PC Bash · `demo-linux-user`

| 명령 | 언제 쓰고 무엇이 바뀌나요 | 예시 또는 실행 위치 | 정상 마지막 줄 |
|---|---|---|---|
| `update` | 런처를 업데이트한 뒤 접속을 확인합니다. 런처를 변경합니다. | [3장](#3-linux-런처-업데이트) | `OK active=... doctor=ok` (활성 슬롯 확인 시 ` log=...` 추가) |
| `status` | 등록과 런처 버전, 연결 상태를 조회합니다. | `uedt-linux status` | `저장한 파일 <경로>` |
| `disk status` | 설치된 앱의 위치·버전·용량을 조회합니다. | `uedt-linux disk status` | `합계 <용량>` |
| `location` | `show`는 조회, `set`은 위치 변경, `adopt`는 수동 설치를 넘겨받습니다. | `uedt-linux location show` | 조회는 `직전 설치 폴더 ...`, `트랙 ...`, `배포별 설치 경로 ...`, `선택한 배포 경로 ...`, `설정의 설치 기본 폴더 ...` 또는 `선택한 설치 경로 ...`. 파일에 저장하면 `저장한 파일 <경로>`. 변경은 `설치 구조와 위치를 저장했습니다. ...`, `설치 위치를 저장했습니다. ...`, `선택한 배포 경로 ...`, `현재 설정과 같은 폴더입니다. ...` 또는 `새 설치 위치로 전환했습니다. ...`. |
| `setup` | 등록이 여러 개일 때 사용할 런처와 설정을 저장합니다. | `uedt-linux setup`을 실행해 번호 선택 | `저장 완료 · ...` |
| `enroll-finish` | 서버 승인 뒤 등록을 마칩니다. PC에 설정을 저장합니다. | [4장](#4-linux-런처-처음-설치) | `등록 완료 · 온라인 점검 통과 · ...` |
| `enroll-retry` | 서명 거절 결과가 있을 때 새 이름으로 요청을 만듭니다. | [4장의 거절 뒤 재시도](#선택-거절된-요청-다시-보내기) | `운영자에게 새 .enroll.json을 전달하고 승인 후 'uedt-linux enroll-finish'를 실행하세요.` |
| `run` | 선택한 3D 앱을 내려받거나 갱신하고 실행합니다. | [4장](#4-linux-런처-처음-설치) | `OK ... 프로그램 시작 확인을 마쳤습니다. log=...` 뒤에 런처 확인 안내가 나올 수 있습니다. 최신판이면 `런처 최신 버전 사용 중`입니다. |
| `adopt` | 승인된 수동 설치를 런처 관리로 넘겨받습니다. 설치 기록이 바뀝니다. | [4장의 수동 배포 넘겨받기](#선택-수동-배포한-linux-앱-넘겨받기) | 계획은 `빈 폴더` 또는 `새 폴더`를 구분합니다. 마지막 줄은 `OK path=...`, `작업 경로 ...` 또는 화면에 표시만 하는 `mv -T --no-clobber -- ...`. 설치는 `OK path=... version=... · 보존한 작업 폴더 ...`. |
| `log clean` | 오래된 런처 로그를 정리합니다. 표시된 로그를 삭제하려면 `y`를 입력합니다. | `uedt-linux log clean` | `OK removed=... freed=... kept=... skipped=... log=...` (기록이 없으면 `log=-`) |
| `help` | 사용할 명령을 조회합니다. | `uedt-linux help` | `명령별 설명: uedt-linux help <명령>` |
| `uninstall` | 계획을 확인하고 제거합니다. 지정한 항목을 삭제합니다. | [10장](#10-제거와-복구) | `완료 · 제거 기록 ...`. 짧은 명령의 `지움 · ...` 또는 `남김 · ...` 안내가 뒤따를 수 있습니다. |

`--launcher`와 `--config`는 등록을 이번 명령에서만 지정합니다.
짧은 명령을 다시 설치하려면 현재 버전의 승인된 런처에서 `UeDtLauncher install-cli --launcher <기본 런처> --config <설정>`을 실행합니다. 실행할 때와 같은 일반 계정에서 설치합니다.

정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.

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

`su - demo-linux-user`로 바꿉니다. 런처와 앱을 닫은 뒤 계획을 읽고 실제 제거할 때만 `제거`를 입력합니다. 기본은 3D 앱과 로그를 남깁니다. 서버 등록은 운영자가 따로 확인합니다.

```bash
(l='/home/demo-linux-user/uedt-launcher/UeDtLauncher'
c='/home/demo-linux-user/config/pc.json'
~/bin/uedt-linux uninstall --launcher "$l" --config "$c")
```

정상 화면 · `완료 · 제거 기록 ...` 뒤에 마지막 등록의 원본 짧은 명령을 지웠다면 `지움 · .../bin/uedt-linux · 마지막 등록 제거 후 짧은 명령 삭제`가 나옵니다. 다른 등록이나 변경된 파일을 보존하면 `남김`이 표시될 수 있습니다.

### [제거] Windows

> **하면 안 되는 때** · 업데이트 중이거나 이 Windows PC에서 런처를 계속 쓸 때는 실행하지 마세요.

[장비 · 계정] Windows PC · 처음 등록한 계정

**설정 → 일반 → 런처 제거...**에서 계획을 확인한 뒤 **런처 제거**를 누릅니다. **제거할까요?**에서 계획을 다시 확인하고 진행하려면 **예, 제거합니다**를 누릅니다. 기본은 3D 앱과 확인·지원 로그 보존입니다. 서버 등록 정리가 필요하면 결과의 PC 이름을 운영자에게 전달합니다.
처음부터 1.2.2 이상 ZIP을 풀어 설치한 PC는 런처 폴더의 `uninstall-launcher.cmd`로 같은 화면을 열 수 있습니다. 이 절차는 휴대용 런처에 적용합니다. 결과가 **일부 남음**이면 파일을 쓰는 프로그램을 닫고 **다시 시도**합니다.

정상 화면 · 제거 결과와 남은 항목

### [복구] 서버와 런처 권장판

> **하면 안 되는 때** · 운영 책임자가 서버 복구를 승인하지 않았으면 실행하지 마세요.

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

`su - demo-server-user`로 바꿉니다. 현재 서버와 되돌릴 버전을 대조합니다. 화면에서 Windows·Linux 권장판의 변경·유지 계획 또는 서버만 복구한다는 안내를 확인한 뒤 표시된 `복구 <버전>`을 입력합니다. 이미 새 런처를 받은 PC는 설치된 버전을 계속 사용합니다.

```bash
~/bin/uedt-server rollback
```

정상 화면 · `✅ rollback 완료 · 로그 ...`

### [복구] 3D 앱 권장판

> **하면 안 되는 때** · 운영 책임자가 앱 복구를 승인하지 않았으면 실행하지 마세요.

[장비 · 계정] 패키징 서버 Bash · `demo-server-user`

8장 등록 기록의 앱과 복구 대상을 대조하고 화면에 표시된 `복구 <릴리스ID>`를 입력합니다.

```bash
~/bin/uedt-server app rollback
```

정상 화면 · `✅ app rollback 완료 · 로그 ...`

여기까지 하면 이 장은 끝입니다.

[저장소 README](https://github.com/YonghoKwon/UE-DT-LAUNCHER/blob/{{COMMIT}}/README.md)에서 운영·개발 문서로 이동합니다.

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
{{ASSETS}}
<!-- assets:end -->
