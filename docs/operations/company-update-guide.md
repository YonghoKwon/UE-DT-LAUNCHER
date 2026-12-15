# 회사 서버와 런처 반영 안내

회사 장비에 적용할 때는 승인된 릴리스와 함께 받은 `UPDATE-GUIDE-<버전>.md`를 사용합니다. 공개 가이드의 **회사 값** 표를 채운 뒤 같은 릴리스가 가리키는 변환 도구에서 `COMPANY-UPDATE-<버전>.md`를 생성합니다. 배포 담당자는 가이드와 함께 승인된 자산 및 해시를 전달합니다.

| 작업 | 1.2.4 회사 가이드 |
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

가이드 1장에서 서버 파일 6개를 `~/uedt-upload`에 모읍니다. 1.2.3 운영 계정에서는 승인 코드로 `uedt-server update --code <코드>`를 실행합니다. [서버 업데이트와 원복](server.md#업데이트와-원복)

## Linux와 Windows 런처 확인

1.2.3 Linux PC는 등록 계정에서 `uedt-linux update`를 실행합니다. [Linux 업데이트](../clients/linux.md#런처-업데이트)와 [Windows 업데이트](../clients/windows.md#런처-업데이트)에서 현재 버전을 확인합니다.

## Linux 런처 로그 정리

가이드 9장의 Linux `log clean` 명령을 사용합니다. [Linux 제거와 로그 정리](../clients/linux.md#제거와-로그-정리)에서 보존 항목을 확인합니다.

<a id="자동-업데이트-실패-시-직접-교체"></a>

## 업데이트 실패 후 확인

Windows 1.2.3에서 1.2.4 첫 시작이 실패한 경우 승인된 반영 가이드 7장의 세 줄을 사용합니다. 화면에서 되돌릴 수 있으면 [업데이트 실패 후 확인](../clients/windows-support.md#업데이트-실패-후-확인)을 사용합니다. Linux 권한 오류는 가이드 3장의 경로 확인과 권한 복구 블록을 확인합니다. 실행 파일이나 승인 기록을 직접 교체하지 않습니다.
