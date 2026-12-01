#!/usr/bin/env bash
set -euo pipefail
# Run only inside a disposable Linux fixture. The installer itself always runs without root.
test "$(id -u)" = 0
ARCHIVE="${1:?approved archive}"
SHA="${2:?approved SHA-256}"
INSTALLER="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/scripts/install-linux-portable.py"
ROOT="$(mktemp -d /tmp/uedt-permissions-XXXXXXXX)"
trap 'rm -rf -- "$ROOT"' EXIT
chmod 0755 "$ROOT"
install -d -m 0777 "$ROOT/shared"
install -d -m 0777 -o 65534 -g 65534 "$ROOT/shared/launcher" "$ROOT/shared/opt-in"
install -d -m 0700 -o 65534 -g 65534 "$ROOT/home"
install -d -m 0777 -o 65533 -g 65533 "$ROOT/shared/foreign"
as_installer() { setpriv --reuid 65534 --regid 65534 --clear-groups -- env HOME="$ROOT/home" "$@"; }
as_other() { setpriv --reuid 65533 --regid 65533 --clear-groups -- "$@"; }
invoke() {
    as_installer python3 "$INSTALLER" --archive "$ARCHIVE" --sha256 "$SHA" --install-dir "$1" "${@:2}"
}

if invoke "$ROOT/shared/launcher" >"$ROOT/refusal.log" 2>&1; then exit 1; fi
grep -q -- '--fix-permissions' "$ROOT/refusal.log"
test "$(stat -c %a "$ROOT/shared/launcher")" = 777
test ! -e "$ROOT/shared/launcher/UeDtLauncher"
for option in --fix-permissions --allow-shared-dir; do
    if invoke "$ROOT/shared/foreign" "$option" >"$ROOT/foreign.log" 2>&1; then exit 1; fi
    grep -q -- '--install-dir' "$ROOT/foreign.log"
done
test "$(stat -c %a "$ROOT/shared/foreign")" = 777
test ! -e "$ROOT/shared/foreign/UeDtLauncher"

invoke "$ROOT/shared/launcher" --fix-permissions
test "$(stat -c %a "$ROOT/shared/launcher")" = 755
test "$(stat -c %a "$ROOT/shared")" = 777
as_other touch "$ROOT/shared/other-user-file"
if as_other touch "$ROOT/shared/launcher/other-user-file" 2>/dev/null; then exit 1; fi

invoke "$ROOT/shared/opt-in" --allow-shared-dir >"$ROOT/shared.log" 2>&1
grep -q '경고' "$ROOT/shared.log"
test "$(stat -c %a "$ROOT/shared/opt-in")" = 777
test -x "$ROOT/shared/opt-in/UeDtLauncher"
as_other touch "$ROOT/shared/opt-in/other-user-file"
printf 'PASS: two UIDs, shared parent, default refusal, opt-in permission repair and shared override\n'
