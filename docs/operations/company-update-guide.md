# 회사 서버와 런처 반영 안내

갱신 기준은 **1.2.4 → 1.2.5**입니다. 기존 서버를 반영한 뒤 Linux와 Windows의 활성 런처 버전을 확인합니다.

- 회사 로컬 빌드에서는 출력 폴더의 `COMPANY-UPDATE-<버전>.md`와 `server-upload`를 사용합니다. [회사 로컬 빌드](../development/company-release.md#회사-개발-pc에서-빌드와-가이드-만들기)
- 공개 Release에서는 같은 묶음의 `UPDATE-GUIDE-<버전>.md`에서 **회사 값**을 채우고, 안내된 변환 도구로 회사용 가이드를 만듭니다.

명령 바로 위 장비와 첫 줄 주석의 계정을 대조합니다. SSH에서 장비 역할·호스트명·계정을 확인하고, 출력은 장비·마지막 결과 한 줄·로그 경로를 기록합니다.

| 작업 | 회사 가이드 |
|---|---|
| 기존 패키징 서버·Linux·Windows 갱신 | 1장 → 3장 → 5장 |
| 패키징 서버·Linux·Windows 최초 설치 | 해당 장비의 2장, 4장 또는 6장 |
| 실행 전 주의사항·지원 확인 | 7장 |
| 새 3D 앱 등록·게시·승격 | 8장 |
| 짧은 명령과 로그 정리 | 9장 |
| 런처 제거와 서버·앱 권장판 복구 | 10장 |

| 필요한 작업 | 기준 문서 |
|---|---|
| 회사 반영 가이드의 공개 양식 | [반영 가이드 템플릿](../../packaging/company-rollout.md) |
| 개발자 PC에서 가이드와 릴리스 생성 | [회사 로컬 빌드·이관](../development/company-release.md) |
| 서버 운영과 복구 | [배포 서버 운영](server.md) |
| Windows 일반 PC | [Windows 사용자](../clients/windows.md) |
| Linux PC | [Linux 담당자](../clients/linux.md) |

## 서버 한 줄 반영

가이드 1장에서 서버 파일 6개를 `~/uedt-upload`에 모읍니다. 패키징 서버 운영 계정에서 승인 코드로 `uedt-server update --code <코드>`를 실행합니다. [서버 업데이트와 원복](server.md#업데이트와-원복)

## Linux와 Windows 런처 확인

Linux 스트리밍 서버의 등록 계정에서 `uedt-linux update`를 실행합니다. [Linux 업데이트](../clients/linux.md#런처-업데이트)와 [Windows 업데이트](../clients/windows.md#런처-업데이트)에서 현재 버전을 확인합니다.

Linux에서 **등록된 런처가 여러 개 있습니다**라는 안내가 나온 경우에만 `uedt-linux setup`으로 기존 갱신 대상을 고릅니다. 신규 Linux는 4장의 등록 완료 뒤 필요한 경우 위치를 바꾸고 `uedt-linux run --no-launch`와 `uedt-linux location show`로 가동계 반영을 마칩니다. Windows 3D 앱 삭제의 작업 대기·복구 안내는 가이드 7장과 10장을 확인합니다.

## Linux 런처 로그 정리

가이드 9장의 Linux `log clean` 명령을 사용합니다. [Linux 제거와 로그 정리](../clients/linux.md#제거와-로그-정리)에서 보존 항목을 확인합니다.

<a id="자동-업데이트-실패-시-직접-교체"></a>

## 업데이트 실패 후 확인

화면에서 되돌릴 수 있으면 [업데이트 실패 후 확인](../clients/windows-support.md#업데이트-실패-후-확인)을 사용합니다. Linux 권한 오류는 가이드 3장의 경로 확인과 권한 복구 블록을 확인합니다. 실행 파일이나 승인 기록을 직접 교체하지 않습니다.
