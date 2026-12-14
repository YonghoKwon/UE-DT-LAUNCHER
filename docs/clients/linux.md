# Linux 사용자 소유 런처

> **이 PC에 맞게 바꿀 값**
>
> 승인 Release의 `launcher-linux-x64.zip`과 `launcher-linux-x64.zip.sha256`, 사용자 실행 폴더, PC 설정과 등록 프로필의 절대 경로를 준비합니다. ZIP에는 `launcher-linux-x64.tar.gz`와 설치기가 들어 있습니다. ZIP의 외부 해시와 내부 `launcher-linux-x64.tar.gz.sha256`를 확인한 뒤 내부 tar.gz를 설치기에 전달합니다. 아래 예시의 홈 경로는 사용자에게 쓰기·실행이 허용된 로컬 디스크 경로로 바꿀 수 있습니다.

로그인할 계정의 터미널에서 `id -un`, `pwd`, `printf '%s\n' "$HOME"`, `command -v UeDtLauncher`로 사용자와 현재 런처 위치를 확인합니다. 선택한 설치 위치 또는 기존 상위 경로는 `findmnt --target <경로>`와 `df -h <경로>`로 마운트와 여유 공간을 확인합니다.

아래 값은 로그인한 같은 터미널에서 먼저 준비합니다. 런처 설치는 보통 2~5분이며, DT 앱은 파일 수와 전송량에 따라 더 오래 걸립니다. 진행률과 로그가 갱신되는 동안 기다립니다.

```bash
archive=./launcher-linux-x64.tar.gz
installer=./install-linux-portable.py
install_dir="$HOME/uedt/launcher"
launcher="$install_dir/UeDtLauncher"
config="$HOME/uedt/pc/launcher.config.json"
profile="$install_dir/company-enrollment.json"
destination="$HOME/uedt/apps-new"
runner="$(pwd)/run-linux-portable.sh"
_uedt_error_python="$(pwd)/operator_error.py"
{ if [[ -r ./operator-error.sh ]]; then
    if source ./operator-error.sh; then
      uedt() { sh "$runner" "$launcher" "$@"; }
    else
      (exit $?)
    fi
  else
    share=$(mktemp -- /tmp/uedt-missing.XXXXXXXX.share.log 2>/dev/null) || share=-
    if [[ $share != - ]]; then printf '%s\n' '원인: 도우미 파일 없음' >"$share"; fi
    printf '%s\n' '===== 오류 =====' '단계: linux-values   종료 코드: 127' '원인: 도우미 파일 없음' "로그: $share" "경로: $(pwd)/operator-error.sh" '===== 끝 =====' >&2
    (exit 127)
  fi; } && :
```

실행 스크립트는 런처가 시작되기 전에 `TMPDIR`를 확인합니다. 링크를 따라간 실제 경로가 쓰기 가능한 슬롯 밖 디렉터리면 해당 절대 경로를 전달합니다. 값이 비었거나 활성·대기·시작 확인 슬롯 안이면 `/tmp`의 실제 경로를 사용합니다. 입력한 폴더를 사용할 수 없다는 안내가 나오면 쓰기 가능한 경로를 지정하세요. 스크립트와 Python 3 설치기는 같은 폴더에 둡니다.

## 설치와 실행

**Linux 사용자 / x86-64 PC 터미널**. 새 PC는 배포본과 함께 제공되는 반영 가이드 4장의 설치 및 등록 명령을 사용하세요. 공개 요청을 운영자에게 전달하고 승인 뒤 같은 명령을 실행하면 기존 세션으로 등록을 완료하고 온라인 점검을 합니다. SSH 재접속 후에도 처음 입력한 경로와 PC 이름을 사용합니다.

수동 설치에서는 승인된 외부 해시와 대조한 `launcher-linux-x64.zip`을 풀어 `launcher-linux-x64.tar.gz`, `launcher-linux-x64.tar.gz.sha256`, `install-linux-portable.py`, `run-linux-portable.sh`, `operator-error.sh`, `operator_error.py`를 같은 폴더에 준비합니다. 설치기는 Python 3, glibc 2.28 이상과 ELF 검사용 `readelf`를 요구합니다. `--install-dir`을 생략하면 홈의 `$HOME/uedt-launcher`에 설치합니다. 등록 사용자가 설치 위치를 소유하고 쓸 수 있는지 확인하세요.

