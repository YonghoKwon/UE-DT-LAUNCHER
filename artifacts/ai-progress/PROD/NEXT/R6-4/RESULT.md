# R6-4 시험 안정화

2026-12-04 KST · 기준 `ca6d9573ae46d4d033db6ed7ef077bd215c4c991` · Windows x64, NTFS, .NET SDK 8.0.428

## 원인과 조치

| 시험 | 원인 확인 | 변경 |
| --- | --- | --- |
| `LauncherShortcutTests.ShortcutFailuresRecordTheSameSupportIdAndOnlyTheFixedCodes` | 기존 후보의 CLI 오류 시험 동시 실행 1회차에서 crash JSON이 0개였다. 같은 기준 DLL에서 별도의 `CrashReporter.Report` 호출을 프로세스 공용 `_reporting` 보호 구간 안에 정지시키자 같은 assertion이 실패했다. 호출을 완료한 뒤 같은 시험이 통과했다. 로그 루트는 호출마다 달랐다. | 기존 비병렬 `ProcessAndStorageCollection`에 배치했다. 다른 컬렉션의 in-process CLI 오류와 진단 보고서가 이 시험 실행 중 보고 보호 구간을 점유하는 경합을 없앴다. |
| `AuthorityReadAndAuditTests.G5_EightReadersReadTenThousandConsistentSnapshotsEach` | R4-3의 Windows 전체 시험에서 writer의 `Commit → CheckRoot`가 `Authority directory is missing`을 반환했다. 당시 실패는 snapshot 값 불일치, 최소 커밋 수, 읽기 관측 수 assertion에서 발생하지 않았다. 이번 기준과 후보 반복을 진행한다. | 원인을 확인한 뒤 시험 변경 여부를 판단한다. |

## 검증 기록

- 기준 Windows Release restore와 build 완료. 빌드 경고·오류 0건.
- 초기 비교 필터의 세 차례 전체 라운드에서 바로가기·CLI·등록 33건과 G5 1건이 매회 통과했다. 등록 시험을 포함하는 실행이 길어져 뒤의 기준 반복은 바로가기·CLI 오류와 G5로 나눴다.
- 별도 출력 폴더에 시험 프로젝트만 빌드한 최초 후보 실행은 참조 DLL이 누락되어 로딩 단계에서 실패했다. 정상 Release 출력의 참조 DLL과 후보 시험 DLL을 함께 둔 실행부터 반복 결과에 집계한다.
- 전체 시험의 최초 임시 루트에서 FTP·보존 시험이 ACL 적용 중 실패했다. 두 로컬 NTFS 볼륨의 고유 시험 하위 디렉터리에서 `MaintenanceStorage.PrivateDirectory`와 같은 owner/DACL 변경을 별도로 확인했다. 데이터 볼륨에서는 `UnauthorizedAccessException`, 시스템 볼륨의 사용자 Temp에서는 성공했다. 첫 실행 결과를 보존하고, CI와 같이 사용자 Temp에 새 격리 루트를 만들어 재검증한다.
- 공식 PowerShell 7.7.0 Windows x64 ZIP의 SHA-256은 `7c74e03b20a75b59715847439d046a6214b1863ee79b187872980f139bb4a05f`를 대조했다. 압축 해제한 경로는 전체 시험 프로세스의 `UE_DT_TEST_POWERSHELL7`에 지정했다.

## 변경 전후 검증 강도

| 항목 | 점검 결과 |
| --- | --- |
| 기대값·검증 항목 | 기존 assertion, 입력, OS 분기, 실행 수 유지. 변경한 기대값 0건. |
| 경로 비교·프로필 선택 결속 | 임시 Desktop·Programs의 대상, 인수, 작업 폴더 및 프로필 전환 검증을 그대로 실행한다. |
| 경합 | xUnit 컬렉션이 시험 간 보고 경합을 격리한다. 제품의 보고 동작과 G5의 저장소 읽기·쓰기 경합을 바꾸는 패치는 없다. |
| 실패 시 이전 파일 보존 | 기존 링크 바이트 비교 및 충돌·부분 실패 검사 유지. |
| 비밀 노출 | 고정 실패 코드 및 두 줄의 동일 지원 ID 검증 유지. 합성 로그와 TRX는 로컬에 보관한다. |
| 이전 설정·상태 호환 | 기존 레거시 바로가기 이관·사용자 편집 링크 보존 검증 유지. 제품 파일과 저장 형식 변경 0건. |

## 문서 반영 메모

시험 간 실행 순서만 바꿨다. 사용자 동작·명령·문구가 바뀌지 않아 R6-5에서 반영할 항목은 없다.
