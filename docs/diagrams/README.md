# 구성도와 흐름도

정적 그림은 각 역할 문서에서 볼 수 있습니다. 설명용 HTML을 다시 만들면 인터넷 연결 없이 요소를 선택해 설명과 연결을 확인할 수 있습니다.

| 그림 | 업무 문서 | 원본 정의 |
|---|---|---|
| 전체 구성 | [README](../../README.md#구성과-배포-흐름) | [정의](overview.json) |
| 3D 앱 배포 | [README](../../README.md#3d-앱이-사용자-pc에-닿기까지) · [UE 패키지 개발](../operations/release.md) | [정의](deploy.json) |
| PC 등록과 승인 | [Windows 등록](../clients/windows.md#등록과-승인-순서) | [정의](enrollment.json) |
| 배포 확인 과정 | [README](../../README.md#안전하게-배포되는-이유) · [보안](../reference/security.md) | [정의](delivery-checks.json) |
| 런처 자체 업데이트 | [Linux 런처 업데이트](../clients/linux.md#런처-업데이트) | [정의](launcher-update.json) |
| 서버 업데이트와 복구 | [서버 운영](../operations/server.md#업데이트와-원복) | [정의](server-update.json) |
| 회사 로컬 빌드와 반영 | [README](../../README.md#회사-로컬-빌드와-반영) · [개발 PC 안내](../development/company-release.md) | [정의](company-build.json) |

## 그림 다시 만들기

정의 파일은 이 폴더의 JSON입니다. 좁은 화면용 정의는 파일 이름이 `-phone.json`으로 끝납니다. 같은 구성과 순서를 세로로 배치합니다.

1. 공개 [Archify v3.3.5](https://github.com/tt-a1i/archify/tree/v3.3.5)를 별도 폴더에 준비하고 커밋이 `9045d28304f325409b5170198633bb653fc203b9`인지 확인합니다. Python 3.11 이상, Node.js 22 이상과 로컬 Chrome 또는 Chromium을 사용합니다. 300KB를 넘는 PNG는 Pillow로 최적화합니다.
2. 저장소 루트에서 `python docs/diagrams/render.py --archify <Archify 경로> --chrome <Chromium 경로>`를 실행합니다. 기본 출력은 이 폴더의 PNG입니다. PNG를 다른 폴더에 둘 때는 `--output <PNG 폴더>`를 지정합니다.
3. 설명용 HTML도 만들려면 `--html-output <저장소 밖 HTML 폴더>`를 추가합니다. 도구는 업데이트 조회를 끈 상태에서 `finalize --quality showcase`와 로컬 SVG 내보내기, 오프라인 PNG 렌더를 수행합니다. [그림의 색과 배경](theme.css)은 HTML과 PNG에 함께 적용합니다.
4. 밝은 화면, 어두운 화면, 세로판과 역할 문서의 대체 텍스트를 확인합니다. HTML을 생성했다면 출력 폴더에서 브라우저로 엽니다.

텍스트 크기는 GitHub 브랜치 페이지에서 측정한 본문 폭인 데스크톱 838px과 휴대폰 326px에서 제목 14px, 설명 12px 이상을 기준으로 확인합니다.

[제3자 고지](NOTICE.md)

글꼴은 Noto Sans KR의 한국어 문자를 포함한 로컬 부분 글꼴입니다. 원본은 Google Fonts 커밋 `b38c5c93af322c45f633e17ac440ec1e6c94d489`의 `ofl/notosanskr`에 있습니다. 글꼴을 재생성하려면 정의 파일, Archify의 `ko.json`과 `capture.mjs`에서 사용한 문자를 모아 `fontTools subset`의 `--text-file`과 `--flavor=woff2`로 저장합니다. 이 글꼴은 HTML에 포함됩니다.
