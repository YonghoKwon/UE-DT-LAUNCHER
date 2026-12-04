# R6-4 시험 안정화

2026-12-04 KST · 기준 `ca6d9573ae46d4d033db6ed7ef077bd215c4c991` · Windows x64, NTFS, .NET SDK 8.0.428

## 원인과 조치

| 시험 | 원인 확인 | 변경 |
| --- | --- | --- |
| `LauncherShortcutTests.ShortcutFailuresRecordTheSameSupportIdAndOnlyTheFixedCodes` | 기존 후보의 CLI 오류 시험 동시 실행 1회차에서 crash JSON이 0개였다. 같은 기준 DLL에서 별도의 `CrashReporter.Report` 호출을 프로세스 공용 `_reporting` 보호 구간 안에 정지시키자 같은 assertion이 실패했다. 호출을 완료한 뒤 같은 시험이 통과했다. 로그 루트는 호출마다 달랐다. | 기존 비병렬 `ProcessAndStorageCollection`에 배치했다. 다른 컬렉션의 in-process CLI 오류와 진단 보고서가 이 시험 실행 중 보고 보호 구간을 점유하는 경합을 없앴다. |
| `AuthorityReadAndAuditTests.G5_EightReadersReadTenThousandConsistentSnapshotsEach` | R4-3 Windows 전체 시험에서 writer의 `AuthorityStore.Commit`에서 호출한 `CheckRoot`가 `Authority directory is missing`을 보고했다. 당시 후보 `d4f53f6`과 이번 기준 사이에서 G5, fixture, `AuthorityStore.cs`는 동일하다. 받은 과거 CI 15개 실행과 이전 실행 시도 2개의 로그에서 G5 시험명을 찾지 못했다. 이번 Windows 기준 50회와 사용자 Temp 전체 실행에서 같은 오류는 재현되지 않았다. | 기존 동시 읽기·쓰기와 검증을 유지했다. 과거 오류의 원인은 미확정이다. |

## 검증 기록

