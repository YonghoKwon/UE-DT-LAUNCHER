# 설정 레퍼런스

설정은 실행 주체와 역할에 맞춰 선택합니다. 일반 운영 입력과 실행 순서는 [등록](../operations/server.md#등록-프로필과-pc-관리), [관리형](../clients/managed.md), [서버 설치](../operations/server.md)를 따릅니다. 이 문서의 주소와 이름은 문서용 값입니다.

## 설정 주체와 탐색

| 설정 | 주체·위치 | 키 범위 |
|---|---|---|
| 관리형 Agent 운영 설정 | PC 관리자. Windows `%ProgramData%\UE-DT Launcher\config\launcher.config.json`, Linux `/etc/ue-dt-launcher/launcher.config.json` | 서버 origin, 신뢰·credential·상태/설치 경로와 실행 정책 |
| 관리형 선택 전용 화면 설정 | 사용자 세션. `gui --config` 또는 EXE 옆 `launcher.config.json` | `deploymentMode=managed-agent`, `schemaVersion`, `projectId`, 환경·채널·OS와 버전 선택. 새 개발자용 설정에는 `clientProfile=developer`를 명시합니다. 역할이 없는 기존 파일도 읽습니다. 운영 값과 권한 확인은 Agent 담당입니다. |
| portable 전체 설정 | 등록한 사용자. Windows 기본 마법사는 LocalAppData의 에디션·EXE 경로별 사용자 설정, CLI는 명시한 사용자 소유 경로 | 같은 PC의 사용자 키·URL·신뢰와 로컬 설치/실행 |
| 서버 `server.json` | 서버 운영자. 번들 기본 `/dt/config/server.json` | 파일 권위 루트, origin·listen, 정책·서명키와 요청·보존 옵션 |
| 번들 `dt-setup.conf` | 서버 운영자. 승인 번들의 기본 설정 또는 `--config` | `publicUrl`, `signingKeyId`, `legacyProbe` 등을 운영 설정에 반영 |

GUI는 명시한 `--config`를 우선하고 생략 시 실행 파일 옆 설정을 사용합니다. CLI는 선택한 `--config`를 읽으며 해당 인수가 없으면 지원 명령의 작업 폴더 기본 파일을 사용합니다. GUI 에디션은 실행 파일로 결정합니다. [선택 전용 설정 만들기](../clients/managed.md#보호-설정과-연결-확인)

## 클라이언트 키

| 키 | 값과 제약 |
|---|---|
| `distributionServerUrl` | 승인된 배포 origin. 문서용 기본 예시는 `http://updates.example.com`. 등록·서명·허용 호스트와 동일한 origin을 사용합니다. |
| `projectId/environment/channel/targetPlatform` | 해당 PC가 허용받은 선택. 기본 `prod/stable`과 현재 OS에 맞는 플랫폼. |
| `versionPolicy/requestedVersion` | `versionPolicy`는 `latest` 또는 `exact`. exact에는 `requestedVersion`이 필요합니다. 권한은 서버가 판정합니다. |
| `installDir/stateRootDir` | 관리형은 Agent, portable은 사용자 소유 루트. 정확한 선택별 설치와 상태를 관리합니다. [Windows 설치 위치 선택](../clients/windows.md#프로젝트-설치-위치) 또는 [Linux 설치 위치 명령](../clients/linux.md#설치-위치-변경)으로 첫 설치 위치를 설정하거나 이미 설치한 배포를 새 위치에 다시 설치할 수 있습니다. |
| `portableInstallLocations` | Windows·Linux portable의 전환 완료 기록. 런처가 선택한 배포별 경로와 상태 세대를 함께 저장합니다. 기존 파일에 이 값이 없으면 `installDir` 및 `stateRootDir`의 기존 경로 계산을 사용합니다. |
| `portableInstallLocations[*].newInstallOnly` | Windows 긴 경로 확인 후 저장한 새 설치 위치 표시. 저장된 경로는 해당 서명 배포에 적용됩니다. 설치 완료 전에는 다시 실행해도 잠금 아래 대상 폴더와 기존 파일을 확인합니다. 같은 프로젝트·환경·채널·플랫폼의 새 버전에서 기본 경로가 길면 이전에 승인한 기본 폴더와 새 버전 경로를 다시 검사합니다. |
| `portableInstallLocations["simple/<프로젝트>/<플랫폼>"]` | 단순 폴더 선택 기록. `installDirectory`는 절대 폴더 경로, `generation`은 런처가 관리하는 세대입니다. Windows 설정과 `install-location set --layout simple`에서 변경합니다. |
| `portableShortInstallRoot` | 새 portable 등록의 짧은 설치 기본 폴더. 이 값과 별도 구조 선택이 없는 기존 설정은 버전별 구조를 사용합니다. |
| `portableInstallLocations["short/track/<프로젝트>/<환경>/<채널>/<플랫폼>"]` | 트랙별 짧은 위치와 세대 기록. `install-location set --layout short`로 선택합니다. |
| `portableInstallLayouts` | 명시적으로 선택한 트랙별 버전 구조와 설치 루트. |
| `portableServiceStateGenerations` | Windows portable 재설치에서 기존 무인 서비스 상태가 확인된 경우 런처가 새 트랙 상태 세대를 함께 저장합니다. |
| `security.credentialName`, `allowedDownloadHosts`, `trustedSigningKeys` | 키 저장 이름, 허용 호스트, 서명 ID와 공개키 경로. 요청 인증키와 배포 서명키는 역할이 다릅니다. |
| `security.maxManifestBytes` | 클라이언트 기본 32 MiB. 명시된 기존 값은 유지합니다. |
| `security.maxSingleFileBytes/maxTotalDownloadBytes` | 기본 64 GiB/512 GiB. 추가 `packages` 항목마다 개별 상한을 적용하고, 패키지와 Manifest 파일을 합쳐 총 다운로드 상한을 확인합니다. 패키지 URL은 절대 HTTP(S) 주소이며 클라이언트의 전송 정책을 따릅니다. 선택 패키지가 검증에 실패하면 해당 패키지를 건너뜁니다. |
| `security.sevenZipExecutablePath` | 기본 미설정. 7z 패키지가 필요한 경우 관리자가 설치한 실제 `7z`, `7zz`, `7za` 실행 파일의 절대 경로를 지정합니다. Windows에서는 `.exe` 파일을 지정합니다. |
| `performance.downloadConcurrency/hashConcurrency` | 기본 2/2, 허용 1~8 및 1~4. |
| `performance.reusePreviousInstallations` | 기본 true. 정상 과거 설치의 파일을 복사하고 Manifest 해시로 검증합니다. |
| `performance.resumeCacheBytes` | portable 누락/null은 4 GiB, 0은 비활성. 관리형은 Agent 설정에서 양수 예산을 지정합니다. |
| `scheduledCheck.enabled/intervalSeconds` | 기본 비활성, 켠 경우 명시 간격 필요. 예약 점검은 조회합니다. |
| `runtimeData.enabled/adapter/policy/rootDirectory` | schema 3의 선택형 `unreal-engine/per-user-per-release`. 루트는 생략 가능하며 명시할 경우 절대 경로입니다. 실제 실행 사용자별 데이터와 로그를 검증합니다. |
| `launchGraceSeconds` | portable에서 한 번 실행할 때 프로세스와 후손이 살아 있는지 관찰하는 초 단위 값. 기본 3초, 허용 1~15초. 서비스는 별도의 `serviceMode.startupGraceSeconds`를 사용합니다. |

사용자별 runtime 데이터의 기본 루트는 Windows `%LOCALAPPDATA%/UE-DT Launcher/RuntimeData`, Linux `$XDG_DATA_HOME/UE-DT Launcher/RuntimeData`(기본 상위 `~/.local/share`)입니다. 기존 `-UserDir`·`-abslog` 충돌이나 보호 경로 중첩은 시작 전에 거부합니다. [구현 계약](../development/engineering-contracts.md#ue-사용자-데이터)

### 로그와 시각

실행 시도 로그는 Windows의 `%LOCALAPPDATA%` 또는 Linux의 `$XDG_DATA_HOME`(기본 `~/.local/share`) 아래 `UE-DT Launcher/RuntimeAttempts/<attempt>.log`에 저장합니다. 이 로그는 실행 결과, 현지 시각과 UTC, 표준 오류 마지막 16 KiB에서 마스킹한 내용을 담습니다. UE 로그는 위 `RuntimeData` 경로에서 확인하세요.

시간대가 다른 장비의 이벤트는 UTC로 맞춰 확인하세요. 일일 텍스트 로그와 실행 시도 텍스트에는 현지 시각·오프셋과 UTC를 함께 표시합니다. 일일 JSONL을 읽는 자동화는 `timestampUtc`를 사용합니다.

프로젝트별 로컬 `projects[].displayName/heroPath/thumbnailPath/sortOrder/isPinned`은 화면에서 사용합니다. 경로는 화면 설정 파일 기준이며 서버 정보와 릴리스 값이 우선합니다. [표시 설정](../operations/server.md#프로젝트-이름과-이미지)

## 서버 키

| 키 | 값과 제약 |
|---|---|
| `root/listenUrl/publicUrl` | 운영 권위 저장소·백엔드 바인딩·클라이언트 origin. 번들은 `/dt/store`와 백엔드 loopback `127.0.0.1:18500`을 사용합니다. |
| `authenticationMode` | 기존 HTTPS/Bearer 또는 schema 3의 `request-signature-v1`. [인증과 요청 서명](security.md) |
| `intakeWorkers` | 기본 1, 허용 1 또는 2. 제한된 스캔 큐와 수동 승인. |
| `maxApiRequestsPerSecond/maxConcurrentDownloads` | null이 기본. 명시 양수에서만 전체 요청률 또는 파일 동시 전송 한도를 켭니다. |
| `httpUploads.enabled` | 기본 false. 켠 경우 승인된 프록시·스키마·권한 조합이 필요합니다. [서명 HTTP](../operations/release.md#선택형-서명-http-업로드) |
| `releaseRetention.maxReleasesPerTrack/archiveDays/projects` | 기본 10개/7일. 프로젝트별 필드 덮어쓰기를 지원하며 0개는 무제한, 0일은 계획을 즉시 만들 수 있는 상태입니다. [수명주기](../operations/server.md#공개-릴리스-보관과-기간-만료) |

[클라이언트 예시](../../examples/configs) · [설정 생성·확인 명령](cli.md) · [서버 계약](../development/engineering-contracts.md)
