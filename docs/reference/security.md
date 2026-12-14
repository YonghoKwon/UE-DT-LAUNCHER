# 배포 보안 경계

## 요청 인증과 전송

| 방식 | 전제와 보호 | 운영 절차 |
|---|---|---|
| HTTPS/Bearer | TLS의 서버 인증과 전송 암호화, 관리되는 Bearer 토큰 및 IP/CIDR·릴리스 grant | 기존 승인된 설정을 유지합니다. [설정](configuration.md#설정-주체와-탐색) |
| schema 3 요청 서명 | 별도 `.keycred`의 PC 개인키, 짧은 challenge와 요청별 nonce, 등록키·IP/CIDR·릴리스 grant. HTTP 본문은 평문이며 승인된 네트워크 범위와 [병행 종료 검증](../operations/server.md#병행-종료와-cutover-승인)을 따릅니다. | [PC 등록](../operations/server.md#등록-프로필과-pc-관리) |
| 선택형 서명 HTTP 업로드 | 정확한 릴리스 grant와 별도 upload grant, 요청 본문 해시 결속. 운영자의 TTY 승인과 별도 승격이 뒤따릅니다. | [업로드](../operations/release.md#선택형-서명-http-업로드) |

nginx는 백엔드 loopback 경로로 프록시합니다. 서버는 loopback peer에서 신뢰하는 단일 주소 헤더만 사용하며 nginx가 그 헤더를 덮어씁니다. 외부 18500 접근과 공개 정적 우회를 차단합니다. 등록의 서버 관측 주소는 참고값이며 허용 IP/CIDR은 별도 확인합니다. [설치와 인수](../operations/server.md#번들-설치와-nginx-전환)

## 신뢰와 권한

- 요청 개인키는 실행하는 PC 사용자 또는 서비스의 보호 저장소에 둡니다. 등록 전달물의 공개키와 배포 서명 공개키를 독립적인 신뢰 경로로 확인합니다. 관리형 GUI에 Agent의 키·토큰을 공유하지 않습니다.
- 목록, Manifest, 이미지, 파일·Range는 매 요청마다 인증과 주소·권한을 검증합니다. PC는 Catalog의 서명과 실제 요청 결속, 순번·origin을 확인하고 대상 Manifest 서명·파일 해시·경로를 검증합니다.
- 승인과 승격의 권한은 운영자가 행사합니다. 추천판은 같은 트랙의 허용된 승격 이력에서 결정합니다. 개발자 에디션도 서버 grant를 적용합니다.
- 키·토큰은 관리 ID와 비밀을 구분합니다. 명시된 만료와 폐기를 감사와 함께 기록합니다. 새 키의 연결 확인 후 이전 키를 폐기합니다. [키 수명과 PC 주소](../operations/server.md#등록-프로필과-pc-관리)
- 요청 제한은 설정에 따라 사용합니다. 429 응답의 대기는 제한 범위에서 이루어지고 재시도마다 새 challenge와 nonce를 사용합니다. [오류 확인](../troubleshooting.md#연결과-권한)
- 서명 다운로드의 릴리스 누락과 grant 거부는 유효한 nonce를 소비한 뒤 감사에 기록하고 403을 반환합니다. 소비한 nonce를 다시 제출하면 401이 반환되며 같은 거부 감사가 추가되지 않습니다. 정책 파일을 읽거나 검증할 수 없을 때는 nonce 소비 전에 503을 반환합니다.
- 서명 Catalog의 `minimumLauncherVersion`은 런처 빌드의 정보 버전에서 숫자 부분을 비교합니다. `1.2.3`, `1.2.3+SHA`, `1.2.3-unsigned-dev`는 이 검사에서 버전 1.2.3으로 비교됩니다.

## 보존과 진단

Doctor와 크래시 JSON의 `launcherVersion`은 해당 구성 요소의 빌드 정보 버전입니다. Agent에 연결할 수 없으면 Doctor는 문의한 런처의 빌드 버전을 기록합니다.

서명 개인키의 별도 보호 백업, 권위 세대와 payload의 오프라인 백업, live 작업을 중지한 승인 정비는 [유지보수](../operations/server.md)를 따릅니다. 지원 ID·로그에서 인증 헤더·서명·challenge·키·토큰·개인 경로를 제거합니다. 배포 정책과 회사 승인·실측은 [운영 인수](../operations/operational-acceptance.md)에 기록합니다.

[인증과 저장소의 구현 불변조건](../development/engineering-contracts.md#인증권한요청-한도)
