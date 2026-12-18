<a id="linux-pc에서-dt-launcher-사용"></a>

# Linux 런처 클라이언트에서 DT Launcher 사용

이 안내는 Linux x86-64에 portable 런처를 설치하고 운영하는 담당자용입니다. 필요한 환경은 glibc 2.28 이상, Python 3, `readelf`, 실행 가능한 로컬 디스크입니다. [RPM과 Agent](managed.md)는 관리자 안내를 사용합니다.

| 준비할 값 | 확인 방법 |
|---|---|
| 실행 계정과 홈 | `id -un`, `printf '%s\n' "$HOME"`. 다른 계정이면 `su - uedt-client`에서 예시 이름을 실제 계정으로 바꿉니다. |
| 승인 설치 파일과 프로필 | 배포 담당자가 준 `launcher-linux-x64.zip`, 대응 SHA-256, `company-enrollment.json`, 최초 등록 PC 이름 |
| 설치·설정 경로 | 아래 예시의 홈 경로를 사용하거나 기존 경로를 운영자에게 확인합니다. `findmnt --target`과 `df -h`로 상위 경로의 마운트·여유 공간을 확인합니다. |
| 기존 런처와 짧은 명령 | `command -v uedt-linux`, `uedt-linux status`. **등록된 런처가 여러 개 있습니다**가 표시될 때 `uedt-linux setup`으로 대상을 선택합니다. |

## 설치와 실행

**Linux 런처 클라이언트 · 실제 실행 계정**에서 아래 순서로 진행합니다.

