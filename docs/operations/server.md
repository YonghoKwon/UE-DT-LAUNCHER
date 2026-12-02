# Linux 배포 서버

## 배치 방식과 파일시스템

| 방식 | 담당·실행 위치 | 시작 전 확인 |
|---|---|---|
| `dt-setup` 번들 | 서버 운영자 / Linux 서버, nginx 변경은 root 담당자 | Linux x86-64, RHEL 8.4 계열 대상 게시본, canonical `/dt`가 쓰기·실행 가능한 로컬 XFS. 기존 nginx 포트 80과 loopback `127.0.0.1:18500`을 사용 |
| 별도 수동 배치 | Linux 시스템 관리자와 저장소 소유자 | 쓰기 가능한 전용 로컬 권위 저장소. 수동 설치 도구는 로컬 XFS 또는 ext4를 검사. 배치별 권한, OS 잠금·원자 변경 및 복구를 검증 |

서버 운영자의 실제 로그인은 승인된 배포 절차에서 확인하세요. `dt-setup.sh`는 반입·권한 설정이 끝난 비root 운영 계정의 세션에서 실행합니다. 실행 계정은 설치 설정의 `operatorUser`와 일치해야 하며 기본값은 `uedt-distribution`입니다. 파일 저장소의 OS별 검증 근거는 [AuthorityHarness](../../tools/AuthorityHarness/PLATFORM.md)에 있습니다.

## 번들 설치와 nginx 전환

1. **운영자 / Linux 서버 Bash**. 승인된 번들을 새 작업 폴더에 반입하고 신뢰 경로에서 받은 해시와 비교합니다. 같은 폴더에서 번들을 푼 뒤 설정 예제를 복사합니다. 기존 설정 파일이 있으면 그 파일을 검토해 사용하세요.

   ```bash
   sha256sum ./ue-dt-server-rhel84.tar.gz
   tar -xzf ./ue-dt-server-rhel84.tar.gz
   cd ./ue-dt-server-rhel84
   sha256sum -c SHA256SUMS
   cp -n dt-setup.conf.example dt-setup.conf
   ```

   `dt-setup.conf`에서 승인된 `publicUrl`, `signingKeyId`, 기존 정적 파일의 `legacyProbe`와 운영 계정 `operatorUser`를 지정합니다. `coexist`는 기존 정적 경로를 유지합니다. 운영 승인을 받은 `cutover`는 그 경로에 404를 반환합니다. 여기서 사용하는 HTTP는 평문이며 PC 요청 서명과 메타데이터 서명을 사용합니다.
2. **운영자 / 같은 폴더**. 사용자 systemd 배치에서는 관리자에게 사용자 bus와 linger 상태를 확인합니다. 지원되는 crond 예비안은 부팅 방식과 로그를 별도로 인수합니다. `check`에서 디스크 사용률 70%부터 경고하고 85%에서 중단합니다. 권한, 설치 공간, XFS, 포트, 무결성 오류를 해소한 뒤 실행하세요.

   ```bash
   ./dt-setup.sh check && ./dt-setup.sh install && ./dt-setup.sh admin-request
   ```

   정상 설치는 이전 정적 자료를 보존하고 백엔드 Catalog의 미인증 401을 확인합니다. `admin-request`가 출력한 인계서를 nginx 담당자에게 전달합니다.
3. **nginx 담당자 / Linux root 셸**. 검증한 번들과 인계서의 모드를 대조합니다. `nginx -T`로 현재 default vhost, 기존 인증·캐시·rewrite·로그를 확인하고, 인계서로 생성한 세 signed location과 전용 로그를 현재 배치에 맞게 검토합니다. 공존 시 기존 정적 규칙을 유지합니다. 인계서의 백업·후보 적용 명령을 사용합니다. 실패하면 인계서에 기록된 원본을 복원한 뒤 구문 검사와 reload를 확인합니다.

   ```bash
   nginx -t && systemctl reload nginx
   ```

4. **운영자 / 설치 번들 폴더**. 공개 origin 및 loopback Catalog 미인증 401, 서명 challenge, 정적 경로가 모드에 맞는지 확인합니다. 이후 [PC 등록](../enrollment.md)을 진행합니다. 콘솔의 등록 요청 받은 편지함은 운영 계정의 `~/uedt-enroll`이며, 서버 JSON의 `consoleEnrollmentInbox`에서 지정할 수 있습니다.

   ```bash
   ./dt-setup.sh verify
   ```

   사용자 unit은 `journalctl --user -u ue-dt-distribution.service`, crond는 `/dt/.dt-setup/cron.log`로 확인합니다. 설치 도구로 배치한 서버 CLI의 crash 보고서는 `/dt/config/distribution-logs/`에 저장됩니다. 재부팅·실제 PC 인증·Range는 [운영 인수](operational-acceptance.md)에서 기록합니다.