- 기준 Windows Release restore와 build 완료. 빌드 경고·오류 0건.
- 초기 비교 필터의 세 차례 전체 라운드에서 바로가기·CLI·등록 33건과 G5 1건이 매회 통과했다. 등록 시험을 포함하는 실행이 길어져 뒤의 기준 반복은 바로가기·CLI 오류와 G5로 나눴다.
- 별도 출력 폴더에 시험 프로젝트만 빌드한 최초 후보 실행은 참조 DLL이 누락되어 로딩 단계에서 실패했다. 정상 Release 출력의 참조 DLL과 후보 시험 DLL을 함께 둔 실행부터 집계했다. Linux의 첫 예비 실행은 시험 결과 출력이 없어 별도 로그로 보존했다. 전체 시험을 위해 종료한 반복도 완료 횟수에서 제외했다.
- 전체 시험의 최초 임시 루트에서 FTP·보존 시험이 ACL 적용 중 실패했다. 두 로컬 NTFS 볼륨의 고유 시험 하위 디렉터리에서 `MaintenanceStorage.PrivateDirectory`와 같은 owner/DACL 변경을 별도로 확인했다. 데이터 볼륨에서는 `UnauthorizedAccessException`, 시스템 볼륨의 사용자 Temp에서는 성공했다. 첫 실행은 15분 31초에 중단했으며, 그때까지 1,942개 통과, 59개 실패, 건너뜀 0개였다. G4 writer의 제한 시간 초과도 포함한다. 로그·TRX를 보존하고 CI와 같이 사용자 Temp에 새 격리 루트를 만들어 같은 후보로 재검증했다.
- 공식 PowerShell 7.7.0 Windows x64 ZIP의 SHA-256은 `7c74e03b20a75b59715847439d046a6214b1863ee79b187872980f139bb4a05f`를 대조했다. 압축 해제한 경로는 전체 시험 프로세스의 `UE_DT_TEST_POWERSHELL7`에 지정했다.
- Windows Release 빌드는 후보 `f7230081178382027f9d3c1016bae29783b8f37a`와 같은 시험·제품 소스로 경고·오류 0건이었다. 커밋 전에 빌드했기 때문에 DLL의 정보 버전에는 기준 SHA가 찍혀 있다. 사용자 Temp의 새 고정 NTFS 루트에서 전체 2,259개 통과, 실패·건너뜀 0개, 시험 시간 6분 43초였다. 중단된 전체 시험의 TRX SHA-256은 `c85cc50f2264a0f254da679996cdaf635d142b03255c599d06acab08f3b53738`, 사용자 Temp 전체 시험의 TRX SHA-256은 `9248a4cbb1be614aeccf7437b60c0bfece8ff7990de9ec08d1225cfdc47c6fbe`다.
- 해당 시험 DLL의 SHA-256은 `4e2fce6fcaf66c2291da0a56ca70fb6b72882c9308fa8ba126104cbc52995add`다. 전체 시험과 후보 대상 반복에 동일한 DLL을 사용했다.
- 후보 `f7230081178382027f9d3c1016bae29783b8f37a`에서 Windows·Ubuntu CI가 모두 통과했다. [GitHub Actions](https://github.com/YonghoKwon/UE-DT-LAUNCHER/actions/runs/47243472266)

| 반복 시험 | OS·입력 | 통과 | 실패 |
| --- | --- | ---: | ---: |
| 기준 바로가기와 CLI 오류 동시 실행 | Windows, 바로가기 4개와 CLI 오류 시험 | 11개 | 1개 |
| 기준 바로가기 클래스 단독 | Windows, 바로가기 4개 × 50회 | 200개 | 0개 |
| 후보 바로가기 및 동시 보고 후보 시험 | Windows, 바로가기 4개 각각 200회 및 CLI 오류·진단 동반 실행 | 800개 | 0개 |
| 기준 G5 | Windows NTFS, 매회 읽기 스레드 8개가 각 10,000회 조회하고 쓰기 스레드가 동시 커밋 | 50회 | 0회 |
| 후보 G5 | Windows NTFS, 데이터 볼륨 48회와 시스템 볼륨 사용자 Temp 2회 | 50회 | 0회 |
| 후보 G5 | Linux x64 ext4, Windows와 같은 읽기·쓰기와 검증 | 200회 | 0회 |

바로가기 반복의 실행 기록 SHA-256은 `1c6caac4b012eb589980e67031273e32a11e757424780d1ec80f1983e830345e`다. 후보 Linux G5는 `f723008`의 Git 아카이브를 별도 ext4 볼륨에 풀어 SDK 8.0.428로 빌드했다. 빌드 경고·오류 0건, 시험 DLL SHA-256은 `0fdf08917009b825b06f172ca85785c72741fa76d1a7df22c5d470df7513de4c`다. Linux 200회 모두 80,000건의 일관된 조회와 동시 커밋 32–204건을 기록했다. 실행 기록 SHA-256은 `48a519abc0c63109c219384f9096ad7219e635c3460b02aac8bea954ccd70249`다.

Windows G5는 기준과 후보가 각각 매회 80,000건을 조회하고 동시 커밋 36–153건과 23–420건을 각각 기록했다. 사용자 Temp에서 수행한 전체 시험 중 G5는 동시 커밋 402건을 기록했다. Windows 기준과 후보의 반복 로그는 실행별로 보존했다.

G5는 매회 고유 저장소를 만들고 쓰기 스레드가 종료된 뒤 fixture를 정리한다. 과거 스택의 `CheckRoot`는 `Directory.Exists`의 false를 공통 오류로 바꾼다. 재현 시 실패한 상대 하위 디렉터리와 원래 OS 오류를 기록하면 실제 디렉터리 소실, 접근 거부, 공유 위반을 구분할 수 있다.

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

## 정리

Linux 반복 로그를 복사한 뒤 이 작업의 Docker 컨테이너와 볼륨을 제거했다. Windows 임시 폴더의 재귀 삭제 명령은 실행 정책에 의해 차단됐다. 읽기 전용으로 확인한 잔여 용량은 총 739,178,793바이트이며, 전체 경로별 목록은 로컬 `retained-fixtures.csv`에 보존했다.

| 정리 대상 | 바이트 |
| --- | ---: |
| 작업 트리의 `artifacts/r64-local`, `artifacts/r64-verify`, `artifacts/r64-baseline` | 454,550,335 |
| 시험 전용 PowerShell 압축 해제본 | 268,465,905 |
| 충돌 재현용 보조 프로그램의 `bin`, `obj` | 16,142,413 |
| Windows 전체 시험의 임시 루트 2개 및 빈 반복 루트 | 20,140 |
