# 구성도와 흐름도

브라우저에서 직접 볼 그림은 각 역할 문서에 있습니다. 아래 HTML은 GitHub에서 미리 보기를 제공하지 않습니다. 파일을 내려받아 브라우저에서 열면 인터넷 없이 확대하고, 요소를 선택해 설명과 연결을 보고, 밝기와 저장 형식을 고를 수 있습니다.

| 그림 | 업무 문서 | 내려받아 열기 |
|---|---|---|
| 전체 구성 | [README](../../README.md#구성과-배포-흐름) | [전체 구성 HTML](overview.html) |
| 3D 앱 배포 | [UE 패키지 개발](../operations/release.md) | [앱 배포 HTML](deploy.html) |
| PC 등록과 승인 | [Windows 등록](../clients/windows.md#시작과-바로가기) | [PC 등록 HTML](enrollment.html) |
| 런처 자체 업데이트 | [Linux 런처 업데이트](../clients/linux.md#런처-업데이트) | [런처 업데이트 HTML](launcher-update.html) |
| 서버 업데이트와 복구 | [서버 운영](../operations/server.md#업데이트와-원복) | [서버 업데이트 HTML](server-update.html) |

## 그림 다시 만들기

정의 파일은 이 폴더의 JSON입니다. 좁은 화면용 정의는 파일 이름이 `-phone.json`으로 끝납니다. 같은 구성과 순서를 세로로 배치합니다.

1. 공개 [Archify v3.3.5](https://github.com/tt-a1i/archify/tree/v3.3.5)를 별도 폴더에 준비하고 커밋이 `9045d28304f325409b5170198633bb653fc203b9`인지 확인합니다. Python 3.11 이상, Node.js 22 이상과 로컬 Chrome 또는 Chromium을 사용합니다. 300KB를 넘는 PNG는 Pillow로 최적화합니다.
2. 저장소 루트에서 `python docs/diagrams/render.py --archify <Archify 경로> --chrome <Chromium 경로>`를 실행합니다. 새 출력 위치를 지정하려면 `--output <새 폴더>`를 사용합니다. 도구는 업데이트 조회를 끄고 `finalize --quality showcase`, 로컬 SVG 내보내기, 오프라인 PNG 렌더를 실행합니다.
3. 렌더 결과의 밝은 화면, 어두운 화면과 세로판을 확인합니다. 역할 문서의 대체 텍스트와 명령·단계 이름도 함께 확인합니다.

[제3자 고지](NOTICE.md)

글꼴은 Noto Sans KR의 한국어 문자를 포함한 로컬 부분 글꼴입니다. 원본은 Google Fonts의 커밋 b38c5c93af322c45f633e17ac440ec1e6c94d489에 있는 ofl/notosanskr 입니다. 문구를 바꾸고 글꼴을 재생성하려면 정의 파일, Archify의 ko.json과 capture.mjs에서 사용한 문자를 모아 fontTools subset의 --text-file과 --flavor=woff2로 저장합니다. 원본 글꼴을 호출하는 네트워크 요청 없이 HTML에 포함합니다.
