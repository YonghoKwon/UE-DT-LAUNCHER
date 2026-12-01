# 프로젝트 이름과 이미지

## 미리보기와 적용

**서버 운영자 / Linux 서버 Bash**에서 작업합니다. 운영 설정과 현재 서버 게시본을 사용하고, 프로젝트에 사용할 PNG 또는 JPEG 원본을 승인 경로로 준비하세요. hero와 thumbnail은 각 5 MiB, 각 축 4096px까지입니다. 콘솔에서는 **15 프로젝트 정보**를 선택할 수 있습니다.

```bash
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
config=/dt/config/server.json
"$server" project-info show --project demo --config "$config"
"$server" project-info set --project demo --display-name 'DT Simulator' \
  --hero /dt/store/ftp-inbox/demo-hero.png --thumbnail /dt/store/ftp-inbox/demo-thumb.jpg --config "$config"
```

현재 값과 변경 후 이름·이미지의 해시 및 크기를 비교하고 프로젝트 ID를 입력합니다. `set`에 생략한 값은 유지됩니다. 다음 목록 조회에서 권한 있는 일반·개발자 런처가 바뀐 정보를 표시합니다. 표시가 지연되면 목록 조회, 정확한 프로젝트와 권한, 현재 이미지 해시를 확인합니다. 표시 대체는 로컬 설정과 내장 화면을 따릅니다. 서버가 변경 중이거나 미리보기가 오래됐다면 현재 게시본으로 다시 시작하세요.

## 해제와 원복

**같은 운영자·서버 세션**에서 현재 표시값을 확인한 뒤 아래 중 필요한 명령 하나를 선택합니다. `unset`의 `--field` 생략은 세 값 모두 해제이며 `rollback`은 해당 프로젝트의 직전 설정을 적용합니다. 둘 다 미리보기와 프로젝트 ID 확인을 거칩니다.

```bash
"$server" project-info unset --project demo --field hero --config "$config"
"$server" project-info rollback --project demo --config "$config"
```

정상 결과는 서버 조회와 다음 런처 목록에서 의도한 표시를 확인하는 것입니다. 동시 변경 거부 시 대상의 현재 상태를 다시 확인하세요. 반입 원본은 운영자가 관리합니다.

## 업데이트와 원복 호환

최초 실제 변경은 서버 권위 HEAD와 Catalog를 형식 3으로 올립니다. 클라이언트에 전송되는 서명 Catalog는 형식 2입니다. 서버 업데이트·원복은 같은 배타 잠금에서 형식 호환성을 확인하며, 형식 2까지만 읽는 서버 후보는 서비스 중지 전에 거부됩니다. 최초 릴리스 archive가 먼저 형식 2를 게시했어도 프로젝트 정보 변경 이후에는 형식 3을 사용합니다. [서버 업데이트](server.md#업데이트와-원복) · [백업과 보관](maintenance.md)

기존 인증, IP/CIDR와 릴리스 grant를 통과한 PC에 현재 이미지 해시만 제공됩니다. 백업·복원은 현재 및 직전 이미지 inventory와 해시를 확인합니다.

## 로컬 표시 설정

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

이름·이미지는 서버 프로젝트 정보 → 릴리스 외부 JSON → 로컬 설정 순서를 따릅니다. 서버 이미지 검증 실패 시 로컬 이미지나 이름 타일이 표시됩니다. 로컬 파일은 PNG/JPG/JPEG/WebP, 파일당 최대 20 MiB를 사용합니다. 목록 정렬은 고정 항목, sortOrder, 표시 이름순입니다. `visibleToProfiles`는 로컬 필터입니다. 설정을 다시 읽어 허용 프로젝트에 적용되고 있는지 확인하세요.
