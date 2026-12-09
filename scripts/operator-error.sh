# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${log:-기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B "$_uedt_error_python" "$@" 3<&0
}

uedt_record() {
    local log=$1 kind=$2 status
    shift 2
    if ! command -v python3 >/dev/null; then return 127; fi
    if "$@" 2>&1 | _uedt_render_error --filter "$log" "$kind"; then
        status=("${PIPESTATUS[@]}")
    else
        status=("${PIPESTATUS[@]}")
    fi
    (( status[0] == 0 )) || return "${status[0]}"
    return "${status[1]}"
}

uedt_capture() {
    local log=$1 stderr_mode=$2 scratch stderr_pid rc=0 err=0 status
    shift 2
    if ! command -v python3 >/dev/null; then return 127; fi
    scratch=$(mktemp -d -- /tmp/uedt-pipes.XXXXXXXX) || {
        uedt_error log 1 "$log" '오류 기록용 폴더를 만들 수 없습니다.'
        return 1
    }
    if ! mkfifo -- "$scratch/stderr"; then
        rmdir -- "$scratch"
        uedt_error log 1 "$log" '오류 출력용 파이프를 만들 수 없습니다.'
        return 1
    fi
    _uedt_render_error --filter "$scratch/stderr.log" quiet <"$scratch/stderr" &
    stderr_pid=$!
    if "$@" 2>"$scratch/stderr" | _uedt_render_error --filter "$log" live; then
        status=("${PIPESTATUS[@]}")
    else
        status=("${PIPESTATUS[@]}")
    fi
    wait "$stderr_pid" || err=$?
    rc=${status[0]}
    if (( rc == 0 )); then rc=${status[1]}; fi
    if (( rc == 0 )); then rc=$err; fi
    if [[ -f $scratch/stderr.log ]]; then
        cat -- "$scratch/stderr.log" >>"$log" || { if (( rc == 0 )); then rc=1; fi; }
        if (( rc == 0 )) && [[ $stderr_mode == live ]]; then cat -- "$scratch/stderr.log" >&2; fi
    fi
    rm -f -- "$scratch/stderr" "$scratch/stderr.log"
    rmdir -- "$scratch"
    return "$rc"
}

uedt_run() {
    local stage=$1 log rc=0
    shift
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log 2>/dev/null) || {
        rc=$?
        uedt_error log "$rc" - '오류 로그 파일을 만들 수 없습니다.'
        return "$rc"
    }
    uedt_capture "$log" live "$@" || rc=$?
    if (( rc == 0 )); then
        rm -- "$log"
        return 0
    fi
    uedt_error "$stage" "$rc" "$log"
    return "$rc"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then
        rc=127
    elif [[ ! -x $script ]]; then
        rc=126
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 dt-setup.sh 파일과 실행 권한을 확인하세요.'
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}