신규 등록은 서버에서 받은 `company-enrollment.json`을 실행 파일 옆에 둡니다. 새 PC나 새 설정으로 다시 등록하는 경우에는 [PC 등록](../enrollment.md#완전히-새로-등록하는-경우)의 이름과 요청 절차를 사용합니다. 상단 값 블록을 실행한 동일 Bash에서 다음 한 줄로 승인 해시를 입력합니다.

```bash
{ read -r -p '승인된 내부 tar.gz의 SHA-256: ' sha || { rc=$?; uedt_error install "$rc" - '입력이 끝났습니다.'; (exit "$rc"); }; } && :
```

```bash
uedt_python install "$installer" --archive "$archive" --sha256 "$sha" \
  --install-dir "$install_dir" --config "$config" --enrollment-profile "$profile" && :
```

스크립트는 승인된 해시, 아카이브 구조·ELF·기동과 지정 설정을 확인하고 런처를 준비합니다. 등록 전이면 표시된 `enroll prepare`와 `enroll finish`를 순서대로 사용하세요. [PC 등록](../enrollment.md#portable-등록)에서 실제 적용·완료 순서를 설명합니다. 이미 등록된 PC는 기존 설정을 지정하고 등록 프로필 인수를 생략할 수 있습니다. 쓰기 권한 문제는 사용자 전용 경로에서 해결하세요. 옵션 `--fix-permissions`는 지원 범위 내에서 설치 폴더 권한을 줄이고, `--allow-shared-dir`는 승인된 공유 폴더를 유지하는 별도 선택입니다. 해시·의존성·소유권 검사가 실패하면 같은 입력을 덮어쓰기 전에 원인을 확인합니다.

```bash
uedt run --config "$config" && :
```

`✅ 런처 준비` 또는 `❌ 설치 실패`를 실행 결과와 로그 경로로 기록합니다. 서명된 Catalog와 권장 버전을 조회한 뒤 설치를 준비하고 프로그램을 실행합니다. 설치까지만 확인하려면 `--no-launch`를 추가합니다. CLI 진행에 파일 수·바이트, 검증 준비·적용, 429 대기가 표시됩니다. 429의 남은 시간은 마지막 이벤트 기준입니다. 계속된 429, 권장 버전 미지정, 실행 권한 오류는 [문제 해결](../troubleshooting.md)을 참고하세요.

## 허용 배포와 설치 상태 조회

**Linux 사용자 / 등록한 PC의 터미널**에서 실행합니다. Portable은 등록에 사용한 설정, 관리형은 관리자가 배포한 선택 전용 화면 설정을 지정합니다.

```bash
pwd
command -v UeDtLauncher || true
ls -l -- "$launcher" "$config"
uedt list --config "$config"
uedt status --config "$config"
uedt status --config "$config" --format json
```

`list`는 이 OS에서 받을 수 있는 프로그램을 트랙별로 표시합니다. `status`는 설정 파일의 프로젝트·환경·채널 및 버전 정책을 사용합니다. 권장 버전과 정확한 설치 확인 대상을 구분하고, 가능한 경우 같은 트랙의 이전 설치 기록도 표시합니다. **권장 버전 미지정**이면 목록과 관리자 승인 상태를 확인하세요. **확인하지 못했습니다**가 나오면 연결·권한 또는 설정을 점검합니다. 두 명령은 조회만 수행합니다. 파일 설치나 실행은 상태 출력의 다음 명령을 직접 입력할 때 시작됩니다. [반환 형식과 종료 코드](../reference/cli.md#클라이언트-조회)

## 설치 위치 변경

**Linux portable 사용자 / 실행하는 서버의 터미널**에서 기존 런처 설정과 쓰기 가능한 로컬 설치 폴더를 지정합니다.

```bash
pwd
command -v UeDtLauncher || true
ls -l -- "$launcher" "$config"
mkdir -p -- "$destination"
uedt install-location show --config "$config"
uedt install-location set "$destination" --config "$config" --layout versioned
```

신규 portable 등록 기본은 **짧은 폴더**입니다. `install-location set "$destination" --config "$config" --layout short`로 지정할 수 있습니다. 기존 설치는 기존 위치를 사용합니다. 다른 트랙의 빈 예약이나 실제 설치와 겹치면 표시된 트랙과 보호 경로를 확인해 독립된 위치를 선택합니다. 첫 설치 전에는 경로 길이·쓰기·여유 공간 검사를 통과하면 기본 위치를 저장합니다. `show`는 기본 경로와 설정에 있는 정확한 버전의 경로 또는 트랙별 위치 변경을 보여 줍니다. 배포 서버 등록 설정에서 버전별 경로를 명시하려면 `--layout versioned`를 사용하세요. 설정에 심볼릭 링크를 사용한다면 `show`와 `set`에도 `run`에서 쓰는 것과 같은 `--config` 경로를 지정하세요. 상대 경로가 같은 위치로 해석됩니다.

이미 설치됐다면 프로그램을 정상 종료하고, 진행 중이거나 복구가 필요한 작업을 먼저 정리합니다. 같은 설정에서 옮길 배포가 선택됐는지 확인한 뒤 다음 명령을 사용하세요.

```bash
uedt install-location set "$destination" --config "$config" --move-installed
uedt install-location show --config "$config"
```

현재 사용 권한이 있는 서명 배포를 새 위치에 재설치해 검증한 뒤 전환합니다. 기존 설치 파일과 사용자 데이터는 보관합니다. 전환 전에 중단되면 기존 위치를 사용할 수 있습니다. 동일한 설정·배포·대상 폴더로 같은 명령을 다시 실행하면 확인된 준비 기록을 재사용합니다. 관리형 경로는 업데이트 서비스에서 관리합니다.

### 단순 폴더 설치

**등록한 Linux portable 사용자 / 실행하는 서버의 터미널**에서 위 절차의 실제 런처 경로와 설정을 확인하고 비어 있는 로컬 폴더를 지정합니다. Windows와 Linux의 설정은 플랫폼별로 저장합니다.

```bash
ls -l -- "$launcher" "$config"
mkdir -p -- "$destination"
uedt install-location set "$destination" --layout simple --config "$config"
uedt install-location show --config "$config"
```

같은 Bash에서 아래 설치 명령만 실행합니다. 별도 파일 목록과 승인 질문은 터미널에 표시됩니다. 보관할 파일을 확인하고 계속할 때만 `y`를 입력합니다.

```bash
uedt run --config "$config" --no-launch
```

파일을 옆 준비 폴더에서 검증한 뒤 선택 폴더로 전환합니다. 출력된 별도 파일 목록은 대화형 터미널에서 확인합니다. 실행 중에는 교체가 차단됩니다. 중단된 교체는 다음 설치에서 먼저 복구합니다. 승인된 이전 배포를 `rollback --list`로 확인합니다. 직전 배포를 복원하려면 아래 한 줄만 실행합니다. 별도 파일이 표시되면 목록을 확인하고 승인합니다.

```bash
uedt rollback --backup previous --config "$config"
```

이후 `install-location show`와 실제 실행 대상 버전을 확인하세요.

### 수동 배포 폴더를 런처 관리로 전환

배포 서버에 등록한 Linux portable 런처의 실행 계정으로 진행합니다. 앱과 스트리밍을 정상 종료하세요. 터미널의 작업 폴더는 전환 대상 밖에 둡니다.

```bash
destination='/srv/demo/app'
uedt install-location adopt "$destination" --config "$config" --layout simple --confirm-stopped
```

`simple`은 스트리밍 스크립트가 쓰는 고정 경로에 설치합니다. 무인 서비스에는 `versioned`를 선택하고 스크립트나 서비스에서 최종 설치 경로를 확인하세요. `versioned`는 대상 아래에 프로젝트·환경·채널·버전·플랫폼 경로를 만듭니다. 대상의 상위 폴더는 미리 준비하고 실행 계정에 쓰기 권한을 부여하세요.

수동 파일이 있으면 표시된 `mv` 한 줄로 원래 폴더를 별도 이름에 보관하세요. 경로만 표시되면 링크·마운트·보호 경로나 작업 잔여물을 확인해 직접 보관하세요. 현재 관리 설치가 표시되면 `doctor --verify-install`로 점검합니다.

```bash
uedt install-location adopt "$destination" --config "$config" --layout simple --confirm-stopped --apply
```

`--confirm-stopped`는 호스트에서 스트리밍 서비스나 실행 스크립트가 종료된 것을 운영자가 확인했다는 뜻입니다. 런처는 실행 계정이 읽을 수 있는 프로세스를 점검하며, 앱이 보이면 이 옵션을 붙여도 보류합니다. 숨겨진 프로세스와 다른 PID 네임스페이스의 실행 여부는 호스트에서 확인하세요.

런처는 대상이 비어 있는지 다시 확인하고, 설정 교체 전후에 설치 경로와 서버가 서명한 배포의 전체 파일을 대조합니다. 교체 후 검증에 실패하면 원래 설정으로 되돌리고 `FAIL`을 출력합니다. 되돌림도 실패하면 표시된 작업 파일을 보존하고 설정을 확인하세요. `OK`에는 설치 경로, 버전, 보존된 작업 폴더가 표시됩니다. 설치가 중단되면 대상과 그 옆에 표시된 작업 경로를 살펴보고 대상이 비어 있을 때 같은 명령을 다시 실행합니다.

설정 교체 뒤 검증을 마치기 전에 런처가 종료되면, 다음에 같은 설정을 읽는 명령에서 원래 설정을 복구합니다. `RECOVERED`와 함께 표시되는 로그 경로에서 복구 기록을 확인하세요. 설정을 다른 작업이 변경해 자동 복구를 완료할 수 없으면 보호된 전환 기록과 원래 설정을 보관하고 경로를 표시합니다.

같은 계정의 조회는 공유 잠금으로 함께 진행할 수 있습니다. 다른 작업이 설정 전환 또는 복구 중이면 조회는 최대 10초 동안 다시 시도합니다. 대기 시간 초과가 표시되면 그 작업이 끝난 뒤 다시 조회하세요.

완료된 전환 저널을 다른 계정에서 읽을 수 없으면 전환한 등록 계정으로 점검하세요. 정리 직전 같은 계정의 다른 작업이 폴더 이름을 교체하면 마지막 확인과 정리 사이에 드물게 실패할 수 있습니다. 전환 저널을 보관하고, 설치 문제가 계속되면 사용자 파일을 보관한 뒤 해당 설치 폴더를 직접 지우고 다시 설치하세요.

```bash
uedt install-location show --config "$config"
uedt doctor --verify-install --config "$config"
```

`doctor --verify-install`은 서버에 연결해 해당 트랙의 실제 설치 버전과 서명, 설치 표식, 파일을 검사합니다. `FAIL`이면 표시된 버전과 문제 파일을 확인하세요. 스트리밍 스크립트가 `show`의 설치 경로를 사용하는지 확인하고 앱을 실행합니다.

## 명령 도움말과 오류 확인

**Linux 사용자 / 터미널**에서 짧은 명령을 설치한 뒤 `uedt-linux --help`로 전체
목록을 확인합니다. `uedt-linux help update`와 `uedt-linux update --help`는
같은 갱신 도움말을 표시합니다. `help`, `--help`, `-help`, `-h`, `-?`는
도움말을 출력하고 코드 0으로 종료합니다. `run --` 뒤의 인수는 그대로
런처에 전달합니다. 알 수 없는 명령이나 빠진 하위 명령은 터미널에 한국어로
안내하고 코드 2로 종료합니다.

로그인한 런처 사용자로 활성 실행 파일의 `log clean --config <설정 경로>`를 실행합니다. 폴더, 파일 수와 용량을 확인한 뒤 `y`를 입력합니다. 정리 대상은 기본 로그 폴더 바로 아래의 런처 회전 로그와 crash 파일입니다. 설정과 등록 프로필이 가리키는 파일, 사용 중인 로그, 최근 20개 및 하위 폴더의 기록은 보존합니다. 설정을 읽을 수 없거나 보호 위치와 겹치면 보존 이유가 표시됩니다.

승인 portable ZIP의 `uedt-clean-logs`도 같은 명령을 실행합니다. 첫 인수는 활성 런처의 절대 경로입니다. 실패하면 오류 묶음을 복사해 전달하세요.

**Linux 사용자 / 터미널**에서 설치된 런처 경로로 명령과 옵션을 확인합니다.

```bash
uedt --help && :
uedt run --help && :
uedt doctor --help && :
uedt doctor --config "$config" --format text && :
```

`--help`는 설치·실행, 점검·복구, 패키지·배포, 고급 명령 순으로 표시합니다. `run --help`와 `doctor --help`에서는 해당 명령의 사용법과 예시를 먼저 확인합니다.

미등록 명령의 안내는 표준 오류에 한 줄로 표시되고 종료 코드는 1입니다. 작업 오류의 원인, 다음 조치, 지원 ID도 표준 오류에서 확인합니다. 명령에서 요구하는 옵션을 빠뜨렸거나 옵션의 값이 없으면 `--help`에서 해당 입력을 확인하세요. 진단 결과를 스크립트에서 읽을 때는 `doctor --config "$config" --format json`으로 표준 출력의 JSON을 읽습니다. 진단 결과가 조치를 요구하면 JSON을 출력하고 종료 코드 1을 반환합니다.

Portable을 터미널에서 실행하면 다운로드 백분율은 해당 파일의 합계 바이트를 기준으로 표시됩니다. 캐시에서 이어받거나 이전 설치에서 재사용한 바이트도 진행률에 포함됩니다. 속도는 실제 네트워크 전송량으로 계산하고, 남은 시간은 전송 표본이 쌓인 뒤 표시합니다. 다운로드가 100%에 도달한 뒤에도 검증과 설치 적용이 이어질 수 있습니다. 검증 실패로 파일을 다시 받으면 진행률은 다시 받은 양을 표시합니다. 파일로 출력을 보낼 때에는 줄 단위로 기록하며, 관리형 `run`은 업데이트 서비스의 단계 메시지를 출력합니다.

## 런처 업데이트

등록 계정으로 로그인한 뒤 생성 가이드 3장의 값 세팅 블록과 괄호로 묶인 업데이트 블록을 순서대로 실행합니다. 두 번째 실행은 첫 실행이 성공했을 때 진행합니다. 기본 런처의 `--active-launcher-path --config`가 확인한 실행 파일에서 `update-check`를 호출합니다. [운영 반영 순서](../operations/company-update-guide.md#linux와-windows-런처-확인)

성공하면 `OK active=… doctor=ok log=…`가 나옵니다. 실패하면 오류 묶음과 표시된 전달용 로그를 전달하세요. 그룹 또는 다른 사용자가 쓸 수 있는 상위 폴더는 root 소유의 sticky 공유 조상을 제외하면 차단합니다. 자신의 폴더는 안내된 권한 수정 명령을 실행하고, 다른 소유자의 폴더는 관리자에게 안내를 전달하세요.

같은 사용자·경로에서 `run`을 정상 완료하면, 권한 있는 PC는 새 런처를 검증해 준비하고 다음 시작에서 확인 후 적용합니다. 터미널의 표준 오류에 준비 완료와 적용 결과가 나타납니다. 확인에 실패하면 같은 설정으로 `uedt doctor --online --config "$config" --format text`를 실행해 마지막 확인 시각과 이유를 확인하세요.

다운로드가 끊기면 다음 `run`에서 검증 가능한 위치부터 이어받습니다. 저장 공간 부족이 표시되면 런처가 있는 볼륨의 여유 공간을 확보한 뒤 같은 명령을 실행하세요.

운영자가 최초 한 번 교체를 지정했거나 설치기를 다시 실행할 경우 승인된 새 해시를 사용하고 기존 설정 경로를 지정하세요. 이전 작업이 끝났는지 확인합니다. 실패 시 설치기가 기존 실행 파일을 보존하거나 직전 파일을 복구하며, 자체 업데이트 시작 확인 실패 시 직전 정상판을 사용합니다. 현재 빌드를 확인하세요.

```bash
uedt --build-info
```

RPM 및 OS 서비스로 운영하는 PC는 [관리형](managed.md) 절차를 사용합니다.
