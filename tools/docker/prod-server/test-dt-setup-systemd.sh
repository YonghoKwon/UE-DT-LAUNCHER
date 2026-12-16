#!/usr/bin/env bash
# Run as root inside one disposable Rocky 8.4 systemd container with an empty /dt.
set -euo pipefail
[[ ( $# == 3 || $# == 4 ) && -f $1 && -f $2 && $3 =~ ^(clean|existing)$ && -z $(ls -A /dt) ]]
[[ $(cat /proc/1/comm) == systemd ]]
first_archive=$(realpath "$1")
next_archive=$(realpath "$2")
home_mode=$3
fixture=$(mktemp -d /var/tmp/dt-setup-systemd.XXXXXXXX)
chmod 0755 "$fixture"
user_home=$(getent passwd uedt-fixture | cut -d: -f6)
loop=

# The optional secret-residue test reads the private container's volatile journal.
if [[ $# == 4 ]]; then usermod -aG systemd-journal uedt-fixture; fi

as_user() {
    runuser -u uedt-fixture -- env XDG_RUNTIME_DIR=/run/user/301 \
        DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/301/bus "$@"
}

cleanup() {
    local result=$?
    if as_user systemctl --user is-active --quiet ue-dt-distribution.service; then
        as_user systemctl --user stop ue-dt-distribution.service || result=1
    fi
    if systemctl is-active --quiet nginx; then
        systemctl stop nginx || result=1
    fi
    if [[ -n $loop ]]; then
        if mountpoint -q /dt; then umount /dt || result=1; fi
        losetup -d "$loop" || result=1
        [[ -z $(losetup -j "$fixture/dt.xfs") ]] || result=1
    fi
    exit "$result"
}
trap cleanup EXIT

truncate -s 4G "$fixture/dt.xfs"
loop=$(losetup --find --show "$fixture/dt.xfs")
mkfs.xfs -q "$loop"
mount -o noatime "$loop" /dt
chown uedt-fixture:uedt-fixture /dt
chmod 0755 /dt
getconf GNU_LIBC_VERSION
findmnt -nro FSTYPE,SOURCE,OPTIONS -M /dt
id uedt-fixture
printf '127.0.0.1 updates.test\n' >> /etc/hosts
install -d -o uedt-fixture -g uedt-fixture /dt/{incoming,keys,publish,tools,ue-dt-updates}
chmod 0700 /dt/keys
for dir in /dt/{incoming,keys,publish,tools}; do
    printf 'original %s\n' "$dir" > "$dir/original"
done
printf '# existing script fixture\n' > /dt/stop-18080.py
install -d /dt/ue-dt-updates/catalogs/general
printf '{"version":"0.0.1"}\n' > /dt/ue-dt-updates/catalogs/general/catalog.json
cat >/etc/nginx/nginx.conf <<'NGINX'
user nginx;
worker_processes 1;
pid /run/nginx.pid;
events { worker_connections 128; }
http { include /etc/nginx/conf.d/*.conf; }
NGINX
site=/etc/nginx/conf.d/ue-dt-updates.conf
cat >"$site" <<'NGINX'
server {
    listen 80 default_server;
    root /dt/ue-dt-updates;
    location ^~ /catalogs/general/ {
        add_header Cache-Control no-store;
        try_files $uri =404;
    }
    location / { return 404; }
}
NGINX
cp "$site" "$fixture/nginx-before"
nginx -t
systemctl start nginx systemd-logind
systemd-run --uid=uedt-fixture --property=PAMName=login --unit=fixture-session /usr/bin/sleep infinity
for attempt in {1..40}; do
    if as_user systemctl --user show-environment >/dev/null 2>&1; then break; fi
    sleep .25
done
as_user systemctl --user show-environment >/dev/null
[[ $(loginctl show-user uedt-fixture -p Linger --value) == no ]]
[[ $(loginctl show-user uedt-fixture -p RuntimePath --value) == /run/user/301 ]]
[[ -z $(ss -H -ltn 'sport = :18080 or sport = :18500') ]]

stage_bundle() {
    mkdir "$2"
    tar -xzf "$1" --strip-components=1 -C "$2"
    sed -e 's/updates.example.com/updates.test/' \
        -e 's/"operatorUser": "uedt-distribution"/"operatorUser": "uedt-fixture"/' \
        "$2/dt-setup.conf.example" > "$2/dt-setup.conf"
    chown uedt-fixture:uedt-fixture "$2"
}

if [[ $home_mode == existing ]]; then
    as_user mkdir -m 0700 "$user_home/.config"
    as_user touch "$user_home/.config/original"
    units=$user_home/.config/systemd/user
    as_user mkdir -p "$units/default.target.wants" "$units/other.target.wants"
    as_user ln -s "$units/ue-dt-distribution.service" "$units/other.target.wants/ue-dt-distribution.service"
else
    [[ ! -e $user_home/.config ]]
fi
first=$fixture/first
next=$fixture/next
stage_bundle "$first_archive" "$first"
stage_bundle "$next_archive" "$next"

inventory() {
    find /dt "$user_home" -printf '%p %y %m %U %G %i %l\n' | sort
    find /dt "$user_home" -type f -print0 | sort -z | xargs -0r sha256sum
}

http_code() {
    curl --noproxy '*' -sS --max-time 5 -o /dev/null -w '%{http_code}' "$1"
}

origin=http://updates.test
legacy=/catalogs/general/catalog.json
catalog=/api/v1/catalog
[[ $(http_code "$origin$legacy") == 200 && $(http_code "$origin$catalog") == 404 ]]
loginctl enable-linger uedt-fixture
[[ $(loginctl show-user uedt-fixture -p Linger --value) == yes ]]
inventory > "$fixture/before"
as_user "$first/dt-setup.sh" check
inventory > "$fixture/after"
diff -u "$fixture/before" "$fixture/after"
echo "PASS check read-only ($home_mode home)"

# Use real systemctl except to fail the install after the unit has been enabled.
mkdir "$fixture/shims"
cat >"$fixture/shims/systemctl" <<'SHIM'
#!/bin/bash
if [[ $# == 3 && $1 == --user && $2 == start && $3 == ue-dt-distribution.service ]]; then
    echo 'Injected user service start failure' >&2
    exit 42
fi
exec /usr/bin/systemctl "$@"
SHIM
chmod 0755 "$fixture/shims/systemctl"
if as_user env PATH="$fixture/shims:$PATH" "$first/dt-setup.sh" install > "$fixture/failure" 2>&1; then
    echo "Expected the injected start failure" >&2
    exit 1
fi
cat "$fixture/failure"
grep -qF 'Injected user service start failure' "$fixture/failure"
grep -qF 'Restoring interrupted or failed install.' "$fixture/failure"
[[ ! -e /dt/.dt-setup/pending.json ]]
inventory > "$fixture/after"
diff -u "$fixture/before" "$fixture/after"
echo "PASS automatic rollback with identical inventory ($home_mode home)"

if [[ $home_mode == clean ]]; then
    # Simulate loss of the installer after the mkdir, before persisting its inode.
    cat >"$fixture/interruption.py" <<'PYTHON'
import os
import runpy
import sys

setup = sys.argv[1]
sys.argv[1:] = ['install']
sys.path.insert(0, os.path.dirname(setup))
module = runpy.run_path(setup)
transaction = module['Transaction']
save = transaction.save

def interrupt_config_save(self):
    if self.data['undo']:
        last = self.data['undo'][-1]
        if (last.get('kind') == 'directory' and last['path'] == str(module['USER_CONFIG'])
                and last['after'] is not None):
            os._exit(44)
    save(self)

transaction.save = interrupt_config_save
sys.exit(module['main']())
PYTHON
    if as_user python3 -B "$fixture/interruption.py" "$first/dt-setup.py"; then
        echo 'Expected abrupt exit after creating .config' >&2
        exit 1
    else
        [[ $? == 44 ]]
    fi
    [[ -f /dt/.dt-setup/pending.json && -d $user_home/.config ]]
    config_inode=$(stat -c '%i' "$user_home/.config")
    if as_user env PATH="$fixture/shims:$PATH" "$first/dt-setup.sh" install > "$fixture/recovery" 2>&1; then
        echo 'Expected recovery followed by the injected start failure' >&2
        exit 1
    fi
    cat "$fixture/recovery"
    [[ $(grep -cF 'Restoring interrupted or failed install.' "$fixture/recovery") == 2 ]]
    [[ ! -e /dt/.dt-setup/pending.json && $(stat -c '%i' "$user_home/.config") == "$config_inode" ]]
    # Only the test can confirm that the interrupted mkdir created this path.
    as_user rmdir "$user_home/.config"
    inventory > "$fixture/after"
    diff -u "$fixture/before" "$fixture/after"
    echo 'PASS fresh-process recovery preserved the unconfirmed directory and restored all other paths'
else
    # A writable, foreign-owned ancestor must not receive the user's unit.
    chmod 0777 "$user_home/.config"
    chown root:root "$user_home/.config"
    inventory > "$fixture/foreign-before"
    if as_user "$first/dt-setup.sh" install > "$fixture/foreign" 2>&1; then
        echo 'Expected foreign-owned .config to be rejected' >&2
        exit 1
    fi
    grep -qF 'Unexpected owner or type:' "$fixture/foreign"
    inventory > "$fixture/after"
    diff -u "$fixture/foreign-before" "$fixture/after"
    chown uedt-fixture:uedt-fixture "$user_home/.config"
    chmod 0700 "$user_home/.config"
    echo 'PASS foreign-owned .config rejected without changes'

    cat >"$fixture/enablement-interruption.py" <<'PYTHON'
import os
import runpy
import sys

setup = sys.argv[1]
sys.argv[1:] = ['install']
sys.path.insert(0, os.path.dirname(setup))
module = runpy.run_path(setup)
transaction = module['Transaction']
save = transaction.save

def interrupt_enablement_save(self):
    if any(action.get('link_after') is not None for action in self.data['undo']):
        os._exit(45)
    save(self)

transaction.save = interrupt_enablement_save
sys.exit(module['main']())
PYTHON
    if as_user python3 -B "$fixture/enablement-interruption.py" "$first/dt-setup.py"; then
        echo 'Expected abrupt exit after enabling the unit' >&2
        exit 1
    else
        [[ $? == 45 ]]
    fi
    link=$units/default.target.wants/ue-dt-distribution.service
    as_user mv -- "$link" "$link.interrupted"
    as_user ln -s "$units/ue-dt-distribution.service" "$link"
    replacement_inode=$(stat -c '%i' "$link")
    if as_user "$first/dt-setup.sh" install > "$fixture/enablement-recovery" 2>&1; then
        echo 'Expected a preserved conflicting enablement link' >&2
        exit 1
    fi
    cat "$fixture/enablement-recovery"
    grep -qF 'Restoring interrupted or failed install.' "$fixture/enablement-recovery"
    grep -qF 'Existing default-target enablement conflicts with the install.' "$fixture/enablement-recovery"
    [[ ! -e /dt/.dt-setup/pending.json && $(stat -c '%i' "$link") == "$replacement_inode" ]]
    as_user rm -- "$link" "$link.interrupted"
    inventory > "$fixture/after"
    diff -u "$fixture/before" "$fixture/after"
    echo 'PASS fresh-process recovery preserved the replacement enablement link'
fi

as_user "$first/dt-setup.sh" install
as_user systemctl --user is-active --quiet ue-dt-distribution.service
as_user systemctl --user is-enabled --quiet ue-dt-distribution.service
[[ ! -e /dt/.dt-setup/pending.json && -f /dt/.dt-setup/state.json ]]
[[ $(readlink /dt/ue-dt-updates) == /dt/.dt-legacy/ue-dt-updates ]]
[[ ! -e /dt/incoming && -f /dt/.dt-legacy/incoming/original ]]
[[ $(http_code "$origin$legacy") == 200 ]]
if [[ $home_mode == existing ]]; then [[ -f $user_home/.config/original ]]; fi
echo "PASS systemd install ($home_mode home)"

as_user "$first/dt-setup.sh" admin-request
tar -xzf "$first_archive" -C /root
awk '/^Prepare the candidate/{found=1; next} found && lines++<5' "$first/admin-request.txt" > "$fixture/prepare"
awk '/^Apply \(in a root shell/{found=1; next} found && /^$/{exit} found' "$first/admin-request.txt" > "$fixture/apply"
bash "$fixture/prepare"
[[ $(http_code "http://127.0.0.1:18500$catalog") == 401 ]]
pid=$(systemctl show nginx -p MainPID --value)
bash "$fixture/apply" | tee "$fixture/root-apply"
cmp "$(sed -n 's/^backup=//p' "$fixture/root-apply")" "$fixture/nginx-before"
[[ $(systemctl show nginx -p MainPID --value) == "$pid" ]]
for attempt in {1..40}; do
    if [[ $(http_code "$origin$catalog") == 401 ]]; then break; fi
    sleep .25
done
as_user "$first/dt-setup.sh" verify
echo "PASS administrator request, actual nginx reload and coexistence ($home_mode home)"
if [[ $# == 4 ]]; then as_user python3 -B "$4" "$first/dt-setup.sh" systemd; fi
if [[ -n ${UE_DT_SITE_REHEARSAL:-} ]]; then
    if [[ ${UE_DT_SITE_PERMISSIONS:-} == 1 ]]; then
        install -d -m 0777 -o root -g root "$user_home/.site-foreign"
        install -d -m 0700 -o uedt-fixture -g uedt-fixture "$user_home/uedt-bundle"
        install -d -m 0000 -o root -g root "$user_home/uedt-bundle/.site-opaque"
    fi
    as_user python3 -B "$UE_DT_SITE_REHEARSAL" "$first" "$next_archive"
fi

active=$(readlink /dt/publish/dt-current)
legacy_logs=$active/server-linux-x64/logs
legacy_report=$legacy_logs/crash-20260101-010203-123.json
as_user mkdir -p "$legacy_logs"
as_user sh -c 'printf "{}\n" > "$1"' fixture "$legacy_report"
as_user touch "$legacy_logs/unexpected.json"
if as_user "$next/dt-setup.sh" update > "$fixture/tampered" 2>&1; then
    echo 'Expected an unexpected file beside the legacy crash report to be refused' >&2
    exit 1
fi
grep -qF 'Unexpected legacy crash log entry:' "$fixture/tampered"
[[ $(readlink /dt/publish/dt-current) == "$active" ]]
as_user rm -- "$legacy_logs/unexpected.json"
legacy_hash=$(sha256sum "$legacy_report")
as_user "$next/dt-setup.sh" update
[[ $(readlink /dt/publish/dt-current) != "$active" ]]
server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
mapfile -t previous_crash_reports < <(compgen -G '/dt/config/distribution-logs/crash-*.json')
if as_user "$server" rollout-fixture-unknown-command --config /dt/config/server.json; then
    echo 'Expected invalid command to fail and record a diagnostic' >&2
    exit 1
fi
if as_user "$server" --config; then
    echo 'Expected a missing configuration argument to fail and record a diagnostic' >&2
    exit 1
fi
[[ ! -e /dt/publish/dt-current/server-linux-x64/logs ]]
mapfile -t crash_reports < <(compgen -G '/dt/config/distribution-logs/crash-*.json')
[[ ${#crash_reports[@]} == $(( ${#previous_crash_reports[@]} + 2 )) ]]
manual=/dt/publish/dt-versions/release-debug/server-linux-x64
as_user mkdir -p "$(dirname "$manual")"
as_user cp -a "$(dirname "$server")" "$manual"
if as_user "$manual/UeDtLauncher.DistributionServer" --config; then
    echo 'Expected the manually copied server to record a diagnostic' >&2
    exit 1
fi
compgen -G "$manual/logs/crash-*.json" >/dev/null
mapfile -t crash_reports < <(compgen -G '/dt/config/distribution-logs/crash-*.json')
[[ ${#crash_reports[@]} == $(( ${#previous_crash_reports[@]} + 2 )) ]]
as_user "$next/dt-setup.sh" verify
as_user "$next/dt-setup.sh" rollback
[[ $(readlink /dt/publish/dt-current) == "$active" ]]
as_user "$next/dt-setup.sh" verify
as_user "$next/dt-setup.sh" update
as_user "$next/dt-setup.sh" verify
[[ $(sha256sum "$legacy_report") == "$legacy_hash" ]]
echo "PASS systemd update, rollback and reupdate with preserved legacy crash reports ($home_mode home)"
