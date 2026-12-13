<div align="center">

# UE-DT Launcher

**Unreal Engine 디지털 트윈 패키지 배포 · 서명 검증 · 원자적 설치 · 운영 자동화 플랫폼**

권한을 받은 Windows·Linux PC와 스트리밍 서버에 대용량 UE 패키지를 안전하게 검사·게시·설치·업데이트·복구합니다.

<br/>

[역할별 빠른 시작](#역할별-시작) · [전체 구성](#전체-구성) · [배포 흐름](#배포-흐름) · [보안·무결성](#보안과-신뢰-경계) · [권위 저장소](#파일-기반-권위-저장소) · [설치·자체 업데이트](#클라이언트-설치와-자체-업데이트) · [화면 예시](#화면-예시) · [로컬 빌드·검증](#개발검증과-운영-인수) · [문서 전체](#문서-전체)

</div>

---

| 아키텍처 | 저장소 엔진 | 보안 신뢰 모델 | 설치 · 자체 업데이트 | 검증 · 릴리스 체계 |
| :---: | :---: | :---: | :---: | :---: |
| **4-Tier 모듈 분리**<br/>Core · Launcher · Agent · Server | **DB-Less ACID**<br/>`HEAD` + 불변 세대 + Linux 디렉터리 `fsync` | **RFC 9421 ECDSA P-256**<br/>요청 서명 · Nonce · Catalog 바인딩 | **원자 스왑 2종 + 2-슬롯**<br/>버전별 · 단순 폴더(`.previous`) | **4-Layer Gate + 로컬 빌드**<br/>계약 · 단위 · 발행 E2E · 현장 인수 |

> [!NOTE]
> UE-DT Launcher는 **비-root Linux 배포 서버**, **FTP 완료 폴더 반입**, **사내 HTTP 환경의 요청·응답 서명**, **비표준 드라이브(예: `E:`/`D:`) 및 10,000개 이상 대용량 UE 파일 이어받기**, **개발자 PC 로컬 릴리스 빌드**까지 실제 사내 운영 제약을 전제로 설계되었습니다. 현장 적용은 실제 UE 패키지와 운영 계정으로 검증합니다.

---

<a id="사용-환경"></a>

**1.1.4 운영** · 새 portable 등록은 짧은 설치 구조로 시작합니다. 등록 프로필 재생성, PC 이름 확인·폐기, 다운로드 진행률 및 진단 위치를 [회사 업데이트 가이드](docs/operations/company-update-guide.md)와 [PC 등록](docs/enrollment.md)에서 확인할 수 있습니다.

## 지원 실행 환경 (4종 타깃 PC · 서버)

| 실행 환경 | 런처 형태 | 받는 채널 | 권장 설치 레이아웃 | 안내 문서 |
| --- | --- | --- | --- | --- |
| **Linux 스트리밍 서버** | Linux x64 portable CLI 또는 RPM·systemd Agent | `prod/stable` 권장판 | 등록된 portable은 짧은·버전별·단순 폴더(`--layout simple`)<br/>RPM 관리형은 Agent가 설치 경로 관리 | [Linux portable](docs/clients/linux.md) · [관리형 서비스](docs/clients/managed.md#서비스-실행과-예약-점검) |
| **Windows 스트리밍 서버** | Windows x64 portable CLI·GUI 또는 MSI Agent | `prod/stable` 권장판 | 등록된 portable은 단순 폴더(고정 경로 · `.previous` 복원) 선택 가능<br/>공용 런처 폴더는 [관리자 권한 준비](docs/clients/windows.md#서버형-pc에서-관리자-조치)<br/>MSI 관리형은 Agent가 설치 경로 관리 | [Windows 런처](docs/clients/windows.md) · [관리형 설치](docs/clients/managed.md) |
| **Windows 고성능 클라이언트 PC** | 일반 GUI (`General` 에디션), portable 또는 MSI 관리형 | `prod/stable` 권장판 | 신규 portable 등록은 짧은 폴더 기본. 등록된 portable은 **설치 위치**에서 변경 가능 | [Windows 일반 런처](docs/clients/windows.md) |
| **개발자 PC** | 개발자 GUI (`Developer` 에디션) + Windows·Linux 배포 CLI | 허용된 `stable`·`dev`·`beta` 게시 버전 (`exact` 선택 가능) | 버전별 폴더 (다중 버전 비교 검증) | [개발자 검증](docs/clients/developer.md) · [패키지 배포](docs/operations/release.md) |

---

<a id="역할별-빠른-시작"></a>
<a id="서버-관리자"></a>
<a id="개발자"></a>
<a id="사용자"></a>

## 역할별 시작

| 내 역할 | 처음 한 번 할 일 | 평소 운영 · 배포할 일 |
| --- | --- | --- |
| **Windows 사용자** | [런처 준비](docs/clients/windows.md) · [PC 등록](docs/enrollment.md) | [설치·업데이트·실행](docs/clients/windows.md#설치와-실행) · [휴대용 런처 제거](docs/clients/windows.md#휴대용-런처-제거) · [지원 정보 복사](docs/troubleshooting.md) |
| **Linux 사용자 · PC 관리자** | [Linux portable](docs/clients/linux.md) 또는 [관리형](docs/clients/managed.md) 선택 · [PC 등록](docs/enrollment.md) | [CLI 실행](docs/clients/linux.md#설치와-실행) · [런처 자체 업데이트](docs/clients/linux.md#런처-업데이트) · [Agent 관리](docs/clients/managed.md) |
| **배포 서버 운영자** | [서버 설치와 검증](docs/operations/server.md) | [회사 서버·런처 업데이트](docs/operations/company-update-guide.md) · [접수·승격](docs/operations/release.md) · [프로젝트 표시](docs/operations/project-appearance.md) · [유지보수](docs/operations/maintenance.md) |
| **UE 패키지 배포 개발자** | [Shipping·Development 패키지 준비](docs/operations/release.md#패키지-준비) | [ZIP과 외부 JSON 제출](docs/operations/release.md) · [정확한 버전 검증](docs/clients/developer.md) |
| **릴리스 빌드 · 이관 담당자** | [개발자 PC 로컬 빌드](docs/development/company-release.md#windows-개발자-pc에서-릴리스-만들기) | [이력 없는 단일 커밋 이관](docs/development/company-release.md#이력-없는-단일-커밋으로-이관) · [도구 색인](tools/README.md) |

> [!TIP]
> **처음 전체 흐름을 한 번에 보려면** [A~D 단계별 안내](docs/getting-started.md)를 먼저 확인하세요. 설치·설정·작업 폴더 경로는 서버와 PC마다 다를 수 있으므로 각 가이드 상단의 **환경별 경로 설정 블록**을 내 PC 경로에 맞춰 적용합니다.

---

## 전체 구성

```mermaid
flowchart LR
    classDef prod fill:#eff6ff,stroke:#3b82f6,color:#1e3a8a,stroke-width:1.5px
    classDef srv fill:#f0fdfa,stroke:#0d9488,color:#115e59,stroke-width:1.5px
    classDef store fill:#eef2ff,stroke:#6366f1,color:#312e81,stroke-width:1.5px
    classDef ops fill:#fffbeb,stroke:#d97706,color:#92400e,stroke-width:1.5px
    classDef cli fill:#f8fafc,stroke:#64748b,color:#0f172a,stroke-width:1.5px
    classDef dev fill:#faf5ff,stroke:#7c3aed,color:#581c87,stroke-width:1.5px

    subgraph L1["LAYER 1 · 패키지 생산 및 운영"]
        build["개발자 PC<br/>UE 패키지 준비 · ZIP + release.json"]:::prod
        console["80열 운영 콘솔<br/>PC 등록 · 권한 · 승격 · 보관 정리"]:::ops
    end

    subgraph L2["LAYER 2 · Linux 배포 서버 (비-root · 로컬 XFS)"]
        inbox["완료 폴더 · incoming"]:::ops
        nginx["nginx 프록시<br/>클라이언트 IP 헤더 강제 덮어쓰기"]:::srv
        backend["DistributionServer<br/>Loopback API · 서명 검증 · 스캐너"]:::srv
        authority["파일 권위 저장소<br/>HEAD · 불변 세대 · 릴리스 · 프로젝트 표시"]:::store
        setup["운영 감독기 · dt-setup<br/>저널 전환 · cron.sock 안전 종료"]:::ops
        inbox --> backend
        nginx --- backend --- authority
        setup -.->|"저널 기반 갱신·원복 · 서비스 일시 중지"| backend
    end

    subgraph L3["LAYER 3~4 · 4종 타깃 클라이언트"]
        linux["Linux 스트리밍 서버<br/>Portable CLI · RPM Agent"]:::cli
        winStream["Windows 스트리밍 서버<br/>비-C 드라이브 · 등록된 portable 단순 폴더"]:::cli
        desktop["Windows 고성능 PC<br/>General GUI · 트레이"]:::cli
        developer["개발자 PC<br/>Developer 에디션 · exact 검증"]:::dev
    end

    build -->|"FTP 완료 폴더(기본) · SSH"| inbox
    build -->|"선택형 서명 HTTP 청크"| nginx
    console -.->|"승인 · 승격 · 관리"| authority
    nginx -->|"서명 HTTP · Range"| linux
    nginx -->|"서명 HTTP · Range"| winStream
    nginx -->|"서명 HTTP · Range"| desktop
    nginx -->|"서명 HTTP · Range"| developer
```

<a id="관리형과-portable"></a>

- **서버 배치 조건**: 허용된 PC가 `nginx`를 통해 서명된 Catalog와 파일을 받습니다. 번들의 `/dt`는 쓰기·실행 가능한 로컬 XFS가 필요하며 수동 배치는 별도 조건을 따릅니다. [서버 준비 조건](docs/operations/server.md#배치-방식과-파일시스템)
- **관리형 vs Portable**: **관리형(Managed Agent)**은 백그라운드 서비스가 권한을 분리해 설치·복구만 수행하고 런처가 사용자 세션에서 앱을 실행합니다. **Portable**은 등록한 사용자 설정으로 설치·실행하며 별도 관리자 권한 없이 자체 업데이트를 지원합니다. [관리형과 Agent](docs/clients/managed.md) · [PC 등록 마법사](docs/enrollment.md#portable-등록)
- **프로젝트 표시 분리**: 운영자는 앱 버전과 별도로 프로젝트 이름·대표 이미지(Hero)·썸네일을 서버에서 교체할 수 있으며, Windows 런처는 다음 목록 조회에서 즉시 반영합니다. [프로젝트 표시](docs/operations/project-appearance.md)

<details>
<summary><strong>솔루션 프로젝트 구조와 모듈 경계 펼쳐보기 (4계층 + 운영 스크립트)</strong></summary>

<br/>

| 프로젝트 / 디렉터리 | 역할 | 산출물 형태 | 핵심 경계 규칙 |
| --- | --- | --- | --- |
| `src/UeDtLauncher.Core` | 공통 전송·설치·보안·자체 업데이트 엔진 | 클래스 라이브러리 | UI(Avalonia)와 ASP.NET Core에 비의존. 단일 버전 헬퍼·`SafePath`·서명 검증의 단일 진실 |
| `src/UeDtLauncher` | Windows GUI(Avalonia) + Windows/Linux 공용 CLI | 단일 실행 파일 (`General` / `Developer`) | `LauncherEdition` MSBuild 속성으로 컴파일 시점에 일반/개발자 기능을 물리 분리 |
| `src/UeDtLauncher.Agent` | 관리형 PC용 권한 분리 백그라운드 서비스 | Windows Service / Linux systemd | Named Pipe PID / Linux `SO_PEERCRED` 피어 신원 검증. 앱 실행은 사용자 세션 위임 |
| `src/UeDtLauncher.DistributionServer` | HTTP 배포 API + 파일 권위 저장소 + 80열 운영 콘솔 | Linux/Windows self-contained 서버 | Loopback 바인딩. 읽기 요청은 무잠금 스냅샷, 쓰기는 `.writer.lock` 직렬화 |
| `scripts/` · `packaging/` | 서버 설치·저널 기반 갱신 및 원복(서비스 일시 중지)·감독기·MSI/RPM/Portable 패키징 | Python 3 표준 라이브러리 · Bash · PowerShell | 외부 pip 없이 실행. 모든 시스템 명령은 `argv` 배열 호출(셸 문자열 해석 금지) |

</details>

---

## 배포 흐름

```mermaid
flowchart TD
    classDef dev fill:#eff6ff,stroke:#3b82f6,color:#1e3a8a,stroke-width:1.4px
    classDef ch fill:#fffbeb,stroke:#d97706,color:#92400e,stroke-width:1.4px
    classDef srv fill:#f0fdfa,stroke:#0d9488,color:#115e59,stroke-width:1.4px
    classDef gate fill:#faf5ff,stroke:#7c3aed,color:#581c87,stroke-width:1.5px
    classDef user fill:#ecfdf5,stroke:#10b981,color:#065f46,stroke-width:1.5px

    prepare["1. 개발자 · ZIP + 외부 release.json 준비<br/>Shipping 기본 prod/stable · Development 기본 dev/beta"]:::dev
    prepare -->|"기본 경로"| ftp["FTP 완료 폴더 반입"]:::ch
    prepare -->|"별도 인수"| ssh["SSH · incoming 반입"]:::ch
    prepare -->|"선택형"| http["서명 HTTP 청크 업로드"]:::ch

    ftp --> ftpAccept["2. 운영자 · 완료 폴더 명시 접수<br/>운영 콘솔 또는 접수 명령"]:::gate
    ftpAccept --> inspect["3. 서버 · 비공개 snapshot 자동 검사<br/>경로 · 심볼릭 링크 · 중복 · 확장량 · SHA-256"]:::srv
    ssh --> inspect
    http --> inspect

    inspect -->|"승인 대기 Job 등록"| approve["4. 운영자 · 콘솔 12번에서 y로 불변 게시"]:::gate
    approve -->|"기본 · 게시 및 승격"| manifest["5. 서버 · 게시된 서명 Manifest 검사"]:::srv
    manifest -->|"같은 승인으로 승격"| promote["6. 권장판 승격"]:::gate
    approve -->|"게시만 선택"| verify["5. 개발자 · 게시된 exact 버전 설치·실행 검증"]:::dev
    verify -->|"운영자 · 콘솔 6번에서 별도 확인"| promote
    promote --> install["7. 사용자 · 추천 조회 → 이어받기 설치·업데이트<br/>Windows GUI는 실행 선택 · CLI run은 기본적으로 실행까지"]:::user
```

- 이전 게시판을 재승격하면 다음 조회에 새 권장판이 표시됩니다. 이미 실행 중인 앱은 강제 종료하지 않으며 사용자의 명시적 동작으로 교체합니다. [A~D 단계별 안내](docs/getting-started.md) · [릴리스 승인과 승격](docs/operations/release.md)
- 1.1.2의 콘솔 **12 접수 승인·승격**에서 기본 작업을 선택하면 `y` 한 번으로 게시하고, 서버가 서명된 Manifest를 검사한 뒤 승격합니다. 게시 후 개발자 검증이 필요하면 **2 게시만**을 선택하고, 개발자가 `exact` 버전을 설치·실행해 검증한 뒤 운영자가 콘솔 **6 승격**에서 별도로 승인합니다. [릴리스 승인과 승격](docs/operations/release.md)
- 패키지 보관 한도는 **트랙당 기본 10개**입니다. 프로젝트별로 정책을 설정할 수 있으며 각 트랙에 한도를 개별 적용합니다. 한도를 넘은 구버전은 전용 정리 절차로 회수합니다. [유지보수](docs/operations/maintenance.md)

---

## 보안과 신뢰 경계

사내망 평문 HTTP 배치에서도 **공유 비밀번호를 배포하지 않고**, 요청 신원·재전송 차단·응답 위변조 방지·파일 무결성을 애플리케이션 계층에서 독립적으로 검증합니다.

```mermaid
sequenceDiagram
    autonumber
    participant PC as 클라이언트 PC
    participant NX as nginx 프록시
    participant SV as DistributionServer
    participant AU as 운영자 · 권위 저장소

    rect rgb(245, 243, 255)
        Note over PC,AU: STAGE 1 · 최초 1회 PC 등록 (비대칭키 + IP 관측 MAC + 운영자 승인)
        PC->>SV: 로컬 ECDSA P-256 키 생성(0600/DPAPI) → enrollmentDigest로 IP 관측 요청
        SV-->>PC: 관측 IP + 시각 + MAC 증명 반환 → clientId@ip.json 요청서 생성
        PC->>AU: 운영자가 요청서 확인 → 번호 선택/직접 입력으로 트랙 Grant + IP 등록
    end

    rect rgb(239, 246, 255)
        Note over PC,SV: STAGE 2 · 매 요청 서명 인증 (RFC 9421 축소 프로파일)
        PC->>SV: GET /api/v1/auth/challenge?keyId=... → 단조시계 60초 Challenge 발급
        PC->>NX: 서명 요청 (Method + TargetURI + Challenge + Nonce + Range)
        NX->>SV: X-Distribution-Client-IP=$remote_addr 강제 덮어쓰기
        Note over SV: ① 키·서명·Challenge 검증(401) → ② 정책 로드(503·미소비)<br/>③ IP·Grant 확인 → ④ Nonce 선소비 → 감사/응답
    end

    rect rgb(236, 253, 245)
        Note over PC,SV: STAGE 3 · 응답 바인딩 · 리플레이 차단 · 로컬 무결성
        SV-->>PC: Signed Catalog Envelope (payload + 서버 서명 + 요청 Nonce/URI 바인딩 + Sequence)
        Note over PC: 신뢰 공개키 검증 · Sequence 역행 차단 · 만료 시각 확인<br/>InformationalVersion >= MinimumLauncherVersion 비교
        Note over PC: manifest.json 서명 → 스트리밍 크기 상한 → SHA-256 검증<br/>ZIP 경로/심볼릭 링크/확장량 검증 · 7z 기본 비활성화
    end
```

| 보안 경계 | 적용된 방어 설계 | 참고 문서 |
| --- | --- | --- |
| **요청 인증 · 재전송 방지** | ECDSA P-256 요청 서명(메서드·원본 URI·Challenge·Nonce·Range 결속) + 거부 감사 기록 전 Nonce 선소비 | [보안 규격](docs/reference/security.md) |
| **응답 무결성 · 버전 통제** | Catalog 요청 바인딩 서명 + 단조 증가 `Sequence` 역행 차단 + `InformationalVersion` 기반 최소 런처 버전 강제 | [사내 인증](docs/reference/intranet-auth.md) |
| **자격 파일 보호** | Linux `openat(O_NOFOLLOW\|O_CLOEXEC, 0600)` + 부모 디렉터리 소유권 검사, Windows 보호 ACL + DPAPI | [보안 규격](docs/reference/security.md) |
| **패키지 · 경로 경계** | 서버·클라이언트 공용 ZIP 경로·심볼릭 링크·중복·확장량 검증, 외부 7z 기본 비활성화(ZIP 표준) | [런타임 안전성](docs/reference/runtime-safety.md) |

<details>
<summary><strong>핵심 데이터 계약(HTTP 서명 헤더 · Signed Catalog · Authority HEAD · Config v3 · release.json) 펼쳐보기</strong></summary>

<br/>

**① RFC 9421 축소 프로파일 요청 서명 헤더**

```http
GET /releases/sample-dt/prod/stable/1.2.0/windows-x64/files/App.pak HTTP/1.1
Range: bytes=10485760-
X-UE-DT-Challenge: <base64url(payload)>.<base64url(hmac-sha256)>
Signature-Input: sig1=("@method" "@target-uri" "x-ue-dt-challenge" "range");keyid="pc-01-k1";nonce="<43-char-base64url-32B>";alg="ecdsa-p256-sha256";tag="ue-dt-request-v1"
Signature: sig1=:<base64(IEEE-P1363-64B-ECDSA-signature)>:
```

**② Signed Catalog Envelope (`GET /api/v1/catalog`)**

```json
{
  "payload": "eyJzY2hlbWFWZXJzaW9uIjoyLCJzZXF1ZW5jZSI6NDIs...",
  "signatureDocument": "{\"schemaVersion\":2,\"keyId\":\"pub-2026\",\"algorithm\":\"ECDSA-P256-SHA256\",\"signature\":\"...\"}",
  "requestBinding": {
    "keyId": "pc-01-k1",
    "nonce": "<요청에서 보낸 32B Nonce>",
    "method": "GET",
    "targetUri": "http://updates.example.com/api/v1/catalog",
    "payloadSha256": "<64-hex-sha256(payload)>",
    "signatureDocument": "{\"schemaVersion\":2,\"keyId\":\"pub-2026\",\"algorithm\":\"ECDSA-P256-SHA256\",\"signature\":\"...\"}"
  }
}
```

**③ File Authority Store `HEAD`**

```json
{
  "schema": 1,
  "generation": 128,
  "files": {
    "catalog": "catalog/000128.json",
    "jobs": "jobs/000127.json",
    "auth": "auth/000120.json",
    "sequence": "sequence/000125.json",
    "events": "events/000128.json"
  },
  "sha256": {
    "catalog": "8f4e...c91a",
    "jobs": "9c03...41fb",
    "auth": "2b10...77de",
    "sequence": "bd64...a08d",
    "events": "e5a1...02bc"
  },
  "previous": 127,
  "headSha256": "77c9...ef30"
}
```

이 예시의 SHA-256 값은 축약했습니다. `previous`는 직전 세대 번호이며 최초 세대에서는 `null`입니다.

**④ Launcher Config v3 (단순 폴더 레이아웃 포함)**

`launcher.config.json`의 배포 모드와 인증·서명 설정은 [설정 레퍼런스](docs/reference/configuration.md)에서 확인하세요. 등록된 portable 런처에서 `install-location set <폴더> --layout simple --config <설정 파일>`을 실행하면 런처가 `portableInstallLocations`를 갱신합니다. Windows의 키는 `simple/<project>/windows-x64`이며 `generation`은 하이픈 없는 32자리 GUID(`N` 형식)입니다. [CLI 명령 참조](docs/reference/cli.md)

**⑤ 외부 `release.json` (개발자 반입 메타데이터)**

```json
{
  "schemaVersion": 1,
  "projectId": "sample-dt",
  "environment": "prod",
  "channel": "stable",
  "version": "1.2.0",
  "platform": "windows-x64",
  "packageFile": "sample-dt-1.2.0-windows-x64.zip",
  "packageSize": 104857600,
  "packageSha256": "<64-hex-sha256-of-zip>",
  "entryPoint": "SampleDt.exe",
  "notes": "시각화 성능 개선 및 초기 로딩 단축"
}
```

`packageSize`에는 ZIP의 실제 바이트 수를, `packageSha256`에는 같은 ZIP의 64자리 SHA-256 값을 넣습니다. [패키지 준비](docs/operations/release.md#패키지-준비)

</details>

---

## 파일 기반 권위 저장소

외부 DB 설치·계정·백업 부담 없이 로컬 XFS/NTFS 위에서 크래시 내성을 보장하기 위해, **불변 세대 파일 + `HEAD` 단일 원자 교체 + Linux 디렉터리 `fsync`** 6단계 커밋 모델을 사용합니다.

```mermaid
flowchart LR
    classDef s1 fill:#eff6ff,stroke:#3b82f6,color:#1e3a8a,stroke-width:1.4px
    classDef s4 fill:#ecfdf5,stroke:#10b981,color:#065f46,stroke-width:1.8px
    classDef s6 fill:#faf5ff,stroke:#7c3aed,color:#581c87,stroke-width:1.4px

    A["1. 루트 직렬화<br/>.writer.lock 획득<br/>마운트/FS 재검증"]:::s1 -->
    B["2. 임시 파일 플러시<br/>CreateNew(.tmp)<br/>Flush(disk=true)"]:::s1 -->
    C["3. 불변 세대 게시<br/>변경 영역 → events 배치<br/>부모 디렉터리 fsync (Linux)"]:::s1 -->
    D["4. HEAD 원자 교체<br/>Linux rename /<br/>Win FileRenameInfoEx"]:::s4 -->
    E["5. Linux 영속 확정<br/>authority/ 디렉터리 fsync"]:::s1 -->
    F["6. 무잠금 읽기<br/>HTTP 요청은 HEAD<br/>해시 검증 스냅샷"]:::s6
```

- **백그라운드 접수 진단**. `UploadStatusScanner`가 2초 주기로 `incoming/`을 스캔하며 확인된 Claim 경합만 조용히 건너뜁니다. 디스크·권위 저장소 I/O 경고는 작업 유형(operation)별로 1분 동안 중복을 억제합니다. 실제로 기록하는 경고마다 새 지원 ID(Support ID)를 발급합니다.
- 변경된 영역 파일과 감사 이벤트 배치(`events`)를 이 순서로 게시한 뒤 `HEAD`를 원자적으로 교체합니다. Linux에서는 세대 파일을 게시할 때 부모 디렉터리를, `HEAD`를 교체한 뒤 `authority/` 디렉터리를 `fsync`합니다. Windows에서는 디렉터리 플러시를 생략하며 파일 데이터는 `FileStream.Flush(true)`로 플러시합니다.
- **비-root · `kill` 제한 대응**. `dt-setup`은 `.dt-setup/pending.json` 저널을 사용해 갱신·원복합니다. 갱신 중 서비스가 잠시 중단되므로 운영자는 다운타임을 미리 알립니다. `dt-setup-cron.py`는 전용 Unix 소켓(`cron.sock`)을 통해 소유 자식 프로세스만 안전하게 종료합니다. [서버 갱신 절차](docs/operations/company-update-guide.md)

---

## 클라이언트 설치와 자체 업데이트

Windows portable 런처의 **설정 → 설치된 3D 앱**에서 앱의 버전·설치 경로·용량을 확인하고 폴더를 열 수 있습니다. Linux에서는 현재 실행 파일을 확인한 뒤 [설치된 3D 앱 조회 블록](docs/operations/linux-commands.md#설치된-3d-앱-조회)을 사용합니다.

```mermaid
flowchart LR
    classDef step fill:#eff6ff,stroke:#3b82f6,color:#1e3a8a,stroke-width:1.4px
    classDef ok fill:#ecfdf5,stroke:#10b981,color:#065f46,stroke-width:1.6px
    classDef slot fill:#faf5ff,stroke:#7c3aed,color:#581c87,stroke-width:1.4px

    subgraph DL["대용량 UE 전송 · 원자 설치 (10,000+ 파일)"]
        P1["1. 병렬 SHA-256 차분<br/>불변 파일 스킵"]:::step -->
        P2["2. Range 이어받기<br/>ArrayPool · 재개 캐시"]:::step -->
        P3["3. 크기·해시·ZIP 검증<br/>7z 기본 OFF"]:::step -->
        P4["4. 옆 준비 폴더 스테이징<br/>실행 앱 감지 · 잠금"]:::step -->
        P5["5. 원자 스왑 완료<br/>Windows GUI는 실행 선택<br/>CLI run은 기본적으로 실행까지 (--no-launch로 생략)"]:::ok
    end

    subgraph SU["Portable 2-슬롯 자체 업데이트"]
        SA["Slot A (현재)<br/>Origin·서명·SHA 검증"]:::slot -->
        SB["Slot B (후보)<br/>pending 기록 · 재시작"]:::slot -->
        SH["부팅 건강 확인<br/>성공 승격 / 실패 자동 복귀"]:::ok
    end
```

| 구분 | 동작 방식 | 적합한 상황 | 안내 문서 |
| --- | --- | --- | --- |
| **짧은 폴더 (`--layout short`)** | 트랙별 짧은 경로에 설치하고 직전 폴더를 보관 | 신규 portable 등록 기본 | [설치 위치](docs/clients/windows.md#프로젝트-설치-위치) |
| **버전별 폴더** | `<InstallRoot>/apps/<proj>/<env>/<ch>/<ver>/<platform>/` | 여러 버전 병행 보관, 개발자 `exact` 비교 검증, 일반 PC | [Windows 일반](docs/clients/windows.md#설치와-실행) |
| **단순 폴더 (`--layout simple`)** | 등록된 portable 런처에서 지정 폴더 1개(`D:\DT\Windows` 등)에 설치·교체, 직전 폴더는 `.previous` 보관 | 외부 실행 스크립트가 고정 경로를 쓰는 스트리밍 서버 | [CLI 참조](docs/reference/cli.md) |
| **Portable 2-슬롯 자체 업데이트** | 새 런처를 별도 슬롯에 사전 준비 후 다음 시작 시 건강 확인(실패 시 직전 슬롯 자동 복귀) | 업데이트 권한이 있는 Windows portable GUI · Linux portable CLI | [Windows 자체 업데이트](docs/clients/windows.md#런처-업데이트) · [Linux 자체 업데이트](docs/clients/linux.md#런처-업데이트) |
| **반영 확인** | 서버 `update-site preflight → apply → verify`, 등록 PC에서 `update-check`로 승인 버전·커밋과 온라인 연결을 한 줄로 확인 | 기존 운영 서버와 등록한 portable 런처의 버전 전환 | [반영 가이드](docs/operations/company-update-guide.md) |
| **Windows 자동 갱신** | 런처 재시작과 기존 DT 프로그램 갱신을 각각 켤 수 있음. 기본값은 둘 다 꺼짐 | 등록한 Windows portable | [알림 영역](docs/clients/windows.md#알림-영역) |
| **Linux 수동 배포 전환** | 고정 또는 버전별 위치로 옮겨 서버 서명과 전체 파일을 대조하고 중단 후 전환 기록으로 복구 | 기존 수동 배포 폴더를 등록한 Linux portable로 인계 | [수동 배포 폴더 전환](docs/clients/linux.md#수동-배포-폴더를-런처-관리로-전환) |

> [!IMPORTANT]
> **Windows GUI**에서는 설치·업데이트를 마친 뒤 **실행**을 눌러 UE 앱을 시작합니다. 알림 영역의 **새 버전 확인**은 권장판·런처 업데이트 상태를 표시합니다. **CLI**의 `run`은 기본적으로 필요한 설치·업데이트를 마친 뒤 UE 앱을 실행합니다. 설치·업데이트까지만 하려면 `run --no-launch`를 사용하세요. [Windows 알림 영역](docs/clients/windows.md#알림-영역) · [CLI 명령 참조](docs/reference/cli.md)

---

## 화면 예시

합성 시험 프로젝트를 사용한 Windows 캡처입니다.

<table>
  <tr>
    <th width="50%">일반 런처 (<code>General</code> 에디션 · 기준 커밋 <code>18e03a4</code>)</th>
    <th width="50%">개발자 런처 (<code>Developer</code> 에디션 · 기준 커밋 <code>f55f31c</code>)</th>
  </tr>
  <tr>
    <td>
      권한 있는 프로그램 목록, 설치 위치, 업데이트·실행 상태를 한 화면에서 확인합니다. <a href="docs/clients/windows.md#설치와-실행">Windows 일반 안내 →</a><br/><br/>
      <img src="docs/images/launcher-projects.png" alt="일반 런처에서 합성 프로젝트 목록과 설치 상태를 확인하는 화면" />
    </td>
    <td>
      허용된 <code>prod/stable</code> · <code>dev/beta</code> 버전 목록과 <code>exact</code> 선택, 실행 이력을 확인합니다. <a href="docs/clients/developer.md#정확한-버전-검증">개발자 검증 안내 →</a><br/><br/>
      <img src="docs/images/launcher-developer.png" alt="개발자 런처에서 합성 프로젝트와 배포 버전 목록을 확인하는 화면" />
    </td>
  </tr>
</table>

---

## 문제 해결

Windows 런처에서 **지원 정보 복사**로 지원 ID와 발생 시각을 담당자에게 전달하세요. 설치·실행·인증 오류별 확인 순서와 Linux 진단 명령은 [문제 해결](docs/troubleshooting.md)에 정리되어 있습니다.

앱 시작에 실패하거나 시작 확인이 지연되면 화면 또는 CLI가 실행 시도와 로그 위치를 표시합니다. 로그에서 종료 코드, 표준 오류 끝부분, 현지 시각과 UTC를 확인하세요. [실행 결과](docs/reference/cli.md#앱-시작-결과)

---

## 개발·검증과 운영 인수

> [!CAUTION]
> 현재 소스 재현 및 CI의 빌드 타깃은 **.NET 8**이며, Microsoft 공식 지원은 **2026년 11월 10일 종료**되었습니다. UE 5.3·RHEL 8.4 픽셀 스트리밍 조합을 유지한 채 런처·Agent·배포 서버의 런타임 전환을 별도 마일스톤으로 관리합니다. [Microsoft 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) · [운영 인수](docs/operations/operational-acceptance.md)

### 기본 빌드 · 테스트 명령

저장소 루트에서 아래 명령으로 전체 솔루션 빌드와 단위·통합 테스트를 실행합니다.

```bash
dotnet restore UeDtLauncher.sln
dotnet build UeDtLauncher.sln -c Release --no-restore
dotnet test UeDtLauncher.sln -c Release --no-build
```

### 개발자 PC 로컬 릴리스 빌드 & 이관

사내 CI가 C#을 지원하지 않는 환경에서도 개발자 PC에서 서버 번들(`dt-setup`), Windows portable 일반·개발자 런처, Linux portable 런처, 공개 반영 가이드와 `SHA256SUMS.txt`를 생성할 수 있습니다. 장비 값 파일을 지정하면 비공개 출력에 회사용 가이드와 장비별 JSON을 함께 만들며, 빌드 마지막 줄에 가이드 경로가 표시됩니다. 소스는 이력 없는 단일 커밋 스냅샷으로 이관할 수 있습니다.

- **로컬 릴리스 빌드 · 단일 커밋 이관**: [회사 로컬 빌드와 소스 이관](docs/development/company-release.md)
- **도구 분류(운영 필수 · CI 게이트 · 벤치마크)**: [도구 색인](tools/README.md)
- **CI · 패키징 · 실습**: [빌드·게시·검증](docs/development/build-test-release.md) · [Windows 시험 서버 실습](docs/development/windows-lab.md) · [서버 번들 제작](docs/operations/server.md#번들-제작)
- **작업 지침 · 과거 검증 이력**: [작업·검증 지침](AGENTS.md) · [검증 이력](docs/archive/README.md)

<details>
<summary><strong>4단계 검증 피라미드 (L1 계약 → L2 단위/Headless → L3 발행 E2E → L4 실환경 인수) 펼쳐보기</strong></summary>

<br/>

| 계층 | 검증 범위 | 핵심 확인 항목 |
| --- | --- | --- |
| **L1 · 초고속 계약 (&lt;30초)** | 문서·링크·앵커 · RPM/픽스처/메트릭 계약 · `git diff --check` | 격리 Python venv + 휠 SHA-256 잠금, 루트·하위 문서 경계 |
| **L2 · 단위 · 통합 · Headless GUI** | C# xUnit 단위·통합 테스트 + `Avalonia.Headless.XUnit` | 서명·리플레이, `AuthorityDisk.Boundary` 크래시 주입, UI 카드·설치 위치·접근성 |
| **L3 · 발행 바이너리 Process E2E** | Windows + Ubuntu `PublishSingleFile` 실프로세스 게이트 | 승격·보존·설치 위치 변경·2-슬롯 자체 업데이트·에디션 경계·nginx 서명 배포 |
| **L4 · 실환경 운영 인수 (T10)** | Docker RHEL 8.4 + 회사 4종 PC 실측 | 비-C 드라이브·권한·화면 배율·트레이·MSI/RPM 설치→업그레이드→재부팅→제거 |

</details>

---

<a id="문서-색인"></a>

## 문서 전체

| 분류 | 주요 문서 |
| --- | --- |
| **시작 · 색인** | [역할별 문서 색인](docs/README.md) · [A~D 전체 흐름](docs/getting-started.md) · [PC 등록](docs/enrollment.md) · [문제 해결](docs/troubleshooting.md) |
| **클라이언트** | [Windows 런처](docs/clients/windows.md) · [Linux portable](docs/clients/linux.md) · [개발자 검증](docs/clients/developer.md) · [관리형 설치](docs/clients/managed.md) |
| **서버 운영** | [서버 설치](docs/operations/server.md) · [회사 서버·런처 업데이트](docs/operations/company-update-guide.md) · [릴리스](docs/operations/release.md) · [프로젝트 표시](docs/operations/project-appearance.md) · [유지보수](docs/operations/maintenance.md) · [운영 인수](docs/operations/operational-acceptance.md) |
| **개발 · 참고** | [회사 로컬 빌드·이관](docs/development/company-release.md) · [빌드·테스트·릴리스](docs/development/build-test-release.md) · [참고 자료(CLI·설정·보안)](docs/reference/README.md) · [도구 색인](tools/README.md) · [검증 이력](docs/archive/README.md) |
