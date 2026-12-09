# 처음 시작하기

이 문서는 서버를 처음 준비하는 운영자, UE 패키지를 배포하는 개발자, DT 앱을 사용하는 사람의 업무 순서를 설명합니다. 기본 예시는 FTP 반입, 요청 서명 PC 등록, `prod/stable` Shipping 배포입니다. 현장에 적용할 계정·주소·권한·승인된 산출물은 운영 담당자에게 확인하세요.

> **이 PC에 맞게 바꿀 값**
>
> 승인된 패키지·해시, 운영 origin·트랙, 서버 마운트, PC의 런처·설정·설치 경로를 준비합니다. Windows는 `Get-Location`과 `Get-PSDrive -PSProvider FileSystem`, Linux는 `pwd`와 `findmnt --target <경로>`로 확인합니다.

## A. 최초 준비

| 담당·실행 위치 | 입력과 조치 | 정상 결과 또는 다음 확인 |
|---|---|---|
| 서버 운영자 / Linux 서버 Bash | 승인 번들·해시·설치 설정으로 [서버 설치](operations/server.md#번들-설치와-nginx-전환) | 설치 검사와 공개 Catalog의 미인증 401 확인. 실패하면 preflight와 nginx 인계 결과 확인 |
| PC 관리자와 사용자 / Windows 또는 Linux | [PC 등록](enrollment.md), [Windows portable](clients/windows.md), [Linux portable](clients/linux.md) 또는 [관리형](clients/managed.md) 중 승인된 구성을 준비 | 등록한 키·트랙으로 서명된 Catalog 조회. 관리형은 Agent 상태까지 확인 |

승인 자산과 함께 받은 [반영 가이드](operations/company-update-guide.md)의 2·4·6장으로 새 서버와 portable PC를 준비합니다. Linux에서 수동으로 배포한 앱은 4장의 전환 절차로 넘겨받습니다.

## B. 새 버전 배포

서버와 이미 등록된 PC의 런처 자체는 [반영 가이드](operations/company-update-guide.md) 1·3·5장을 사용합니다. 각 PC의 활성 빌드와 온라인 연결은 해당 장비에서 한 줄로 확인합니다. UE 프로젝트의 새 버전을 올릴 때는 가이드 8장과 아래 순서를 사용합니다.

| 담당·실행 위치 | 입력과 조치 | 정상 결과 또는 다음 확인 |
|---|---|---|
| 배포 개발자 / Windows PowerShell 또는 Linux PC | [패키지 준비](operations/release.md#패키지-준비) → [FTP 반입](operations/release.md#기본-ftp-반입과-게시) 또는 승인된 [SSH](operations/release.md#ssh-전송)·[서명 HTTP](operations/release.md#선택형-서명-http-업로드) | ZIP과 외부 `release.json`이 함께 도착. 실패 시 전송 출력과 작업 ID 확인 |
| 서버 운영자 / Linux 서버 Bash | [비공개 검사 후 승인](operations/release.md#기본-ftp-반입과-게시) | `published`, 권장판은 유지. `failed`면 작업 상세와 보존 자료 확인 |
| 개발자 / 등록한 Windows 개발자 런처 | [exact로 설치·실행](clients/developer.md#정확한-버전-검증), 실행 결과를 운영자에게 전달 | 프로젝트·트랙·OS·버전과 실제 UE 동작 확인 |
| 서버 운영자 / Linux 서버 Bash | [별도 승격](operations/release.md#검증-후-승격) | 해당 트랙의 다음 조회에서 권한별 권장판 갱신. revision 충돌 시 다시 조회 |

## C. 사용자 실행

Windows 일반판에서는 [사용자 안내](clients/windows.md#설치와-실행)에 따라 **설치** 또는 **업데이트**를 마친 뒤 **실행**을 선택합니다. Linux portable에서는 [CLI 실행](clients/linux.md#설치와-실행)으로 동일 트랙을 조회하고 준비합니다. 관리형의 설치는 Agent가 담당하고 앱은 사용자 세션에서 실행합니다. 권장판이 미지정이면 운영자에게 승격 여부를 문의하세요.

## D. 문제 해결

[증상별 확인](troubleshooting.md)에서 사용자가 볼 수 있는 상태와 관리자 조치를 확인합니다. 지원 ID와 대상 버전을 함께 전달하세요. 서버 접수·인증·저장 상태는 [운영 인수](operations/operational-acceptance.md)와 [유지보수](operations/maintenance.md)에서 확인합니다.
