# 등록 PC 관리 · 관리자용

등록 폐기 권한을 승인받은 관리자가 Linux 배포 서버의 대화형 SSH Bash에서 실행합니다. 활성 서버 실행 파일을 `server`, 같은 설치의 서버 JSON을 `config`에 지정합니다. 명령의 `demo-old-a`, `demo-old-b`는 문서용 ID입니다.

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

콘솔 **22 옛 등록 확인·폐기**에서도 여러 ID를 확인할 수 있습니다. 콘솔 **13 등록 PC → 대상 선택 → 4 PC 폐기**는 한 대를 처리합니다. 폐기는 키·토큰을 영구 비활성화하고 접근 권한을 제거하며 감사 기록을 남깁니다. 완료 후 `client list`에서 상태를 확인합니다. 중단되면 동일한 설정과 대상 ID의 기존 작업을 확인한 뒤 같은 관리 명령으로 완료합니다.

### 자격과 업로드 권한 폐기

전체 등록은 유지하고 특정 자격이나 업로드 권한만 제거하는 작업입니다. 서버 운영 계정으로 승인받은 관리자가 대상과 영향 범위를 먼저 확인합니다.

| 명령 | 대상·결과 확인 |
|---|---|
| `client-key revoke --key-id <키 ID>` | `client-key list`의 PC·키 ID를 대조합니다. 실행 뒤 같은 키의 폐기 표시를 확인합니다. |
| `token-revoke-id --id <관리 ID>` | `token-list`에서 관리 ID를 확인하고 해당 토큰만 폐기합니다. 실행 뒤 목록에서 폐기 표시를 확인합니다. |
| `token-revoke <등록 ID>` | 지정 PC의 토큰을 폐기하는 호환 명령입니다. `token-list`에서 PC와 영향을 받는 토큰을 먼저 확인합니다. |
| `client-upload revoke --client <등록 ID> --dry-run` | 업로드 권한 변경과 미리보기 지문을 확인합니다. 승인 시 같은 대상에 `--confirm <지문>`을 사용하고 `client-upload list`로 확인합니다. |

각 명령은 `"$server"`에 넘기고 끝에 `--config "$config"`를 붙입니다.

## 1.1.4에서 단일 폐기 오류 확인

1. `client list`와 `overview --section clients`로 정확한 ID를 확인합니다. 서버 JSON과 다른 운영자의 진행 중인 PC 변경을 확인한 뒤 아래 미리보기를 실행합니다.

   ```bash
   "$server" client revoke --client demo-old-a --dry-run --config "$config"
   ```

2. 예외 형식은 stderr에 기본으로 표시됩니다. 1.1.4의 이 하위 명령은 `--error-details`를 옵션 오류로 처리합니다. 업데이트 보안 검증이라는 메시지가 나오면 등록 ID, 서버 JSON, 접근 정책과 진행 중인 변경부터 확인합니다.
3. 미리보기가 성공하고 대상·권한·사용 여부가 확인된 경우 같은 1.1.4에서 `"$server" client revoke --client demo-old-a --confirm --config "$config"`를 한 번 실행합니다. 실패 시 종료 코드, 오류 분류, 예외 형식, 지원 ID를 남깁니다. 진행 중이라면 원래 승인과 명령을 확인하고 동일 작업일 때만 이어갑니다. 저장소 HEAD, 정책 저널과 서명 검증 설정은 직접 수정하지 않습니다.
