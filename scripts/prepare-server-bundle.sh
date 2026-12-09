#!/usr/bin/env bash
set -euo pipefail
umask 077
export LC_ALL=C

_uedt_error_python="$(dirname -- "${BASH_SOURCE[0]}")/operator_error.py"
source "$(dirname -- "${BASH_SOURCE[0]}")/operator-error.sh"

fail() {
    printf '서버 번들 준비 실패 · %s\n' "$1" >&2
    exit 1
}

check_private_directory() {
    local mode repair
    [[ -d $1 && ! -L $1 && -O $1 ]] || fail "운영 계정이 소유한 실제 폴더가 필요합니다 · $1"
    mode=$(stat -c '%a' -- "$1") || fail "폴더 권한을 읽을 수 없습니다 · $1"
    if (( (8#$mode & 8#022) != 0 )); then
        printf -v repair 'chmod go-w -- %q' "$1"
        fail "그룹이나 다른 계정에 쓰기 권한이 있습니다 · $1 · 권한 수정 예: $repair"
    fi
}

prepare_bundle() (
    [[ $# -eq 2 ]] || fail '사용법: bash prepare-server-bundle.sh <버전> <승인된 SHA-256>'
    version=$1
    expected=$2
    [[ $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || fail '버전은 1.2.0 형식으로 입력하세요.'
    [[ $expected =~ ^[[:xdigit:]]{64}$ ]] || fail '승인된 SHA-256을 입력하세요.'
    [[ $EUID -ne 0 ]] || fail '비root 운영 계정에서 실행하세요.'

    home=${HOME:-}
    [[ -n $home ]] || fail '운영 계정의 로그인 홈에서 실행하세요.'
    home=${home%/}
    check_private_directory "$home"
    upload=$home/uedt-upload
    archive=$upload/ue-dt-server-rhel84.tar.gz
    bundles=$home/uedt-bundle
    stage=$bundles/release-$version
    check_private_directory "$upload"
    [[ -f $archive && ! -L $archive ]] || fail "반입 파일을 확인하세요 · $archive"
    mkdir -p -- "$bundles" || return
    check_private_directory "$bundles"
    mkdir -- "$stage" || fail "작업 폴더를 만들 수 없습니다 · $stage"

    (
        cp --no-dereference -- "$archive" "$stage/ue-dt-server-rhel84.tar.gz" &&
        cd -- "$stage" &&
        test -f ue-dt-server-rhel84.tar.gz && test ! -L ue-dt-server-rhel84.tar.gz &&
        printf '%s  %s\n' "${expected,,}" ue-dt-server-rhel84.tar.gz | sha256sum --strict --check --quiet &&
        tar --no-same-owner -xzf ue-dt-server-rhel84.tar.gz &&
        cd -- ue-dt-server-rhel84 &&
        sha256sum --strict --check SHA256SUMS &&
        rm -- ../ue-dt-server-rhel84.tar.gz
    ) || {
        rc=$?
        printf '해시 또는 압축 해제 결과를 확인하세요 · %s\n' "$stage" >&2
        return "$rc"
    }
    printf '서버 번들 준비 성공 · %s\n' "$stage/ue-dt-server-rhel84"
)

uedt_run prepare prepare_bundle "$@"
