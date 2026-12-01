# Windows 개발자 런처

**배포 개발자 / Windows x64 PC**. 승인된 developer portable ZIP 또는 Developer MSI의 `UeDtLauncher.Developer.exe`를 사용합니다. Developer ZIP에는 실행 감독에 쓰이는 일반 런처도 들어 있습니다. 최초 교체 시 둘을 함께 배치하고 기존 설정을 보존하세요. [등록](../enrollment.md#portable-등록)에 사용할 developer 프로필과 검증할 프로젝트·환경·채널의 권한을 받습니다.

```powershell
.\UeDtLauncher.Developer.exe --build-info | Out-Host
.\UeDtLauncher.Developer.exe gui --config .\launcher.config.json
```

빌드 정보의 에디션과 구성을 확인합니다. 화면에 필요한 기능이 없으면 실제 실행 파일과 설정 경로를 먼저 확인하세요.

## 정확한 버전 검증

1. 운영자에게 게시된 릴리스 ID 및 정확한 프로젝트·환경·채널·OS·버전을 받습니다.
2. 개발자 화면에서 프로젝트와 환경·채널을 고릅니다. **버전 목록**에서 버전 행을 선택하면 `exact`로 고정됩니다. **선택한 배포**와 **이 선택의 설치 상태**에서 대상 및 상태를 확인하세요.
3. 설치가 필요한 경우 **업데이트**로 설치합니다. 해당 버전의 **실행** 확인창에서 대상 값을 다시 비교하고, 실행된 UE 앱의 시작·대표 동작·정상 종료를 확인합니다. 런처의 완료 표시 뒤 실제 UE 결과를 기록하세요.
4. 검증한 대상과 결과를 운영자에게 전달합니다. 이어지는 [승격](../operations/release.md#검증-후-승격)은 운영자가 결정합니다.

허용된 미승격판도 exact에 표시될 수 있습니다. 버전이 없다면 승인 상태, PC grant, 빌드 대상 OS와 트랙을 확인합니다. 늦게 도착한 목록 결과로 확인한 버전을 바꾸지 않습니다.

그림은 이전 합성 개발자 화면 예시이며 캡처 파일 도입 커밋은 `f55f31c`입니다.

![개발자 런처 예시](../images/launcher-developer.png)

## 복구와 지원

**개발자 / 같은 PC와 exact 선택**에서 작업합니다. **검증/복구**는 서명된 Manifest에 따라 파일을 다시 검증·적용합니다. **롤백**은 해당 설치의 backup preview를 확인하고 복원하는 작업입니다. 별도로 설치된 이전 판을 쓰려면 **버전 목록**에서 그 판을 직접 선택하세요. 실행 중이거나 상태가 불명확하면 변경이 차단됩니다. 작업 기록과 지원 ID를 복사한 뒤 [증상별 조치](../troubleshooting.md)를 확인합니다.
