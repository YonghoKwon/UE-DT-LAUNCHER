#!/usr/bin/env bash
# The release builder fills this manifest from the exact ZIP members.
set -o pipefail
checksums='__UEDT_LINUX_SETUP_CHECKSUMS__'

fail() {
    local reason='값 세팅 블록부터 실행하고 이 가이드의 승인 ZIP으로 도구를 다시 준비하세요.' share
    share=$(umask 077; mktemp -- /tmp/uedt-linux-guide.XXXXXXXX.share.log) &&
        printf '%s\n' "$reason" >"$share" || share=-
    printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' \
        '단계: linux-setup   종료 코드: 2' "원인: $reason" "로그: $share" '===== 끝 =====' >&2
    exit 2
}

[[ $# -ge 4 ]] || fail
tool_dir=$1
prefix=$2
stage=$3
shift 3
snapshot=${0%/*}
[[ -n ${HOME:-} && $tool_dir == "$HOME/$prefix"???????? && ${tool_dir%/*} == "$HOME" &&
   -d $tool_dir && ! -L $tool_dir && -O $tool_dir && $(stat -c %a -- "$tool_dir") == 700 ]] || fail
while read -r _ name; do
    file=$tool_dir/$name
    [[ -f $file && ! -L $file && -O $file && $(stat -c '%a:%h' -- "$file") == 600:1 ]] || fail
    cp -- "$file" "$snapshot/$name" || fail
done <<< "$checksums"
(cd -- "$snapshot" && printf '%s\n' "$checksums" | sha256sum --strict --check --status) || fail

_uedt_error_python=$snapshot/operator_error.py
if [[ $stage == linux-setup ]]; then
    # The setup driver emits the original exit code and log for each enrollment phase.
    exec "$@"
fi
source "$snapshot/operator-error.sh" && uedt_run "$stage" "$@"
