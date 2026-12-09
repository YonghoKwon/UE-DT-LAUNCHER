#!/bin/sh
set -eu

script=$(readlink -f -- "$0")
exec bash -c '
    here=$1
    shift
    _uedt_error_python=$here/operator_error.py
    [[ -r $here/operator-error.sh ]] || { share=$(mktemp -- /tmp/uedt-missing.XXXXXXXX.share.log 2>/dev/null) || share=-; if [[ $share != - ]]; then printf "%s\n" "원인: 도우미 파일 없음" >"$share"; fi; printf "%s\n" "===== 오류 =====" "단계: run   종료 코드: 127" "원인: 도우미 파일 없음" "로그: $share" "경로: $here/operator-error.sh" "===== 끝 =====" >&2; exit 127; }
    source "$here/operator-error.sh"
    if [[ $# == 0 ]]; then
        uedt_error run 2 - "사용법: sh run-linux-portable.sh <런처 경로> [런처 인수...]"
        exit 2
    fi
    if ! command -v python3 >/dev/null; then
        uedt_error run 127 - "Python 3 실행 경로를 확인하세요."
        exit 127
    fi
    if [[ ! -r $here/install-linux-portable.py || ! -r $_uedt_error_python ]]; then
        uedt_error run 2 - "승인 ZIP의 설치기와 동봉 오류 표시 모듈을 확인하세요."
        exit 2
    fi
    # Keep the launcher connected to the terminal for in-place progress updates.
    # The launcher and installer report interactive failures through their own logs.
    if [[ -t 1 ]]; then
        exec python3 -B "$here/install-linux-portable.py" --run "$@"
    fi
    uedt_run run python3 -B "$here/install-linux-portable.py" --run "$@"
' uedt-run "$(dirname -- "$script")" "$@"
