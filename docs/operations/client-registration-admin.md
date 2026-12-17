# 등록 PC 관리 · 관리자용

등록 폐기 권한을 승인받은 관리자가 Linux 패키징 배포 서버의 대화형 SSH Bash에서 실행합니다. 활성 서버 실행 파일을 `server`, 같은 설치의 서버 JSON을 `config`에 지정합니다. 명령의 `demo-old-a`, `demo-old-b`는 문서용 ID입니다.

## 등록 PC 주소와 트랙 조정

Linux 패키징 배포 서버에서 `"$server" client list --details --config "$config"`로 현재 주소·키·권한을 확인합니다. 콘솔 **13 등록 PC**에서 번호 또는 `id:<등록 ID>`로 대상을 고릅니다.

| 변경 | 적용 범위 |
|---|---|
| **1 허용 IP/CIDR 교체** | 허용 주소 전체를 입력한 IP/CIDR 하나로 교체합니다. |
| **2 트랙 추가** | `project:environment:channel`을 입력합니다. 해당 트랙의 현재·미래 버전에 다운로드·실행 권한을 줍니다. 기존 트랙의 버전 제한을 보존하며 업로드 권한은 별도 승인입니다. |
| **3 트랙 제거** | 해당 트랙의 다운로드·실행 권한과 업로드 권한을 함께 제거합니다. |

미리보기에서 주소와 권한을 대조하고 `y`를 입력합니다. CLI에서는 `client set-address --client demo-pc --address 192.0.2.45/32 --dry-run`으로 계획을 확인한 뒤 승인한 동일 입력에서 `--dry-run`을 빼고 실행합니다. 두 명령에 같은 `--config`를 사용합니다.

- **정상 결과** — 현재 정책과 감사 기록에 변경이 표시됩니다. 주소 교체는 새 주소에서 등록 PC의 온라인 진단을 확인합니다.
- **안 되면** — 콘솔 **13**에서 같은 PC를 골라 진행 중인 작업을 확인합니다. 정책이 바뀐 경우 새 미리보기부터 확인합니다.

### 기존 PC의 런처 트랙 일괄 추가

콘솔 **17 런처 트랙 일괄 추가** 또는 `"$server" client add-launcher-track --dry-run --config "$config"`로 대상과 제외 사유를 확인합니다. 콘솔에서 적용하거나 같은 명령에서 `--dry-run`을 뺀 뒤 `y`로 승인합니다.

- **정상 결과** — `client list`에 런처 트랙이 표시됩니다. 기존 런처 트랙의 버전 제한은 보존됩니다.
- **안 되면** — 중단 시 콘솔 **17** 또는 같은 명령으로 기존 작업을 이어가고 결과를 다시 조회합니다. 정책이 바뀐 경우 승인 대상을 다시 확인합니다.

## 대상 확인과 폐기

1. `"$server" client list --config "$config"`에서 현재 등록을 조회합니다. `client stale`의 마지막 접속, 런처 버전, 같은 단일 IP의 등록 후보는 확인할 단서입니다. 실제 PC의 등록 ID와 대조하고, 이름을 바꾼 PC는 새 등록으로 다운로드·실행이 되는지 확인합니다.
2. 아래 미리보기에서 폐기 승인받은 ID와 접속 이력을 확인합니다. 최근 접속이나 기록 미확인 경고가 나오면 실제 사용 여부를 다시 확인합니다.

   ```bash
   "$server" client revoke --client demo-old-a,demo-old-b --dry-run --config "$config"
   ```

3. 대상을 확인한 같은 Bash에서 다음 중 하나를 실행합니다. 화면에 표시된 ID를 같은 순서로 쉼표로 이어 한 번 입력합니다. `uedt-revoke-pc`는 검증된 서버 번들의 `tools`에서 사용합니다. 기본 활성 경로와 서버 JSON이 다르면 `SITE_ACTIVE`와 `SITE_CONFIG`를 환경 변수로 넘깁니다.

   ```bash
   "$server" client revoke --client demo-old-a,demo-old-b --config "$config"
   ```

   ```bash
   uedt-revoke-pc demo-old-a demo-old-b
   ```

콘솔 **22 옛 등록 확인·폐기**에서도 여러 ID를 확인할 수 있습니다. 콘솔 **13 등록 PC → 대상 선택 → 4 PC 폐기**는 한 대를 처리합니다. 폐기는 키·토큰을 영구 비활성화하고 접근 권한을 제거하며 감사 기록을 남깁니다.

완료 후 `client list`에서 상태를 확인합니다. 중단되면 동일한 설정과 대상 ID의 기존 작업을 확인한 뒤 같은 관리 명령으로 완료합니다.

### 자격과 업로드 권한 폐기

전체 등록은 유지하고 특정 자격이나 업로드 권한만 제거하는 작업입니다. 서버 운영 계정으로 승인받은 관리자가 대상과 영향 범위를 먼저 확인합니다.

| 명령 | 대상·결과 확인 |
|---|---|
| `client-key revoke --key-id <키 ID>` | `client-key list`의 PC·키 ID를 대조합니다. 실행 뒤 같은 키의 폐기 표시를 확인합니다. |
| `token-revoke-id --id <관리 ID>` | `token-list`에서 관리 ID를 확인하고 해당 토큰만 폐기합니다. 실행 뒤 목록에서 폐기 표시를 확인합니다. |
| `token-revoke <등록 ID>` | 지정 PC의 토큰을 폐기하는 호환 명령입니다. `token-list`에서 PC와 영향을 받는 토큰을 먼저 확인합니다. |
| `client-upload revoke --client <등록 ID> --dry-run` | 업로드 권한 변경과 미리보기 지문을 확인합니다. 승인 시 같은 대상에 `--confirm <지문>`을 사용하고 `client-upload list`로 확인합니다. |

각 명령은 `"$server"`에 넘기고 끝에 `--config "$config"`를 붙입니다.