1. 승인된 회사 자산과 등록 프로필을 같은 담당자에게 받습니다. 전달받은 해시로 외부 ZIP을 `sha256sum`으로 확인합니다.
2. [회사 반영 가이드](../operations/company-update-guide.md) 4장의 1/8~4/8을 따라 공개 등록 요청을 만듭니다. 운영자에게 **21 PC 이름 확인**으로 조회한 미사용 이름을 받으세요. 설치 중 이 장비의 PC 이름과 설치 상위 폴더를 입력합니다. 폴더 입력에서 Enter를 누르면 `~/uedt-launchers`를 씁니다. 호스트·계정·폴더를 대조하고 `y`를 입력합니다. 설치기는 승인 ZIP을 검증하고 PC 이름의 하위 폴더, 공개 등록 요청과 `~/bin/uedt-linux`를 준비합니다. 중단됐다면 같은 계정에서 같은 ZIP·이름·폴더로 실행합니다.
3. 표시된 `.enroll.json`만 Linux 패키징 배포 서버 운영자에게 전달합니다. 개인키와 세션 파일은 이 PC에 둡니다.
4. 운영자의 승인 통보를 받고 설치 안내에서 지정한 계정과 설정으로 등록을 완료합니다. 설치할 때 PATH를 추가했다면 같은 계정으로 다시 로그인합니다. 짧은 이름을 찾는 방법은 [명령 경로](../../packaging/company-rollout.md#선택-도움말과-명령-경로)를 확인하세요.

```bash
# [Linux 런처 클라이언트] 실제 등록 계정
uedt-linux enroll-finish
```

`등록 완료 · 온라인 점검 통과`가 표시되면 설치할 위치를 확인합니다. 가동계는 필요한 경우 [설치 위치](#설치-위치-변경)를 먼저 지정하고 `uedt-linux run --no-launch`와 `uedt-linux location show`로 마칩니다. 앱 실행을 승인받은 환경에서는 아래 명령을 사용합니다.

```bash
uedt-linux run
```

`run`은 필요한 앱을 설치·업데이트한 다음 실행까지 진행합니다. 앱 파일만 준비하려면 `uedt-linux run --no-launch`를 실행하세요. 파일 전송 뒤에는 검증과 적용 단계가 이어집니다.

프로그램을 실행하기 전에 운영자가 권장판을 지정하고 PC에 해당 트랙을 부여했는지 확인합니다. [권한과 연결 문제](../troubleshooting.md)

설치·등록·실행에는 같은 데이터 경로를 사용합니다. 절대 경로인 `XDG_DATA_HOME`을 지정하면 그 값을 사용하고, 비어 있거나 상대 경로이면 `$HOME/.local/share`를 사용합니다. PC 키는 그 아래 `UE-DT Launcher/credentials`에 저장합니다. 다른 폴더에서 명령을 실행해도 같은 키를 사용하려면 등록할 때와 같은 계정 및 데이터 경로로 실행하세요.

portable 서명키를 쓰는 선택한 등록의 키가 있고 그 상위 데이터 폴더에 공유 쓰기가 허용되면, 경로와 변경 전후 권한이 표시됩니다. 터미널에서 `y`를 한 번 입력하면 그룹·기타 쓰기만 제거하고 기존 키로 계속합니다. 비대화형 실행이 중단되거나 런처 자체가 공유 쓰기 폴더 아래에 있어 중단되면, 표시된 `chmod go-w` 명령을 같은 계정으로 확인하고 실행한 뒤 다시 시도하세요.

- **정상 결과** — `등록 완료 · 온라인 점검 통과` 뒤 실행 요청이 앱의 첫 시작까지 이어집니다.
- **안 되면** — 등록이 끝나지 않으면 같은 계정·설정과 승인 상태를 확인합니다. 앱 실행만 실패하면 [권한과 연결 문제](../troubleshooting.md)를 확인합니다.

### 짧은 명령 설치와 PATH

승인 설치 도구가 명령을 준비하지 못한 경우 실제 기본 런처와 등록 설정 경로를 아래 값에 넣습니다. 등록 대기 중에는 최초 설치 때 지정한 예정 설정 경로를 사용합니다.

```bash
launcher="$HOME/uedt-launcher/UeDtLauncher"
config="$HOME/uedt/pc/launcher.config.json"
"$launcher" install-cli --launcher "$launcher" --config "$config"
export PATH="$HOME/bin:$PATH"
command -v uedt-linux
```

`path`를 입력해 PATH 추가에 동의했다면 같은 계정으로 다시 로그인합니다. 나중에 직접 추가하려면 터미널이 읽는 계정 시작 파일에 위 `export` 줄을 한 번 넣습니다. 현재 셸에서는 `"$HOME/bin/uedt-linux" help`처럼 실행할 수 있습니다.

- **정상 결과** — `command -v uedt-linux`가 해당 계정의 `$HOME/bin/uedt-linux`를 표시합니다.
- **안 되면** — 기존 기본 런처에 `install-cli`가 없으면 [런처 최초 갱신](#런처-업데이트)을 사용합니다. 명령이 검색되지 않으면 현재 셸의 `PATH`를 확인합니다.

### 등록 거절 뒤 재시도

승인 대기라면 같은 요청으로 `uedt-linux enroll-finish`를 다시 실행합니다. 운영자가 이름 충돌 등으로 요청을 거절했다면 **해당 요청에 대한 서명된 거절 결과**와 새 PC 이름을 받습니다. 실행 전에 두 값을 확인합니다. `uedt-linux enroll-retry --name` 뒤에 새 이름을, `--rejection` 뒤에 받은 거절 문구 전체를 작은따옴표로 묶어 전달합니다. 초기화 화면에 `y`를 입력하라는 문구가 보여도 짧은 명령이 자동으로 응답합니다. 터미널에 따로 입력할 필요 없이 출력된 새 공개 파일을 보내고 승인 뒤 `uedt-linux enroll-finish`를 실행합니다.

- **정상 결과** — 새 이름의 공개 요청 파일이 생성되고 운영자의 승인 이후 등록을 마칠 수 있습니다.
- **안 되면** — 이미 승인했거나 거절 결과가 다른 요청이면 기존 요청을 유지하고 운영자에게 확인합니다.

## 허용 배포와 설치 상태 조회

```bash
uedt-linux status
uedt-linux disk status
uedt-linux location show
```

`status`는 기본·활성 런처와 온라인 점검 결과를 표시합니다. 기본 런처로 처음 받은 새 버전이 검증을 마치고 대기 중이면 새 버전이 준비됐다는 안내를 표시합니다. 이 조회에서 새 런처를 시작하지 않습니다. `disk status`는 설치된 앱의 확인된 경로와 용량을 표시합니다. 트랙별 허용 목록이 필요하면 현재 설정으로 `UeDtLauncher list --config`를 사용합니다.

- **정상 결과** — `status`에 기본·활성 런처와 온라인 결과가 나옵니다. 진단 보고서가 저장되면 끝에 `저장한 파일 <경로>`가 표시됩니다. `disk status`는 설치 경로와 용량을 조회하고 `합계 <용량>`을 표시합니다.
- **안 되면** — 권장판이 미지정이거나 결과가 비어 있으면 서버 운영자에게 승인된 트랙과 권장판을 확인합니다.

## 설치 위치 변경

같은 실행 계정에서 앱과 스트리밍 서비스를 먼저 정상 종료합니다. 새 설치 경로는 로컬 디스크의 접근 가능한 폴더로 준비합니다.

```bash
destination="$HOME/uedt/apps-new"
mkdir -p -- "$destination"
uedt-linux location show
uedt-linux location set "$destination" --layout short
```

`short`는 트랙별 짧은 경로이고 신규 portable의 기본입니다. `versioned`는 버전을 경로에 포함하고 `simple`은 스트리밍 스크립트가 가리킬 고정 경로입니다. 설치한 앱을 옮기려면 승인된 새 경로로 `uedt-linux location set "$destination" --move-installed`를 실행합니다. 같은 배포를 새 위치에서 확인한 뒤 전환하고 원래 파일과 데이터는 보존합니다.

- **정상 결과** — `uedt-linux location show`에 새 경로가 표시됩니다. 실행 스크립트와 원래 파일의 보존 여부를 확인합니다.
- **안 되면** — 표시된 복구 기록을 보존하고 같은 대상과 설정으로 재시도합니다.

### 단순 폴더를 직전 버전으로 원복

앱과 스트리밍을 정상 종료합니다. 등록한 실행 계정에서 `uedt-linux status` 또는 기본 런처의 `--active-launcher-path --config <설정>`으로 실제 활성 런처를 확인합니다. 등록 설정과 같은 절대 경로를 아래 예시에 넣습니다.

```bash
active='/srv/demo/launcher/UeDtLauncher'
config='/srv/demo/launcher/launcher.config.json'
"$active" rollback --list --config "$config"
```

목록의 `previous`가 원하는 버전이고 이 PC에 해당 배포 권한이 있는지 확인합니다. 별도 파일 목록이 나오면 보존 위치를 검토하고 계속할 경우에만 `y`를 입력합니다.

```bash
"$active" rollback --backup previous --config "$config"
```

- **정상 결과** — 실행 전에 `"$active" status --config "$config"`에서 현재 설치 버전이 계획한 복원 버전과 일치하는지 확인합니다. 설치 경로는 `"$active" install-location show --config "$config"`로 확인합니다. 별도 파일이 있었다면 출력된 보존 경로를 기록합니다.
- **안 되면** — 앱이 실행 중이면 정상 종료합니다. 원복이 중단되었거나 목록에서 교체 기록 오류가 나오거나 결과를 확인할 수 없으면 폴더와 교체 기록을 그대로 보존하고 재시도를 멈춥니다. 원복을 반복하면 직전 결과가 뒤집힐 수 있으므로 현재 설치와 복원 대상 버전을 확인한 뒤 필요한 경우에만 새 원복을 결정합니다. 같은 설정의 다음 설치는 교체 기록을 먼저 처리한 뒤 선택한 배포를 적용할 수 있으므로, 설치 전에 목표 버전을 확인합니다.

### 수동 배포 폴더를 런처 관리로 전환

실행 중인 앱과 스트리밍을 종료합니다. 폴더 밖에서 실제 경로로 계획을 확인합니다.

```bash
destination='/srv/demo/app'
uedt-linux adopt "$destination" --layout simple --confirm-stopped
```

사용자 파일이 있으면 표시된 경로를 검토하고 수동으로 별도 위치에 보관합니다. 대상이 비어 있고 프로세스 중단을 확인한 뒤 같은 명령에 `--apply`를 추가합니다.

- **정상 결과** — `OK`에 표시된 설치 경로와 버전이 계획과 일치합니다.
- **안 되면** — `FAIL`이나 `RECOVERED`가 나오면 작업 저널과 원래 설정을 보존한 뒤 `uedt-linux location show`에서 현재 경로를 확인합니다.

## 짧은 명령 도움말

`uedt-linux -help`에서 자주 쓰는 `update`, `status`, `run`과 전체 목록을 봅니다. `help`, `--help`, `-help`, `-h`, `-?`를 사용할 수 있습니다. `uedt-linux help update`와 `uedt-linux update --help`는 같은 도움말을 표시합니다. `uedt-linux help disk status`처럼 하위 명령도 지정할 수 있습니다. `uedt-linux run --` 뒤의 인수는 런처에 전달됩니다.

## 런처 업데이트

1. 회사 가이드 1장이 끝나면 업데이트할 장비에 기존 등록 계정으로 접속합니다. `hostname`과 `id -un`으로 장비와 계정을 확인합니다.
2. 1.2.5 이하 도구는 `uedt-linux status`로 기본 런처와 등록 설정 경로를 먼저 확인합니다. 대상이 다르거나 여러 등록 중 선택하라는 안내가 나오면 `uedt-linux setup`에서 지정하고 `uedt-linux status`로 두 경로를 다시 확인합니다.
3. `uedt-linux update`를 실행합니다. 1.3.0 이상 도구를 대화형으로 실행할 때 등록이 하나 표시되면 두 경로를 대조하고 `y`를 입력합니다. 여러 개가 표시되면 이번 갱신 대상을 고릅니다.

갱신 중 PATH 추가에 동의했다면 다음 명령 전에 같은 계정으로 다시 로그인합니다. 현재 셸에서 명령을 찾지 못하면 [가이드 9장 명령 경로](../../packaging/company-rollout.md#선택-도움말과-명령-경로)를 확인합니다.

- **1.2.5 이하 도구로 첫 갱신** · 마지막 `OK` 줄을 확인한 뒤 `uedt-linux status`에서 대상 경로, 활성 버전과 온라인 상태를 확인합니다.
- **1.3.0 이상 도구의 대화형 터미널** · **업데이트한 런처**와 **기본 런처**를 각각 확인합니다. 기존 기본값은 유지됩니다. 기본 등록을 바꾸려면 `uedt-linux setup`을 사용합니다.

기본 등록을 저장한 적이 없는 장비도 자동 탐색에서 찾은 등록을 선택할 수 있습니다. 첫 갱신 뒤 해당 등록이 기본값으로 저장될 수 있습니다. 저장이 보류되면 `uedt-linux status`로 확인하고 필요하면 `uedt-linux setup`으로 저장합니다. 자동 탐색이 실패하면 `uedt-linux setup --launcher <실행 파일> --config <설정 파일>`에 두 절대 경로를 지정합니다.

서버에서 승인받은 등록이 아직 없으면 [설치와 실행](#설치와-실행)부터 진행합니다. 갱신이 중단됐다면 작업 종료 뒤 같은 계정에서 명령을 다시 실행하고 대상을 대조합니다.

무인 실행에서는 이 장비의 등록 계정으로 두 절대 경로를 지정합니다. 다음은 `demo-linux-user` 계정의 예시입니다.

```bash
uedt-linux update --launcher /home/demo-linux-user/uedt-launcher/UeDtLauncher \
  --config /home/demo-linux-user/uedt-launcher/launcher.config.json
```

<picture>
  <source media="(max-width: 560px) and (prefers-color-scheme: dark)" srcset="../diagrams/launcher-update-phone-dark.png">
  <source media="(max-width: 560px)" srcset="../diagrams/launcher-update-phone.png">
  <source media="(prefers-color-scheme: dark)" srcset="../diagrams/launcher-update-dark.png">
  <img width="900" src="../diagrams/launcher-update-light.png" alt="새 런처는 별도 슬롯에서 시작 확인을 거쳐 활성화되고 실패하면 직전 정상판으로 돌아갑니다.">
</picture>

- **정상 결과** — 마지막 줄에 `OK active=… doctor=ok`가 표시되며 로그가 있으면 `log=…`가 붙습니다. `uedt-linux status`에서 승인된 활성 버전과 온라인 결과를 다시 확인할 수 있습니다.
- **안 되면** — 업데이트 폴더 권한 경고 뒤 활성 런처 확인이 실패하면 [회사 반영 가이드 3장](../operations/company-update-guide.md#linux와-windows-런처-확인)의 권한 복구 절차를 사용합니다. `staging`이 그룹 쓰기 가능 모드 `0775`인지 확인하고, 표시된 경로가 같은 설치에 속할 때만 `y`로 승인합니다. 다른 오류는 직전 정상 슬롯과 연결·디스크·경로를 확인하세요.

## 제거와 로그 정리

실행 중인 앱과 런처를 정상 종료합니다. 다음 명령은 지울 경로와 남길 항목만 표시합니다.

```bash
uedt-linux uninstall --plan
```

같은 실행 계정에서 `uedt-linux uninstall`을 실행하고 계획을 확인한 뒤 **제거**를 입력합니다. 3D 앱과 지원·진단 로그는 기본으로 남습니다. 함께 지우려면 `--remove-apps`와 `--remove-support-logs`를 각각 계획과 적용에 추가합니다.

도구가 만든 것으로 확인할 수 없는 파일은 보존합니다. 마지막 등록을 제거하면 원본이 확인된 짧은 명령과 자체 설정도 정리합니다. 다른 등록과 서버의 PC 등록 정책은 유지됩니다.

제거 계획에서 인증키 저장 위치가 등록할 때와 다르다고 표시되면, 등록 당시의 `XDG_DATA_HOME` 환경에서 계획을 다시 확인하세요. 두 위치의 키는 보존됩니다.

`uedt-linux log clean`은 오래된 회전 로그와 crash 로그를 확인 후 정리합니다. 등록·설정 파일, 최근 로그와 사용 중인 로그는 보존합니다. [전체 명령과 옵션](../reference/cli.md#uedt-linux)

- **정상 결과** — 계획에서 승인한 파일만 제거하며 기본으로 남는 앱, 지원 로그와 서버 등록을 확인할 수 있습니다.
- **안 되면** — 남은 경로와 오류 사유를 기록하고 같은 실행 계정으로 제거 계획을 다시 확인합니다.

### 새 등록으로 교체

앱을 종료하고 기존 설정, 세션, 키와 사용자 데이터를 보존합니다. 운영자에게 사용 중이거나 폐기된 적이 없는 새 PC 이름을 받습니다. 새 등록은 기존과 다른 런처·설정·세션 경로를 지정하고 [설치와 실행](#설치와-실행)의 요청부터 진행합니다.

- **정상 결과** — 새 등록으로 온라인 목록과 앱 실행을 확인한 뒤 이전·새 등록 ID를 운영자에게 전달합니다.
- **안 되면** — 기존 설정과 키를 유지합니다. 변경된 경로와 등록 이름, 지원 정보를 운영자와 대조합니다.
