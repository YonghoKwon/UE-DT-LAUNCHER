#!/usr/bin/env bash
set -euo pipefail
umask 077
export LC_ALL=C

fail() {
    printf '서버 번들 준비 실패 · %s\n' "$1" >&2
    exit 1
}

[[ $# -eq 2 ]] || fail '사용법: bash prepare-server-bundle.sh <버전> <승인된 SHA-256>'
version=$1
expected=$2
[[ $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || fail '버전은 1.2.0 형식으로 입력하세요.'
[[ $expected =~ ^[[:xdigit:]]{64}$ ]] || fail '승인된 SHA-256을 입력하세요.'
[[ $EUID -ne 0 ]] || fail '비root 운영 계정에서 실행하세요.'

upload=${HOME:?}/uedt-upload
archive=$upload/ue-dt-server-rhel84.tar.gz
bundles=$HOME/uedt-bundle
stage=$bundles/release-$version
[[ -d $upload && ! -L $upload && -f $archive && ! -L $archive ]] || fail "반입 파일을 확인하세요 · $archive"
mkdir -p -- "$bundles"
[[ -d $bundles && ! -L $bundles && -O $bundles ]] || fail "작업 경로를 확인하세요 · $bundles"
mkdir -- "$stage" || fail "작업 폴더를 만들 수 없습니다 · $stage"

if ! (
    set -e
    cp --no-dereference -- "$archive" "$stage/ue-dt-server-rhel84.tar.gz" &&
    cd -- "$stage" &&
    test -f ue-dt-server-rhel84.tar.gz && test ! -L ue-dt-server-rhel84.tar.gz &&
    printf '%s  %s\n' "${expected,,}" ue-dt-server-rhel84.tar.gz | sha256sum --strict --check --quiet &&
    tar --no-same-owner -xzf ue-dt-server-rhel84.tar.gz &&
    cd -- ue-dt-server-rhel84 &&
    sha256sum --strict --check SHA256SUMS &&
    rm -- ../ue-dt-server-rhel84.tar.gz
); then
    fail "해시 또는 압축 해제 결과를 확인하세요 · $stage"
fi
printf '서버 번들 준비 성공 · %s\n' "$stage/ue-dt-server-rhel84"
