# Rocky Linux 8.4 배포 서버 통합 시험

Windows Docker Desktop의 Linux 엔진에서 새 실행 ID마다 격리된 스택을 띄웁니다. 서명 origin은 모든 시험 클라이언트에서 `http://host.docker.internal:18080`입니다. 시작 전 `host.docker.internal`이 시험에 사용할 사설 LAN 어댑터를 가리키는지 확인하세요. 준비 스크립트는 이 주소에 바인딩할 수 있는지 검사하고 실행 기록에 고정합니다. `frontend-net`이 공개 HTTP 포트 `18080→80`과 nginx·dist가 공유하는 네트워크 네임스페이스를 유지합니다. dist는 그 네임스페이스의 `127.0.0.1:18500`에만 바인딩합니다. SSH 공개 포트는 `127.0.0.1:12222→22`입니다.

## 준비와 기동

저장소 루트에서 Windows PowerShell과 Python 3.12로 실행합니다. 기록 폴더는 실행마다 새로 사용합니다.

```powershell
$id = 'd01d' + [Guid]::NewGuid().ToString('N').Substring(0,12)
$root = Join-Path $env:LOCALAPPDATA "uedt-prod-$id"
New-Item -ItemType Directory $root | Out-Null
$work = Join-Path $root 'fixture'
$win = Join-Path $root 'win'
$linux = Join-Path $root 'linux'
$multi = Join-Path $root 'server-multi'
$sha = git rev-parse HEAD
python tools/publish_runtime_cohort.py --output $win --source-ref $sha --rid win-x64
python tools/publish_runtime_cohort.py --output $linux --source-ref $sha --rid linux-x64
dotnet publish "$linux/source/src/UeDtLauncher.DistributionServer/UeDtLauncher.DistributionServer.csproj" -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false "-p:SourceRevisionId=$sha" -o $multi
python tools/prepare_prod_server.py stage --run-id $id --work $work --linux-cohort "$linux/cohort.json"
python tools/prepare_prod_server.py up --run-id $id --work $work --server-multi $multi
```

각 명령의 종료 코드를 확인합니다. `up`은 고정 Rocky 8.4 이미지에서 ELF 요구 버전을 검사하고, 시험 서명 키와 정책을 준비한 뒤 `frontend-net`, `dist`, `nginx`, `sshd`를 기동합니다. 게시된 서버는 빈 `/dt/store`에서 세대 0을 생성합니다. 기존 파일이 들어 있는 별도의 미인식 루트는 변경 전에 거부되는지 대조합니다.

`dist`가 하나의 `store` 볼륨 전체를 쓰며, `sshd`는 같은 볼륨의 `incoming`(쓰기 가능)과 `upload-status`(읽기 전용)만 각각 `volume.subpath`로 사용합니다. SSH는 별도 `upload` 브리지에서 실행합니다. SSH 세션의 `/dt/store`는 chroot 내부 경로이며 제품 업로드에 필요한 명령과 제한된 SFTP 요청만 허용합니다. 클라이언트는 SFTP를 사용하는 OpenSSH `scp`가 필요합니다. `config`와 `keys`는 `dist`에서 읽기 전용입니다. SSH 시험에 쓸 키는 `stage --ssh-public-key <키.pub>`로 전달합니다. 옵션을 생략하면 개인키를 보관하지 않는 시험용 공개키를 준비합니다.

## 설치·직접 접속·점유 측정

```powershell
python tools/prepare_prod_server.py connect --run-id $id --work $work --win-cohort "$win/cohort.json"
python tools/prepare_prod_server.py direct --run-id $id --work $work
python tools/prepare_prod_server.py measure --run-id $id --work $work --win-cohort "$win/cohort.json" --ue-package 'C:\UE\Demo\Saved\StagedBuilds\Windows'
python tools/prepare_prod_server.py restart --run-id $id --work $work
```

`connect`는 Windows와 Linux portable CLI 설치에서 `run --no-launch`를 실행하고 Manifest의 모든 파일을 비교합니다. Linux DNS 해석에 실패하면 Docker의 `host-gateway`를 시도합니다. 기본 주소에서 연결이 거부되고 LAN 공개 주소에서 401을 확인하면 일회용 Linux 컨테이너에만 합성 fixture의 호스트 바인딩 주소를 쓰는 임시 호스트 매핑를 적용합니다. 서명 origin은 모든 경로에서 동일합니다. `direct`는 시뮬레이터의 `extra_hosts`에 `host.docker.internal:<frontend-net IP>`를 적용합니다. 시뮬레이터는 같은 origin으로 네임스페이스의 비공개 `18080`에 직접 접속합니다. nginx가 기록한 주소를 시뮬레이터 IP와 대조합니다.

