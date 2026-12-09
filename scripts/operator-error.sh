# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" '원인: Python 오류 표시 도구를 실행할 수 없습니다.' \
        "로그: ${3:--}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B "$_uedt_error_python" "$@"
}

uedt_run() {
    local stage=$1 log rc
    shift
    log=$(mktemp -- "${TMPDIR:-/tmp}/uedt-command.XXXXXXXX.log") || {
        uedt_error log 1 - '오류 로그 파일을 만들 수 없습니다.'
        return 1
    }
    if "$@" 2>"$log"; then
        cat -- "$log" >&2
        rm -- "$log"
        return 0
    else
        rc=$?
    fi
    uedt_error "$stage" "$rc" "$log"
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    # A pasted command returning nonzero would exit an interactive Bash with
    # errexit. Keep the original status separately without changing its options.
    if [[ $- == *i* && $- == *e* ]]; then return 0; fi
    return "$1"
}

uedt_paste() {
    local rc=0
    uedt_run "$@" || rc=$?
    uedt_status "$rc"
}
