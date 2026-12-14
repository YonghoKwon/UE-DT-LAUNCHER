# Linux 배포 서버

> **이 PC에 맞게 바꿀 값**
>
> 반입 폴더와 번들 이름, 승인된 해시, 운영 계정, 외부 origin, 메타데이터 키 ID, 기존 정적 조회 경로, nginx vhost, 갱신에 쓸 설정 파일을 준비합니다. 번들 설치 루트는 `/dt`이며 다른 디스크는 그 위치에 승인된 로컬 XFS로 마운트합니다.

**운영자 / Linux Bash**에서 반입 폴더와 현재 계정·마운트·게시 위치를 찾습니다. 신규 서버에는 활성 링크가 아직 없을 수 있습니다. nginx 담당자는 root 셸에서 `nginx -T`로 현재 vhost와 포트를 확인하세요.

```bash
pwd
id -un
findmnt --target /dt -o TARGET,SOURCE,FSTYPE,OPTIONS
df -h /dt
ls -ld -- /dt /dt/publish/dt-current
```

등록과 빠른 확인에 사용할 값입니다. 실제 활성 경로를 위에서 찾은 뒤 같은 Bash에 붙여 넣습니다. 설정과 출력 폴더는 서버에 맞게 지정합니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
server_json=/dt/config/server.json
setup=./dt-setup.sh
setup_conf="$HOME/dt-setup.conf"
project_id=demo
profile_out="$HOME/profile-out/company-enrollment.json"
```

## 배치 방식과 파일시스템

| 방식 | 담당·실행 위치 | 시작 전 확인 |
|---|---|---|
| `dt-setup` 번들 | 서버 운영자 / Linux 서버, nginx 변경은 root 담당자 | Linux x86-64, RHEL 8.4 계열 대상 게시본, canonical `/dt`가 쓰기·실행 가능한 로컬 XFS. 기존 nginx 포트 80과 loopback `127.0.0.1:18500`을 사용 |
| 별도 수동 배치 | Linux 시스템 관리자와 저장소 소유자 | 쓰기 가능한 전용 로컬 권위 저장소. 수동 설치 도구는 로컬 XFS 또는 ext4를 검사. 배치별 권한, OS 잠금·원자 변경 및 복구를 검증 |

서버 운영자의 실제 로그인은 승인된 배포 절차에서 확인하세요. `dt-setup.sh`는 반입·권한 설정이 끝난 비root 운영 계정의 세션에서 실행합니다. 실행 계정은 설치 설정의 `operatorUser`와 일치해야 하며 기본값은 `uedt-distribution`입니다. 파일 저장소의 OS별 검증 근거는 [AuthorityHarness](../../tools/AuthorityHarness/PLATFORM.md)에 있습니다.

## 번들 설치와 nginx 전환

**운영자 / Linux 서버 Bash**에서 짧은 명령을 설치한 뒤
`uedt-server --help`로 전체 명령을 확인합니다. `uedt-server help update`와
`uedt-server update --help`는 같은 반영 도움말을 표시합니다. `help`,
`--help`, `-help`, `-h`, `-?`는 도움말을 출력하고 코드 0으로 종료합니다.
명령을 잘못 입력하거나 `log` 뒤의 하위 명령을 빠뜨리면 현재 터미널에
한국어로 안내하고 코드 2로 종료합니다.

1. **운영자 / Linux 서버 Bash**. 운영 계정으로 `mkdir -p -- "$HOME/uedt-upload"`를 실행합니다. 전송 담당자는 승인된 `ue-dt-server-rhel84.tar.gz`를 운영 계정 홈의 `uedt-upload`에 바이너리 모드로 올립니다. 승인 번들에 포함된 `prepare-server-bundle.sh`를 운영 계정 홈에 전달합니다. 저장소의 [번들 준비 도구](../../scripts/prepare-server-bundle.sh)를 사용하는 경우 같은 승인 소스의 `operator-error.sh`와 `operator_error.py`도 함께 LF 줄바꿈으로 전달합니다.

   ```bash
   version=1.1.4  # 반입한 버전으로 변경
   ```

   같은 Bash에서 아래 한 줄로 승인 해시를 입력합니다.

   ```bash
   { read -r -p '승인 채널에서 받은 서버 번들 SHA-256: ' expected || { rc=$?; share=$(mktemp -- /tmp/uedt-sha.XXXXXXXX.share.log 2>/dev/null) || share=-; if [[ $share != - ]]; then printf '%s\n' '원인: 해시 입력이 끝났습니다.' >"$share"; fi; printf '%s\n' '===== 오류 =====' "단계: prepare   종료 코드: $rc" '원인: 해시 입력이 끝났습니다.' "로그: $share" '===== 끝 =====' >&2; (exit "$rc"); }; } && :
   ```

   입력이 끝나면 같은 Bash에서 번들을 준비합니다.

   ```bash
   bash "$HOME/prepare-server-bundle.sh" "$version" "$expected" &&
     cd -- "$HOME/uedt-bundle/release-$version/ue-dt-server-rhel84" &&
     cp -n dt-setup.conf.example dt-setup.conf
   ```

   도구는 아카이브와 내부 `SHA256SUMS`를 검증하고 작업 경로를 출력합니다. `~/uedt-bundle/release-<버전>`이 이미 있으면 멈춥니다. 실패한 폴더는 보존하고 반입 해시와 작업 기록을 확인한 뒤 운영자가 기존 폴더를 다른 곳으로 옮기거나 검증된 작업 폴더를 사용할지 판단합니다.
   운영 계정 홈과 `uedt-upload`, `uedt-bundle`은 운영 계정이 소유하고 그룹·기타 쓰기를 막아야 합니다. 권한 오류가 나면 출력된 경로와 수정 명령을 확인하세요. 예를 들어 `chmod go-w -- "$HOME/uedt-upload"`로 공유 쓰기를 해제한 뒤 다시 실행합니다.

   `dt-setup.conf`에서 승인된 `publicUrl`, `signingKeyId`, `legacyProbe`와 운영 계정 `operatorUser`를 지정합니다. 정적 배포가 없는 새 서버에서는 `cutover`와 404가 반환되는 점검 경로를 사용합니다. 기존 정적 배포를 유지할 때는 `coexist`와 현재 200을 반환하는 정적 점검 경로를 지정합니다. 여기서 사용하는 HTTP는 평문이며 PC 요청 서명과 메타데이터 서명을 사용합니다.
2. **운영자 / 같은 폴더**. 사용자 systemd 배치에서는 관리자에게 사용자 bus와 linger 상태를 확인합니다. 지원되는 crond 예비안은 부팅 방식과 로그를 별도로 인수합니다. `check`에서 디스크 사용률 70%부터 경고하고 85%에서 중단합니다. 권한, 설치 공간, XFS, 포트, 무결성 오류를 해소한 뒤 실행하세요.

   ```bash
   { ./dt-setup.sh check && ./dt-setup.sh install && ./dt-setup.sh admin-request; } && :
   ```

   정상 설치는 이전 정적 자료를 보존하고 백엔드 Catalog의 미인증 401을 확인합니다. `admin-request`가 출력한 인계서를 nginx 담당자에게 전달합니다.
3. **nginx 담당자 / Linux root 셸**. 검증한 번들과 인계서의 모드를 대조합니다. `nginx -T`로 현재 default vhost, 기존 인증·캐시·rewrite·로그를 확인하고, 인계서로 생성한 세 signed location과 전용 로그를 현재 배치에 맞게 검토합니다. 공존 시 기존 정적 규칙을 유지합니다. 인계서의 백업·후보 적용 명령을 사용합니다. 실패하면 인계서에 기록된 원본을 복원한 뒤 구문 검사와 reload를 확인합니다.

   ```bash
   nginx -t && systemctl reload nginx
   ```

4. **운영자 / 설치 번들 폴더**. 공개 origin 및 loopback Catalog 미인증 401, 서명 challenge, 정적 경로가 모드에 맞는지 확인합니다. 이후 [PC 등록](../enrollment.md)을 진행합니다. 콘솔의 등록 요청 받은 편지함은 운영 계정의 `~/uedt-enroll`이며, 서버 JSON의 `consoleEnrollmentInbox`에서 지정할 수 있습니다.

   ```bash
   ./dt-setup.sh verify && :
   ```

   사용자 unit은 `journalctl --user -u ue-dt-distribution.service`, crond는 `/dt/.dt-setup/cron.log`로 확인합니다. 설치 도구로 배치한 서버 CLI의 crash 보고서는 `/dt/config/distribution-logs/`에 저장됩니다. 재부팅·실제 PC 인증·Range는 [운영 인수](operational-acceptance.md)에서 기록합니다.

## 병행 종료와 cutover 승인

**네트워크·배포·nginx 담당자 / 승인된 클라이언트와 Linux 서버**가 같은 후보와 실제 origin에서 확인합니다. 병행 설정의 일반 정적 경로는 PC별 백엔드 정책 없이 제공되고, 기존 개발자 정적 경로의 Basic 자격은 HTTP에서 평문으로 전송됩니다. 요청 서명과 메타데이터 서명을 적용한 HTTP에서도 네트워크 관측자는 요청 메타데이터와 다운로드 본문을 볼 수 있습니다. 회사가 승인한 접속 범위를 방화벽·네트워크 배치에서 확인하고 관측·실시간 중계 잔여 위험의 승인자를 기록합니다. 기밀성이 필요한 트랙은 승인된 TLS 종단 또는 네트워크 격리 방안을 확정한 뒤 배치합니다.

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
config=/dt/config-approved/dt-setup-cutover.conf
./dt-setup.sh admin-request --config "$config" && :
# nginx 담당자가 적용 및 reload를 완료한 뒤 실행
./dt-setup.sh verify --config "$config" && :
```

