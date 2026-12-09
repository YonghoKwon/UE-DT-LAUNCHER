#!/usr/bin/env bash
set -eu
dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
_uedt_error_python=$dir/operator_error.py
[[ -r $dir/operator-error.sh ]] || { printf '%s\n' '===== 오류 =====' "단계: ${1:-setup}" '원인: 도우미 파일 없음' "경로: $dir/operator-error.sh" '===== 끝 =====' >&2; exit 127; }
source "$dir/operator-error.sh"
if ! command -v python3 >/dev/null; then
    uedt_error "${1:-setup}" 127 - 'Python 3 실행 경로를 확인하세요.'
    exit 127
fi
if [[ ! -r $dir/dt-setup.py || ! -r $dir/dt_setup_guard.py || ! -r $_uedt_error_python ]]; then
    uedt_error "${1:-setup}" 1 - '승인 번들의 설치기와 동봉 모듈을 확인하세요.'
    exit 1
fi
exec python3 -B "$dir/dt-setup.py" "$@"