`measure`는 지정한 UE 원본을 읽어 만든 사본과 ZIP member의 SHA-256을 대조합니다. 단계별 `du -sb`의 기준 바이트를 빼고 승인 완료 점유량과 최대 표본을 원본 크기로 나눕니다. 승인 중 샘플 간격은 약 50ms입니다. `restart`는 `dist`만 중지·시작합니다. 미인증 Catalog의 401 → 502 → 401, 프런트엔드 컨테이너 ID와 시작 시각, `authority`와 `releases`의 파일 SHA-256을 대조합니다.

## 정리

시험 직후 `python tools/prepare_prod_server.py down --run-id $id --work $work`를 실행합니다. `stage`가 만든 `docker-ownership.json`은 정리까지 유지합니다. 각 볼륨은 생성 시 기록한 소유 표식·생성 시각·마운트 지점과 사용 및 삭제 직전 값을 대조합니다. 동일 이름의 다른 볼륨이 있으면 중단해 그대로 보존합니다. 시작 전과 정리 후 Docker 리소스 목록을 대조합니다. 빌드 캐시 수치는 `docker system df`에 기록합니다.

회사 파일럿은 [서버 운영 가이드](../../../docs/operations/server.md#번들-설치와-nginx-전환)를 따릅니다. nginx는 기존 80에서 loopback `127.0.0.1:18500`으로 프록시합니다. 서버 운영 계정의 systemd 사용자 서비스 인수에서는 `systemctl --user restart ue-dt-distribution.service` 전후로 공개 Catalog를 조회합니다. nginx의 `MainPID` 유지, 미인증 401 복귀, 인증 다운로드 복구를 기록합니다. 실제 재부팅과 SELinux 정책은 회사 이관에서 확인합니다.

## dt-setup 설치 도구 시험

[번들 제작](../../../docs/operations/server.md#번들-제작)에 따라 서로 다른 서버·CLI 게시본으로 번들 두 개를 만듭니다. 이 시험은 01D와 같은 Rocky 8.4 digest 및 vault 패키지를 사용합니다. 마운트는 컨테이너 안의 새 backing 파일과 루프 장치 하나로 구성하며 외부 포트를 게시하지 않습니다.

```powershell
$id = 'dt-setup-' + [Guid]::NewGuid().ToString('N').Substring(0,12)
$image = "uedt-dt-setup-test:${id}"
docker --context desktop-linux build -f tools/docker/prod-server/dt-setup.Dockerfile --build-arg "RUN_ID=$id" -t $image .
docker --context desktop-linux run --name $id --label "uedt.run=$id" --network none --privileged -d $image sleep infinity
docker --context desktop-linux cp $firstBundle "${id}:/tmp/first.tar.gz"
docker --context desktop-linux cp $nextBundle "${id}:/tmp/next.tar.gz"
docker --context desktop-linux cp tools/docker/prod-server/test-dt-setup.sh "${id}:/tmp/test-dt-setup.sh"
docker --context desktop-linux exec $id sed -i 's/\r$//' /tmp/test-dt-setup.sh
docker --context desktop-linux exec $id bash /tmp/test-dt-setup.sh /tmp/first.tar.gz /tmp/next.tar.gz
```

서명키 복구까지 시험할 때는 `tools/docker/prod-server/test-dt-setup-keys.py`를 같은 컨테이너의 `/tmp`에 복사하고 마지막 인수에 `/tmp/test-dt-setup-keys.py`를 전달합니다. 첫 번들에 세 키 명령이 있어야 합니다. crond 및 systemd 시험 스크립트는 이 인수를 받으면 합성 릴리스·PC를 등록하고 서비스 활성 복원 거부와 정지 후 복원을 확인합니다. 같은 PC 자격으로 복구 전에 게시한 Manifest를 다시 확인합니다.

디스크 경고 시험은 같은 위치에 `test-dt-setup-disk.py`를 복사하고 마지막 인수로 전달합니다. 첫 번들에 `usage --capacity-only`가 있어야 합니다. 루프 XFS를 `fallocate`로 채워 경고·위험 종료 코드와 콘솔을 확인하고, `du -b`와 프로젝트 합계를 대조한 뒤 10만 파일의 조회 시간을 기록합니다.

프로젝트별 버전 보관 정책 시험은 `test-dt-setup-retention-policy.py`를 마지막 인수로 전달합니다. 첫 번들의 `retention-policy`로 두 프로젝트의 상한을 각각 지정하고 `release prune --dry-run`, 설정 백업, `verify`를 확인합니다.

`$firstBundle`과 `$nextBundle`은 각 tar.gz의 절대 경로입니다. 스크립트는 XFS·합성 운영 계정·구 nginx 사이트를 만들고 사전 검사·롤백·공존·교체를 시험합니다. 일반 컨테이너에서는 cron에 등록된 부팅 명령을 합성 운영 계정으로 실행하고, 생성된 root 명령은 `systemctl reload nginx`만 `nginx -s reload`로 연결해 그대로 사용합니다. systemd 사용자 unit과 실제 재부팅은 이관에서 확인합니다.

종료 후 컨테이너와 이미지의 `uedt.run`이 이번 ID인지 확인하고 해당 리소스를 제거합니다. 스크립트의 종료 훅이 이번 루프 장치를 해제합니다. 전후 Docker 리소스 인벤토리를 대조합니다.

사용자 systemd 회귀는 `test-dt-setup-systemd.sh <first.tar.gz> <next.tar.gz> <clean|existing>`로 확인합니다. 같은 Rocky 8.4 이미지에서 `systemd-logind.service` 마스크를 해제하고, PID 1을 `/sbin/init`으로 실행하는 새 컨테이너를 홈 유형별로 하나씩 만듭니다. Docker Desktop에서는 `--network none --cgroupns private --privileged --tmpfs /run --tmpfs /run/lock -e container=docker`를 사용합니다. 양쪽 홈에서 실제 사용자 bus와 linger, 서비스 시작 실패 원복의 파일 인벤토리, 설치, 요청서의 실제 nginx reload, 공존 확인, update와 rollback을 시험합니다.

호환성 회귀 시험에서 이전 도구의 부트스트랩을 재현할 때는 해당 릴리스의 승인 번들과 시험할 후보 번들을 같은 컨테이너에 복사합니다. 배포 운영 절차는 현재 반영 가이드를 사용합니다. `test-update-site.py`를 `/tmp`에 함께 복사하고, 같은 후보와 함께 받은 [회사 반영 가이드](../../../docs/operations/company-update-guide.md)의 첫 반영 부트스트랩을 그대로 `/tmp/site-bootstrap.sh`에 저장하면 마지막 재개에 실제 부트스트랩을 사용합니다. 컨테이너에서 아래와 같이 실행하세요. 기준 서버 설치와 nginx 적용은 기존 systemd 시험이 담당합니다. 이후 비root 운영 계정과 합성 런처 2개·등록 PC 1개를 사용합니다.

```bash
LANG=C.utf8 UE_DT_SITE_REHEARSAL=/tmp/test-update-site.py bash /tmp/test-dt-setup-systemd.sh /tmp/first.tar.gz /tmp/next.tar.gz existing
```

정상 결과는 1~9단계의 실패와 재개, 기준판 → 후보판 → 기준판, 두 OS 승격, 키 암호 불일치 후 백업 검증, 중복 접수 없음입니다. 후보가 선택된 직후의 강제 중단은 테스트 프로세스에서만 주입합니다. 실패 시 컨테이너를 보존하고 비root 계정의 `uedt-update-logs/release-<후보 버전>`을 확인하세요.

별도 새 컨테이너에서 같은 명령에 `UE_DT_SITE_REHEARSAL_CLEAN=1`을 추가하면 실패 주입 없이 가이드의 한 줄로 9단계를 한 번에 실행하고, 결과의 원복 명령까지 확인합니다.

`/tmp`가 실행 금지인 서버를 재현하려면 컨테이너 시작 시 `--tmpfs /tmp:rw,noexec,nosuid,nodev,mode=1777`을 지정하고 시험에 `UE_DT_SITE_REHEARSAL_NOEXEC=1`을 추가합니다. 입력은 `docker cp`로 컨테이너의 `/var/tmp/site-input`에 넣은 뒤 컨테이너 내부에서 `cp /var/tmp/site-input/* /tmp/`로 옮깁니다. 이 모드는 마운트 옵션을 실제 확인한 뒤 새 반영, 재개, 완료 상태 조회 및 원복을 시험합니다.

## 서버 한눈에 보기 검증

게시한 Linux x64 서버 실행 파일을 Rocky 8.4 시험 컨테이너에 복사합니다. `dt-setup.Dockerfile` 이미지의 `uedt-fixture` 계정과 비어 있는 ext4 또는 XFS `/dt` 볼륨을 사용합니다. 아래 명령은 시험 컨테이너 안에서 실행합니다.

```bash
python3 tools/docker/prod-server/test-server-overview.py /tmp/server/UeDtLauncher.DistributionServer 100000
```

스크립트가 비root 계정으로 CLI와 콘솔을 실행하고, 기존 조회 명령과 값이 일치하는지 검사합니다. 통과하면 PASS와 준비 1회·측정 3회의 시간을 표시합니다. 실패하면 해당 assertion과 서버 오류를 먼저 확인하세요.

별도 저장소 마운트와 bind 별칭을 검사하려면 시험 컨테이너에만 마운트 권한을 주고 `/mnt/overview-store`에 별도 빈 볼륨을 연결합니다. 위 명령의 마지막에 `--mount-cases`를 붙입니다.