## 업데이트와 원복

**운영자 / Linux 서버 Bash**에서 승인된 변경 시간에 실행합니다. 새 번들의 해시를 검증하고 기존 설치 설정 파일을 지정하세요. 갱신 전 [오프라인 백업](maintenance.md#오프라인-백업과-복원)과 키 백업을 확인합니다. [권위 형식 호환](project-appearance.md#업데이트와-원복-호환)과 이전 서버의 지원 형식도 확인합니다.

이전 서버가 게시 폴더의 `server-linux-x64/logs/`에 남긴 정상 형식의 crash 보고서는 제자리에 보관합니다. 갱신 후와 원복 후 검증에는 새 번들의 `dt-setup.sh verify`를 사용하세요. 게시 파일의 변경이나 다른 추가 파일을 발견하면 검증이 중단됩니다.

기존 설치를 처음 갱신할 때는 승인 설정을 복사하고, 현재 `/dt`를 운영하는 동일 계정명을 복사본의 `operatorUser`에 추가합니다. 그 계정으로 로그인해 복사본을 모든 새 번들 명령의 `--config`에 전달하세요. 구 번들은 기존 네 필드 설정을 사용하므로 원본은 보관합니다.

```bash
config=/dt/config-approved/dt-setup.conf
./dt-setup.sh check --config "$config" &&
  ./dt-setup.sh update --config "$config" &&
  ./dt-setup.sh verify --config "$config"
```

정상 결과는 `/dt/publish/dt-current`가 새 서버·CLI 쌍을 가리키고 공개·내부 조회가 통과하는 상태입니다. 시작 또는 loopback 확인 실패 시 설치기가 직전 게시본과 서비스를 복구합니다. 설치 journal이 남았다면 기록을 보존하고 현재 설치에 사용한 번들의 `install`로 정상화한 뒤 새 작업을 다시 판단합니다.

운영자가 원복을 승인하면 설치와 같은 설정을 지정합니다. 첫 설치 자체를 원복한다면 nginx 원복 순서를 담당자와 먼저 조율하세요.

```bash
./dt-setup.sh rollback --config "$config" &&
  ./dt-setup.sh verify --config "$config"
```

위 연결 명령은 **게시본 업데이트 원복**에서 사용합니다. 첫 설치 원복의 성공 판정은 이전 서비스·정적 경로 복귀입니다. 형식이 맞지 않는 후보는 서비스 중지 전에 거부됩니다. 오류가 나면 더 오래된 바이너리를 직접 가리키기 전에 활성 서버의 형식과 journal을 확인합니다.

## 수동 설치

**시스템 관리자 / Linux 서버의 저장소 루트**에서 검증된 self-contained 게시본, 서버 설정, 서명키 원본 및 검토한 nginx 설정을 준비합니다. 아래 인수는 승인된 사전 준비 디렉터리의 예입니다. 제품의 예시 HTTP 설정은 조회·다운로드용 본문 제한이 있으므로 서명 HTTP 업로드를 사용할 배치에는 [릴리스 설정](release.md#선택형-서명-http-업로드)을 먼저 확인하세요.

```bash
sudo bash ./scripts/install-server.sh --apply /srv/uedt-input/server /srv/uedt-input/launcher \
  /srv/uedt-input/config /srv/uedt-input/keys /srv/uedt-input/ue-dt.conf
```

생성된 배치와 unit을 확인하고 출력에 따라 관리자가 기동합니다. nginx 구문 및 서비스 상태, 공개 Catalog의 401과 승인 PC의 인증 조회를 확인합니다. 경로 충돌 또는 파일시스템 오류가 나오면 원본·기존 unit을 보존하고 설치 출력의 실패 경로를 검토합니다.

## 번들 제작

**배포 도구 담당 / Linux 또는 WSL의 저장소 루트**에서 .NET 8 SDK와 Python 3을 사용합니다. Microsoft의 .NET 8 지원은 2026년 11월 10일에 종료됐습니다. [공식 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

```bash
dotnet publish src/UeDtLauncher.DistributionServer -c Release -r linux-x64 --self-contained true -o publish/dt-server
dotnet publish src/UeDtLauncher -c Release -r linux-x64 --self-contained true -o publish/dt-cli
python3 tools/build-dt-setup-bundle.py --server publish/dt-server --cli publish/dt-cli --output publish/dt-bundle
```

번들과 SHA-256을 전달합니다. 제작기에서 ELF나 glibc 검사가 실패하면 대상 OS 및 게시본의 아키텍처·네이티브 의존성을 확인합니다. [Rocky 재현 절차](../../tools/docker/prod-server/README.md)
