# 운영 인수

> **이 PC/서버에 맞게 바꿀 값**
>
> 서버 운영 계정·서비스 단위·활성 게시본·서버 JSON과 권위 저장소, 대상 PC의 런처·설정·프로젝트 설치 경로, 증거 저장 폴더를 확인합니다. 승인된 번들·설치본·UE 패키지의 위치와 해시, origin·트랙·시험 계정을 인수 기록에 적습니다.

**서버 운영자 / Linux Bash**. 번들 배치에서는 아래 예시의 활성 링크와 설정 파일을 확인합니다. 수동 배치에서는 실제 서비스 단위와 시작 인수를 `systemctl show <단위> -p FragmentPath -p ExecStart`로 확인합니다. 사용자 systemd 단위에는 `--user`를 추가합니다.

```bash
server_root=/dt
server_config="$server_root/config/server.json"
pwd
id -un
readlink -f -- "$server_root/publish/dt-current"
ls -l -- "$server_config"
findmnt --target "$server_root" -o TARGET,SOURCE,FSTYPE,OPTIONS
```

**PC 담당자 / 실제 실행 계정**. Windows PowerShell에서 `Get-Location`, `Get-PSDrive -PSProvider FileSystem`과 [바로가기 조회](../clients/windows.md#시작과-바로가기)로 런처와 설정을 찾습니다. Linux Bash에서는 `pwd`, `command -v UeDtLauncher`와 [설치 및 설정 경로](../clients/linux.md#설치와-실행)를 확인합니다. 설치한 portable 프로젝트의 경로는 해당 설정으로 `install-location show`를 실행해 확인합니다.

**운영 책임자와 참여 담당자**가 승인된 대상 서버·클라이언트·UE 패키지로 검증하고 결과를 기록합니다. Rocky 합성 시험, Windows Lab, CI, 현장 인수는 각각의 환경과 빌드 기준으로 기록합니다. 신규 배치의 네트워크 정책과 전환은 [병행 종료 승인](server.md#병행-종료와-cutover-승인)에 기록합니다.

## 실행 순서와 판정

1. **서버·PC·보안 담당자 / 도입 전**. 실제 배치 방식, OS·파일시스템, 설치본·번들·UE의 SHA-256, 시험 대상 수·기간, 승인된 주소·권한, 측정 기준, 관리자의 중단·원복 권한을 정합니다.
2. **담당자 / 아래 대상 환경**. 표의 절차에서 승인된 입력으로 명령을 실행하고 증거를 수집합니다. 입력·시각·결과·실패와 미검증을 기록합니다. 실패하면 해당 절차의 확인 단계에서 원인을 식별하고 재시험 여부를 결정합니다.
3. **운영 책임자 / 인수 회의**. T15는 일괄 배포 도구를 채택한 경우에 적용합니다. 그 외 항목의 결과와 남은 수용 판단을 기록합니다. 수치와 회사 정책은 승인 값으로 채우고 합성 결과는 해당 증거로 첨부하세요.

| ID | 담당·실행 위치 | 절차와 필요한 증거 |
|---|---|---|
| T1 | 서버 관리자 / 대상 Linux 서버 | [번들 설치·verify](server.md#번들-설치와-nginx-전환), 재부팅 후 서비스와 공개·loopback Catalog 401 |
| T2 | 보안·서버 관리자 / nginx·OS | 승인된 SELinux·방화벽 정책, 실제 프록시와 incoming 권한, 외부에서 backend 18500 접근 차단, [병행 종료 증거](server.md#병행-종료와-cutover-승인) |
| T3 | 서버 관리자 / 등록 PC와 nginx | 승인된 대형 릴리스의 Range 206, 전체 파일 해시와 실패 요청 기록 |
| T4 | 서버 운영자 / 오프라인 저장소 | [백업·복원](server.md#오프라인-백업과-복원) 검증, 생존 원본 복원 훈련, 전손 재게시 계획과 RPO/RTO |
| T5 | 서버·네트워크 담당 / 대상 망 | 승인된 동시 PC 수, 시도·성공·실패 분모와 p95, 측정 조건 |
| T6 | PC 관리자 / 관리형 PC | Agent 서비스 계정에서 대상 프록시 경유 인증 Catalog |
| T7 | 배포 개발자와 운영자 / PC·서버 | [기본 FTP](release.md#기본-ftp-반입과-게시)의 폴더 이동·동일 작업·승인, 승인된 경로에 한해 [SSH](release.md#ssh-전송)·[서명 HTTP](release.md#선택형-서명-http-업로드) 별도 인수 |
| T8 | PC 관리자 / 등록 표본 | [PC 등록](server.md#등록-프로필과-pc-관리)과 실제 Catalog 인증, 버전 설치 확인 |
| T9 | PC·서버 관리자 / 주소 변경 표본 | 비허용 주소의 거부, 정책 변경 후 연결, 폐기 키의 401과 새 키 연결 |
| T10 | PC 관리자 / 표준 이미지 | [MSI/RPM](../clients/managed.md) 설치·업그레이드·실패 복구·제거·재부팅 후 설정과 데이터 대조 |
| T11 | PC 관리자 / 관리형 표본 | Agent와 런처 버전 불일치 안내, 지원하지 않는 변경 거부 |
| T12 | 보안·PC 담당 / 정책 적용 PC | EDR·백신 적용 상태, 승인된 서명 설치본과 앱의 실제 실행 |
| T13 | PC 관리자 / 격리된 현장 재현 환경 | 승인된 장애 재현(전원·최장 경로·디스크) 후 이전 파일과 데이터 해시 |
| T14 | 배포 개발자 / 실제 UE PC | [Exact 검증](release.md#정확한-버전-검증)과 새 권장판의 UE 실행·사용자 데이터 보호 |
| T15 | IT / 일괄 배포 도구 | 채택한 경우 GPO/SCCM의 대상·성공·실패 결과 |
| T16 | 사용자 대표 / 실사용 화면 | 승인된 해상도·배율, 텍스트 잘림과 필요 시 내레이터 결과 |
| T17 | 사용자 대표 / 파일럿 PC | 범위·기간, 최초/최종 성공의 분자·분모, 문의 건수 |
| T18 | 운영 책임자 / 인계 회의 | 런북 리허설, 업무 소유자, 평문 HTTP 관측·실시간 중계 잔여 위험의 승인 기록 |
| T19 | 서버 관리자 / 서버 Bash | 번들은 `findmnt -no FSTYPE,SOURCE,OPTIONS --target /dt`로 로컬 XFS·쓰기·실행 확인. 별도 수동 배치는 실제 저장소 마운트와 [해당 조건](server.md#배치-방식과-파일시스템) 확인 |

**운영 책임자 / 비공개 인수 기록**에 아래 양식을 복사합니다.

```text
시험 ID / 담당자 / 시각:
환경, 배치 방식, 운영 설정 버전:
번들·클라이언트·UE 버전 및 SHA-256:
입력과 실제 실행 명령 또는 UI 단계:
정상 기준, 관측 결과 및 재현 증거 위치:
대상 수, 최초/최종 성공 수, 실패/미검증 수:
판정, 원복 및 재시험 조건:
```

필요한 경우 저장소 루트에서 설치본 계획을 생성할 수 있습니다. 이 도구는 인수 실행 계획을 만듭니다.

```powershell
# 이 PC에 맞게 바꿀 값은 두 승인 MSI와 새 비공개 출력 디렉터리입니다.
python tools/prepare-company-acceptance.py --platform windows --package C:\Deploy\Launcher.msi --next-package C:\Deploy\Launcher-next.msi --output C:\Deploy\AcceptancePlan
```

```bash
# 이 서버에 맞게 바꿀 값은 두 승인 RPM과 새 비공개 출력 디렉터리입니다.
python3 tools/prepare-company-acceptance.py --platform rhel8 --package /srv/transfer/Launcher.rpm --next-package /srv/transfer/Launcher-next.rpm --output /srv/transfer/AcceptancePlan
```

PC 관리자는 승인된 표준 이미지의 시험 게스트에서 `plan.md`를 순서대로 실행합니다. 입력 해시·서명과 VM 스냅샷을 먼저 대조하세요. 설치·업그레이드·복구마다 서비스 계정, 승인된 credential로 실제 접속, 설정·데이터의 해시와 ACL을 기록합니다.

관리자 승인 후 콘솔에서 재부팅하고 수동 기동 전에 자동 시작을 점검하세요. 제거 후 서비스와 바이너리 제거, 사전에 합의한 데이터 보존을 확인합니다. 어느 단계든 기대 결과와 다르면 적용을 멈추고 비공개 로그와 복구 스냅샷을 확인합니다.

운영 승인은 생성된 계획과 별개로 대상 환경에서 실행한 결과에 근거합니다. 계획 생성이 실패하면 정확한 설치본 이름과 새 출력 경로를 확인하세요.


## GUI 수용 체크리스트

고정한 게시본 SHA·해시, 날짜, Windows 에디션, 화면 폭·배율·테마를 기록합니다. 후보마다 새 표를 만들고 직접 처리한 사례별로 PASS, FAIL, NOT_RUN을 판정합니다.

| 조합 | PASS | FAIL | NOT_RUN |
|---|---:|---:|---:|
| Windows portable 일반 |  |  |  |
| Windows portable 개발자 |  |  |  |
| Windows 관리형 일반 |  |  |  |
| Windows 관리형 개발자 |  |  |  |

| 사례 | 확인 기준 |
|---|---|
| 먼저 설치하고 실행 | 승인 입력으로 설치·실행과 정상 종료 확인. 초기 설정·등록 거절과 재시도 포함 |
| 업데이트·취소·이어받기 | 전송 중 취소, 재개, 설치 후 실행 선택과 기존 파일 보존 확인 |
| 실행 중 보호와 복구 | 실행 중 파일 변경이 거부되고 정상 종료 후 후보 적용·복원·재조회가 가능 |
| 별도 파일과 고객 데이터 | 보관할 자료 및 경로 확인, 적용 전 동의, 보호 범위 안에서 데이터 복구 |
| 연결·권한 실패 | 재조회, 올바른 트랙과 지원 ID, 실패 이후 실행·설정 상태 대조 |
| 화면·키보드 | 화면 배율과 테마, 작은 창, 키보드 포커스, 필요 시 내레이터를 각각 기록 |

게시본의 직접 GUI 검증에는 실제 화면에서 처리한 입력과 결과가 필요합니다. Headless 렌더, 자동화, 합성 서버, 회사에서 실행한 결과를 각각 기록하고 다른 후보의 PASS를 합산하지 않습니다. Windows 공용 PC의 관리자(UAC) 단계, 실제 회사 장비와 UE 앱은 해당 환경의 승인과 실증을 기록해야 수용할 수 있습니다.
