# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B "$_uedt_error_python" "$@"
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
