# Linux 운영 명령

등록 계정과 운영 계정을 구분해 작업합니다. 회사용 가이드의 **9장 짧은 명령 모음**도 참고하세요.

## 런처 갱신 대상 확인

Linux 런처 클라이언트의 등록 계정에서 `uedt-linux update`를 실행합니다. 여러 등록이 표시되면 이번에 갱신할 번호를 고릅니다. `uedt-linux setup`은 다음 명령에서 사용할 기본 등록을 저장합니다. 중단 뒤에는 같은 계정과 대상으로 다시 실행합니다. [첫 갱신과 무인 실행](../clients/linux.md#런처-업데이트)

## 설치된 3D 앱 조회

등록한 Linux 런처 클라이언트에서는 `uedt-linux disk status`를 사용합니다. [조회와 판정](../clients/linux.md#허용-배포와-설치-상태-조회)

## 휴대용 런처 제거

등록한 Linux 런처 클라이언트에서는 `uedt-linux uninstall --plan`으로 보존 항목과 경로를 확인합니다. [계획과 적용](../clients/linux.md#제거와-로그-정리)

## 서비스와 런처 갱신

- [사용자 systemd·crond 상태 및 로그](server.md#반영-뒤-빠른-확인)
- [Linux 런처 최초 갱신과 반복 갱신](../clients/linux.md#런처-업데이트)
- [Linux 로그 정리](../clients/linux.md#제거와-로그-정리)

## 그 밖의 운영 명령

- [서버 반영·복구·등록·게시·로그](server.md)
- [사용자 접속·설치 및 문제 해결](../clients/linux.md)
- [짧은 명령, 서버 CLI와 런처 CLI 옵션](../reference/cli.md)
