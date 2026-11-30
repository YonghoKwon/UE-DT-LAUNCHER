#!/usr/bin/env bash
# Run as a non-root user in an isolated container with an empty, writable /dt.
set -euo pipefail
[[ $# == 1 && -f $1 && $EUID != 0 && -d /dt && -z $(ls -A /dt) ]]

work=$(mktemp -d)
cleanup() {
    rm -f -- "$work/bundle/tools/uedt-intake.sh" "$work/bundle/SHA256SUMS" \
        "$work/upload/release.json" "$work/upload/package with space.zip" "$work/output"
    rmdir -- "$work/bundle/tools" "$work/bundle" "$work/upload" "$work"
}
mkdir -p "$work/bundle" "$work/upload" /dt/store/incoming
tar -xzf "$1" --strip-components=1 -C "$work/bundle" \
    ue-dt-server-rhel84/tools/uedt-intake.sh ue-dt-server-rhel84/SHA256SUMS
trap cleanup EXIT
intake=$work/bundle/tools/uedt-intake.sh
[[ -x $intake ]]
(
    cd "$work/bundle"
    grep -E '^[0-9a-f]{64}  tools/uedt-intake\.sh$' SHA256SUMS | sha256sum --check
)

upload=$work/upload
package=$upload/'package with space.zip'
empty_store() {
    [[ $(find /dt/store -mindepth 1 -printf '%P\n') == incoming ]]
}
expect_failure() {
    local message=$1 code=0
    "$intake" "$upload" >"$work/output" 2>&1 || code=$?
    [[ $code != 0 ]]
    grep -F -- "$message" "$work/output"
    empty_store
    printf 'PASS: %s (exit %s, no staging residue)\n' "$message" "$code"
}
metadata() {
    printf '{"packageFile":"package with space.zip","packageSha256":"%s","projectId":"demo","version":"1.0.0","environment":"prod","channel":"stable","platform":"windows-x64"}\n' \
        "$1" >"$upload/release.json"
}

expect_failure "release.json is missing"
metadata "$(printf '%064d' 0)"
expect_failure "ZIP is missing"
python3 - "$package" <<'PY'
import sys
from zipfile import ZipFile

with ZipFile(sys.argv[1], "w") as archive:
    archive.writestr("Windows/Demo.exe", "synthetic payload\n")
PY
expect_failure "ZIP SHA-256 mismatch"
metadata "$(sha256sum <"$package" | cut -d' ' -f1)"
"$intake" "$upload" | tee "$work/output"
drop=$(sed -n 's/^Submitted: //p' "$work/output")
[[ $drop == /dt/store/incoming/manual-* && -d $drop ]]
cmp "$package" "$drop/package with space.zip"
cmp "$upload/release.json" "$drop/release.json"
[[ $(find /dt/store/incoming -mindepth 1 -maxdepth 1 -type d | wc -l) == 1 ]]
[[ $(find "$drop" -mindepth 1 | wc -l) == 2 ]]
[[ -z $(find /dt/store \( -name '*.uploading' -o -name '.manual-*' \) -print -quit) ]]
printf 'PASS: valid pair (exit 0, 2 files, no staging residue)\n'
