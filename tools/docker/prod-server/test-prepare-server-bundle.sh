#!/usr/bin/env bash
# Run as an unprivileged user on Linux. The entire fixture lives in a private temporary directory.
set -euo pipefail
[[ $# == 1 && $EUID -ne 0 ]]
helper=$(realpath -- "$1")
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
export HOME="$work/operator home"
upload="$HOME/uedt-upload"
bundles="$HOME/uedt-bundle"
mkdir -p -- "$upload" "$bundles" "$work/source/ue-dt-server-rhel84"
printf 'fixture\n' > "$work/source/ue-dt-server-rhel84/file"
(cd -- "$work/source/ue-dt-server-rhel84" && sha256sum file > SHA256SUMS)
archive="$upload/ue-dt-server-rhel84.tar.gz"
tar -czf "$archive" -C "$work/source" ue-dt-server-rhel84
read -r digest _ < <(sha256sum "$archive")

expect_denied() {
    local dir=$1 mode=$2
    chmod "$mode" -- "$dir"
    if bash "$helper" 1.2.0 "$digest" > "$work/denied.log" 2>&1; then
        printf 'Expected refusal for %s (%s)\n' "$dir" "$mode" >&2
        exit 1
    fi
    grep -F '그룹이나 다른 계정에 쓰기 권한이 있습니다' "$work/denied.log"
    grep -F 'chmod go-w --' "$work/denied.log"
    test ! -e "$bundles/release-1.2.0"
    chmod go-w -- "$dir"
}

for dir in "$HOME" "$upload" "$bundles"; do
    expect_denied "$dir" g+w
    expect_denied "$dir" o+w
done
bash "$helper" 1.2.0 "$digest"
target="$bundles/release-1.2.0/ue-dt-server-rhel84"
(cd -- "$target" && sha256sum --strict -c SHA256SUMS)
if bash "$helper" 1.2.0 "$digest"; then
    printf 'Expected an existing release folder to be preserved\n' >&2
    exit 1
fi
cmp "$target/file" "$work/source/ue-dt-server-rhel84/file"