전환 후 동일한 클라이언트 위치에서 이전 정적 URL마다 응답 코드를 기록합니다. 아래 명령은 본문과 자격을 출력하지 않습니다. 등록 PC의 서명 경로는 [Windows의 연결 진단](../clients/windows.md#연결-점검)이나 [Linux의 목록 조회](../clients/linux.md#허용-배포와-설치-상태-조회) 후 승인된 설치 입력으로 확인합니다.

```bash
read -r -p '검증할 이전 정적 URL: ' legacy_url
```

같은 Bash에서 입력한 URL을 조회합니다.

```bash
curl --silent --show-error --output /dev/null --write-out '%{http_code}\n' "$legacy_url"
```

## 업데이트와 원복

업데이트는 승인된 이전 FTP 접수 도구를 검증하고 새 도구로 원자 교체한 뒤 기존 파일을 `/dt/tools/uedt-intake.sh.previous-<작업 ID>`에 보관합니다. **관리자 요청**이 표시되면 기존 승인 파일을 유지한 상태입니다. 관리자는 승인 번들의 내부 해시를 확인하고 기존 도구를 보관한 뒤 같은 볼륨에서 새 `tools/uedt-intake.sh`를 배치해 운영 계정이 실행할 수 있는지 확인합니다. 승인 이력과 일치하지 않는 파일이 있으면 기존 경로를 보존하고 출처를 확인하세요.

**운영자 / Linux 서버 Bash**에서 승인된 변경 시간에 실행합니다. [번들 설치의 첫 단계](#번들-설치와-nginx-전환)에서 반입과 압축 해제를 마치고 새 버전 폴더로 이동합니다. 기존 설치 설정 파일을 지정하세요. 갱신 전 [오프라인 백업](maintenance.md#오프라인-백업과-복원)과 키 백업을 확인합니다. [권위 형식 호환](project-appearance.md#업데이트와-원복-호환)과 이전 서버의 지원 형식도 확인합니다.

이전 서버가 게시 폴더의 `server-linux-x64/logs/`에 남긴 정상 형식의 crash 보고서는 제자리에 보관합니다. 갱신 후와 원복 후 검증에는 새 번들의 `dt-setup.sh verify`를 사용하세요. 게시 파일의 변경이나 다른 추가 파일을 발견하면 검증이 중단됩니다.

기존 설치를 처음 갱신할 때는 승인 설정을 복사하고, 현재 `/dt`를 운영하는 동일 계정명을 복사본의 `operatorUser`에 추가합니다. 그 계정으로 로그인해 복사본을 모든 새 번들 명령의 `--config`에 전달하세요. 구 번들은 기존 네 필드 설정을 사용하므로 원본은 보관합니다.

```bash
config=/dt/config-approved/dt-setup.conf
./dt-setup.sh check --config "$config" &&
  ./dt-setup.sh update --config "$config" &&
  ./dt-setup.sh verify --config "$config" && :
```

정상 결과는 `/dt/publish/dt-current`가 새 서버·CLI 쌍을 가리키고 공개·내부 조회가 통과하는 상태입니다. 각 명령은 상세 출력 뒤에 `dt-setup check · 성공`처럼 결과를 한 줄로 표시합니다. 실패하면 앞선 상세 결과에서 원인을 확인하세요. 시작 또는 loopback 확인 실패 시 설치기가 직전 게시본과 서비스를 복구합니다. 설치 journal이 남았다면 기록을 보존하고 현재 설치에 사용한 번들의 `install`로 정상화한 뒤 새 작업을 다시 판단합니다.

운영자가 원복을 승인하면 설치와 같은 설정을 지정합니다. 첫 설치 자체를 원복한다면 nginx 원복 순서를 담당자와 먼저 조율하세요.

```bash
./dt-setup.sh rollback --config "$config" &&
  ./dt-setup.sh verify --config "$config" && :
```

위 연결 명령은 **게시본 업데이트 원복**에서 사용합니다. 첫 설치 원복의 성공 판정은 이전 서비스·정적 경로 복귀입니다. 형식이 맞지 않는 후보는 서비스 중지 전에 거부됩니다. 오류가 나면 더 오래된 바이너리를 직접 가리키기 전에 활성 서버의 형식과 journal을 확인합니다.

## 등록 프로필과 PC 관리

**1. 등록 프로필 재생성 · 운영자 Bash · 약 1분.** 앞의 서버 값 블록을 실행합니다. 출력 폴더를 준비하고 새 파일 이름을 사용합니다. 일반 프로필의 기본은 `general` 및 `prod/stable`입니다. 개발자용은 `--role developer --environment dev --channel beta`처럼 승인된 초기 트랙을 전달합니다. 같은 작업은 콘솔 **19 등록 프로필 저장**에서 할 수 있습니다. 성공한 프로필은 승인 채널로 실제 PC 사용자에게 전달합니다.

로그에 등록용 서명 공개키 누락이 표시되면 안내된 `release-public.pem` 경로에 현재 서버 서명 키와 짝을 이루는 승인 공개키를 복원한 뒤 다시 발급하세요.

```bash
umask 077
if log=$(mktemp "$HOME/uedt-enrollment-profile.XXXXXXXX.log"); then
    if (mkdir -p -- "$(dirname -- "$profile_out")" &&
        "$server" enrollment-profile --project-id "$project_id" --output "$profile_out" --config "$server_json") >"$log" 2>&1; then
        printf '✅ 등록 프로필 저장 · %s\n' "$log"
    else
        printf '❌ 등록 프로필 저장 · %s\n' "$log"
    fi
else
    printf '❌ 등록 프로필 로그 생성\n'
fi
```

**2. 이름·대기 요청 · 운영자 콘솔 · 변경당 약 1~3분.** 같은 Bash에서 대화형 명령을 한 줄만 실행합니다.

```bash
"$server" console --config "$server_json"
```

| 메뉴 | 확인과 다음 작업 |
|---|---|
| **21 PC 이름 확인** | 배정하려는 등록 ID를 입력합니다. 사용 중 또는 영구 폐기된 이름이면 다른 이름을 정합니다. |
| **20 대기 요청** | 받은 편지함의 이름·요청 파일을 확인하고 정리할 대기 요청을 선택합니다. 변경은 미리보기를 읽고 `y`로 승인합니다. 다음 등록에 사용할 요청은 보관합니다. |
| **14 신규 PC 등록** | 이름 충돌로 거절되면 해당 단일 요청에 대해 서버가 표시한 서명 거절 결과를 사용자에게 전달합니다. [요청 다시 만들기](../enrollment.md#요청-다시-만들기) |

콘솔의 결과를 작업 기록에 `✅ 완료` 또는 `❌ 확인 필요` 한 줄로 남기고 관련 메시지와 로그 위치를 기록합니다.

## 반영 뒤 빠른 확인

**운영자 / Linux 서버 Bash · 약 1~5분.** 상단 값 블록의 `setup`과 `setup_conf`를 점검한 뒤 같은 Bash에서 실행합니다. 서비스와 활성 게시본, 사용률과 최대 ZIP 기준 여유 공간을 확인합니다. 용량 경고는 로그에서 확인하고 위험이면 실패로 처리합니다.

```bash
umask 077
if log=$(mktemp "$HOME/uedt-verify.XXXXXXXX.log"); then
    if "$setup" verify --quick --config "$setup_conf" >"$log" 2>&1; then
        printf '✅ 서버 빠른 확인 · %s\n' "$log"
    else
        printf '❌ 서버 빠른 확인 · %s\n' "$log"
    fi
else
    printf '❌ 서버 확인 로그 생성\n'
fi
```

`overview`는 기본으로 프로젝트, 키, 등록 PC, 접수·게시 상태를 읽습니다. 용량이 필요할 때 `overview --section disk --config "$server_json"` 또는 콘솔 **18 → 1**을 사용합니다. 용량 집계가 오래 걸려도 진행 상태를 확인하며 기다립니다. 진행 표시는 표준 오류로 흐르므로 JSON 본문을 저장할 때 두 스트림을 분리합니다. [서버 한눈에 보기](maintenance.md#서버-한눈에-보기)

## 수동 설치

**시스템 관리자 / Linux 서버의 저장소 루트**에서 검증된 self-contained 게시본, 서버 설정, 서명키 원본 및 검토한 nginx 설정을 준비합니다. 아래 인수는 승인된 사전 준비 디렉터리의 예입니다. 제품의 예시 HTTP 설정은 조회·다운로드용 본문 제한이 있으므로 서명 HTTP 업로드를 사용할 배치에는 [릴리스 설정](release.md#선택형-서명-http-업로드)을 먼저 확인하세요.

```bash
sudo bash ./scripts/install-server.sh --apply /srv/uedt-input/server /srv/uedt-input/launcher /srv/uedt-input/config /srv/uedt-input/keys /srv/uedt-input/ue-dt.conf
```

생성된 배치와 unit을 확인하고 출력에 따라 관리자가 기동합니다. nginx 구문 및 서비스 상태, 공개 Catalog의 401과 승인 PC의 인증 조회를 확인합니다. 경로 충돌 또는 파일시스템 오류가 나오면 원본·기존 unit을 보존하고 설치 출력의 실패 경로를 검토합니다.

## 서버 시작과 접수 오류

| 출력 | 운영자 확인 |
|---|---|
| `ERROR [missing-store-root]` | JSON의 권위 저장소 경로와 마운트를 확인합니다. 최초 설치면 설정에 지정된 빈 루트를 만들고 실제 서비스 계정에 쓰기 권한을 부여합니다. 기존 설치는 올바른 볼륨·설정을 복구합니다. |
| `ERROR [authority-mount-mismatch]` | 권위 저장소 루트, 초기화 staging과 권위 하위 경로가 같은 로컬 마운트여야 합니다. `findmnt --target <경로>`로 각각 확인하고 승인된 배치를 복구합니다. |
| `IntakeStorageIo` | 표시된 작업 단계와 지원 ID를 확보합니다. 마운트·권한·여유 공간과 작업 잠금을 확인한 뒤 [접수와 보존 자료](release.md#기본-ftp-반입과-게시)를 점검합니다. |

## 번들 제작

**배포 도구 담당 / Linux 또는 WSL의 저장소 루트**에서 .NET 8 SDK와 Python 3을 사용합니다. Microsoft의 .NET 8 지원은 2026년 11월 10일에 종료됐습니다. [공식 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

```bash
dotnet publish src/UeDtLauncher.DistributionServer -c Release -r linux-x64 --self-contained true -o publish/dt-server
dotnet publish src/UeDtLauncher -c Release -r linux-x64 --self-contained true -o publish/dt-cli
python3 tools/build-dt-setup-bundle.py --server publish/dt-server --cli publish/dt-cli --output publish/dt-bundle
```

번들과 SHA-256을 전달합니다. 제작기에서 ELF나 glibc 검사가 실패하면 대상 OS 및 게시본의 아키텍처·네이티브 의존성을 확인합니다. [Rocky 재현 절차](../../tools/docker/prod-server/README.md)
