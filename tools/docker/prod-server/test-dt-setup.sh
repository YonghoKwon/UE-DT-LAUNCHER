#!/usr/bin/env bash
# Run only as root in the isolated dt-setup.Dockerfile container, with a free loop device.
set -euo pipefail
[[ ( $# == 2 || $# == 3 ) && -f $1 && -f $2 && -d /dt && -z $(ls -A /dt) ]]
harness=${UE_DT_RELEASE_PROOF_HARNESS:-}
[[ -z $harness || -x $harness ]]
root=$(mktemp -d /var/tmp/uedt-dt-setup.XXXXXXXX)
chmod 0755 "$root"
loop=
disk_mount=
cleanup() {
    local code=$?
    set +e
    if [[ -x /dt/tools/dt-setup-cron.py || -f /dt/tools/dt-setup-cron.py ]]; then
        runuser -u uedt-fixture -- python3 -B /dt/tools/dt-setup-cron.py stop
    fi
    nginx -s quit >/dev/null 2>&1
    if [[ -n $disk_mount ]]; then
        umount "$disk_mount/file" || code=1
        umount "$disk_mount/directory" || code=1
    fi
    if [[ -n $loop ]]; then
        umount /dt && losetup -d "$loop"
        if losetup "$loop" > /dev/null 2>&1; then code=1; fi
    fi
    exit "$code"
}
trap cleanup EXIT
truncate -s 2G "$root/dt.xfs"
loop=$(losetup --find --show "$root/dt.xfs")
mkfs.xfs -q "$loop"
mount -o noatime "$loop" /dt
chown uedt-fixture:uedt-fixture /dt
chmod 0755 /dt
findmnt -nro FSTYPE,SOURCE,OPTIONS -M /dt
nginx -v
getconf GNU_LIBC_VERSION
python3 --version

printf '127.0.0.1 updates.test\n' >> /etc/hosts
install -d -o uedt-fixture -g uedt-fixture /dt/{keys,publish,tools,incoming,ue-dt-updates}
chmod 0700 /dt/keys
install -d /dt/ue-dt-updates/catalogs/{general,developer} /dt/ue-dt-updates/projects/demo/dev
printf '{"legacy":true}\n' > /dt/ue-dt-updates/catalogs/general/catalog.json
printf '{}\n' > /dt/ue-dt-updates/catalogs/developer/catalog.json
printf '{}\n' > /dt/ue-dt-updates/projects/demo/dev/dev.json
printf 'keep\n' > /dt/incoming/original
printf 'legacy key file\n' > /dt/keys/unrelated
htpasswd -cb /dt/ue-dt-updates/.htpasswd-developer legacy fixture >/dev/null
cat >/etc/nginx/nginx.conf <<'NGINX'
user nginx;
worker_processes 1;
pid /run/nginx.pid;
error_log /var/log/nginx/error.log;
events { worker_connections 128; }
http { include /etc/nginx/conf.d/*.conf; }
NGINX
cat >/etc/nginx/conf.d/ue-dt-updates.conf <<'NGINX'
server {
    listen 80 default_server;
    root /dt/ue-dt-updates;
    location ~ ^/(catalogs/general/|projects/[^/]+/prod/stable/) {
        add_header Cache-Control no-store;
        try_files $uri =404;
    }
    location ~ ^/(catalogs/developer/|projects/[^/]+/dev/) {
        auth_basic "Developer updates";
        auth_basic_user_file /dt/ue-dt-updates/.htpasswd-developer;
        try_files $uri =404;
    }
    location / { return 404; }
}
NGINX
nginx -t
nginx
crond

stage_bundle() {
    mkdir "$2"
    tar -xzf "$1" --strip-components=1 -C "$2"
    sed 's/"operatorUser": "uedt-distribution"/"operatorUser": "uedt-fixture"/' \
        "$2/dt-setup.conf.example" > "$2/dt-setup.conf"
    sed -i 's/updates.example.com/updates.test/' "$2/dt-setup.conf"
    chown uedt-fixture:uedt-fixture "$2"
    chmod 0755 "$2"
}
one=$root/one
two=$root/two
three=$root/three
stage_bundle "$1" "$one"
stage_bundle "$2" "$two"
# A third bundle identity exercises retained update history using the same tested binaries.
cp -a "$two" "$three"
printf '# Third bundle fixture\n' >> "$three/dt-setup.conf.example"
(cd "$three"; sed -i '/  dt-setup.conf.example$/d' SHA256SUMS; sha256sum dt-setup.conf.example >> SHA256SUMS)

as_user() {
    runuser -u uedt-fixture -- "$@"
}
setup() {
    local bundle=$1
    shift
    as_user "$bundle/dt-setup.sh" "$@"
}
code() {
    curl --noproxy '*' -sS -o /dev/null -w '%{http_code}' "http://updates.test$1"
}
inventory() {
    find /dt /home/uedt-fixture /var/spool/cron -printf '%p %y %m %U %G %l\n' | sort
    find /dt /home/uedt-fixture /var/spool/cron -type f -print0 | sort -z | xargs -0r sha256sum
}
expect_failure() {
    if "$@"; then
        echo "Unexpected success: $*" >&2
        exit 1
    fi
}

if [[ -f $two/site_values.py ]]; then
    values="$root/site-values.json"
    printf '{"schemaVersion":1,"server":{"account":"uedt-fixture","version":"1.1.6","previousVersion":"1.1.5","sha256":"%064d","archive":"/unused","previousConfig":"/unused"}}\n' 0 > "$values"
    expect_failure python3 -B "$two/update-site.py" preflight --site-values "$values" > "$root/site-root.log" 2>&1
    grep -q '비root' "$root/site-root.log"
    mkdir -m 0700 "$root/no-access"
    (
        cd "$root/no-access"
        expect_failure as_user python3 -B "$two/update-site.py" preflight --site-values "$values"
    ) > "$root/site-cwd.log" 2>&1
    grep -q '현재 폴더' "$root/site-cwd.log"
    test ! -e /home/uedt-fixture/uedt-update-logs
    echo 'PASS site values reject root and inaccessible cwd before logs'
fi

# Faults affect only the fixture's subprocesses. The production CLI has no test switches.
bad=$root/shims
mkdir "$bad"
bad_command() {
    local name=$1
    shift
    printf '#!/bin/bash\n%s\n' "$*" > "$bad/$name"
    chmod 0755 "$bad/$name"
}
fault_install() {
    inventory > "$root/before"
    expect_failure as_user env PATH="$bad:$PATH" "$one/dt-setup.sh" install
    inventory > "$root/after"
    diff -u "$root/before" "$root/after"
    echo "PASS unchanged $1"
}

# Verify the exact bundled programs load on Rocky and both payloads pass ELF inspection.
as_user "$one/linux-x64/UeDtLauncher" --build-info
as_user "$one/server-linux-x64/UeDtLauncher.DistributionServer" --help
inventory > "$root/before"
setup "$one" check
inventory > "$root/after"
diff -u "$root/before" "$root/after"
echo 'PASS check read-only'

bad_command getconf 'echo glibc 2.27'
fault_install ABI
rm "$bad/getconf"
bad_command findmnt 'echo "ext4 /dev/loop1 rw"'
fault_install filesystem
rm "$bad/findmnt"
bad_command ss 'if [[ "$*" == *18500* ]]; then echo "LISTEN 0 5 127.0.0.1:18500 0.0.0.0:*"; else exec /usr/sbin/ss "$@"; fi'
fault_install occupied-backend-port
rm "$bad/ss"
bad_command ss 'if [[ "$*" != *":80" ]]; then exec /usr/sbin/ss "$@"; fi'
fault_install no-nginx-listener
rm "$bad/ss"
bad_command pgrep 'exit 1'
fault_install no-boot-mechanism
rm "$bad/pgrep"
chmod 0555 /dt
fault_install no-write-access
chmod 0755 /dt
fallocate -l 1740M /dt/disk-fixture
fault_install disk-threshold
rm /dt/disk-fixture
touch /dt/config-conflict
mkdir /dt/config
chown uedt-fixture:uedt-fixture /dt/config
chmod 0700 /dt/config
mv /dt/config-conflict /dt/config/server.json
fault_install unmanaged-config
rm /dt/config/server.json
rmdir /dt/config
mv "$one/ABI.txt" "$one/ABI.good"
echo bad > "$one/ABI.txt"
fault_install corrupted-bundle
mv "$one/ABI.good" "$one/ABI.txt"
inventory > "$root/before"
expect_failure "$one/dt-setup.sh" install
inventory > "$root/after"
diff -u "$root/before" "$root/after"
echo 'PASS wrong UID unchanged'

bad_command crontab 'if [[ $1 == "-" ]]; then exit 1; fi; exec /usr/bin/crontab "$@"'
fault_install boot-registration-rollback
rm "$bad/crontab"

bad_command curl 'if [[ "$*" == *"127.0.0.1:18500"* ]]; then printf 500; exit; fi; exec /usr/bin/curl "$@"'
fault_install backend-readiness-rollback
rm "$bad/curl"

bad_command crontab 'if [[ $1 == "-" ]]; then kill -KILL "$PPID"; exit 1; fi; exec /usr/bin/crontab "$@"'
expect_failure as_user env PATH="$bad:$PATH" "$one/dt-setup.sh" install
rm "$bad/crontab"
[[ -f /dt/.dt-setup/pending.json ]]
expect_failure setup "$one" check
echo 'PASS interrupted install left a recovery record'

pending=/dt/.dt-setup/pending.json
cp "$pending" "$root/pending-original"
stage=/dt/.dt-setup/$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["id"])' "$pending")
guard_command=$(sed -n 's/^ExecStart=//p' "$one/ue-dt-distribution.service")
expect_failure as_user bash -c "$guard_command"
[[ -z $(ss -H -ltn 'sport = :18500') ]]
echo 'PASS systemd ExecStart rejects a pending install without a live authorization'

journal_rejected() {
    inventory > "$root/before"
    expect_failure setup "$one" install
    inventory > "$root/after"
    diff -u "$root/before" "$root/after"
    echo "PASS rejected journal $1 without changes"
}
install -d -o uedt-fixture -g uedt-fixture /dt/sentinel
printf 'retain\n' > /dt/sentinel/file
python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); d["id"]="../sentinel"; print(json.dumps(d))' "$pending" > "$root/bad-journal"
cat "$root/bad-journal" > "$pending"
journal_rejected traversal
cat "$root/pending-original" > "$pending"
python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); d["undo"].append({"kind":"directory","path":"/dt/keys/unrelated"}); print(json.dumps(d))' "$pending" > "$root/bad-journal"
cat "$root/bad-journal" > "$pending"
journal_rejected out-of-scope-action
cat "$root/pending-original" > "$pending"
mv "$stage" "$stage.original"
install -d -m 0700 -o uedt-fixture -g uedt-fixture "$stage"
journal_rejected replacement-stage
rmdir "$stage"
mv "$stage.original" "$stage"
cp "$stage/.owner.json" "$root/stage-marker"
printf '{}\n' > "$stage/.owner.json"
journal_rejected replacement-marker
cat "$root/stage-marker" > "$stage/.owner.json"
link_target=$(readlink /dt/publish/dt-current)
mv /dt/publish/dt-current /dt/publish/dt-current.original
as_user ln -s "$link_target" /dt/publish/dt-current
journal_rejected replacement-active-link
rm /dt/publish/dt-current
mv /dt/publish/dt-current.original /dt/publish/dt-current

fallocate -l 1740M /dt/disk-fixture
expect_failure setup "$one" install
[[ ! -e /dt/.dt-setup/pending.json && ! -e /dt/publish/dt-current ]]
[[ ! -L /dt/ue-dt-updates && -f /dt/incoming/original ]]
rm /dt/disk-fixture
echo 'PASS interrupted install recovered before a fresh install was denied for disk space'

setup "$one" install
[[ ! -e /dt/.dt-setup/pending.json ]]
[[ -L /dt/ue-dt-updates && -f /dt/.dt-legacy/incoming/original && ! -e /dt/incoming ]]
[[ $(stat -c %a /dt/keys/signing.pem) == 400 ]]
[[ $(code /catalogs/general/catalog.json) == 200 ]]
[[ $(code /catalogs/developer/catalog.json) == 401 ]]
[[ $(code /api/v1/catalog) == 404 ]]
as_user crontab -l | grep -Fx '@reboot /usr/bin/python3 -B /dt/tools/dt-setup-cron.py boot # uedt-dt-setup'
authority() {
    sha256sum /dt/store/authority/HEAD /dt/keys/signing.pem /dt/keys/release-public.pem
}
authority > "$root/authority"
fallocate -l 1420M /dt/disk-fixture
setup "$one" install
rm /dt/disk-fixture
echo 'PASS same-bundle reinstall needs no second publish allocation'
setup "$one" install
authority | diff -u "$root/authority" -
as_user python3 -B /dt/tools/dt-setup-cron.py stop
mv /dt/store /dt/held-store
install -d -o uedt-fixture -g uedt-fixture -m 0700 /dt/store
expect_failure setup "$one" install
expect_failure as_user bash -c "$guard_command"
[[ -z $(ls -A /dt/store) ]]
rmdir /dt/store
mv /dt/held-store /dt/store
cp /dt/store/authority/HEAD "$root/original-head"
printf '{}\n' > /dt/store/authority/HEAD
expect_failure setup "$one" install
expect_failure as_user bash -c "$guard_command"
cat "$root/original-head" > /dt/store/authority/HEAD
authority | diff -u "$root/authority" -
echo 'PASS replaced empty store and invalid HEAD blocked by install and service guard'
cron_line=$(as_user crontab -l | cut -d ' ' -f 2-)
as_user bash -c "$cron_line"
for _ in {1..40}; do
    if [[ $(curl --noproxy '*' -s -o /dev/null -w '%{http_code}' http://127.0.0.1:18500/api/v1/catalog) == 401 ]]; then
        break
    fi
    sleep .1
done
[[ $(curl --noproxy '*' -sS -o /dev/null -w '%{http_code}' http://127.0.0.1:18500/api/v1/catalog) == 401 ]]
echo 'PASS install, repeat install, and cron boot command'

# This container uses nginx's own reload signal in place of the host's systemctl.
root_bin=$root/root-shims
install -d "$root_bin"
cat > "$root_bin/systemctl" <<'SHIM'
#!/bin/bash
[[ $# == 2 && $1 == reload && $2 == nginx ]] || exit 1
exec nginx -s reload
SHIM
chmod 0755 "$root_bin/systemctl"

apply_request() {
    local bundle=$1 mode=$2
    setup "$bundle" admin-request
    install -d -m 0700 /root/ue-dt-server-rhel84
    cp -a "$bundle/nginx" /root/ue-dt-server-rhel84/
    awk '/^Prepare the candidate/{p=1; next} p && n++<5' "$bundle/admin-request.txt" > "$root/prepare"
    grep -Fx "bundle=/root/ue-dt-server-rhel84; mode=$mode" "$root/prepare"
    bash "$root/prepare"
    ! grep -q 'include /etc/nginx/uedt-signed-proxy.inc' /root/ue-dt-updates.candidate
    awk '/^Apply \(in a root shell/{p=1; next} p && /^$/{exit} p' "$bundle/admin-request.txt" > "$root/apply"
}
wait_http() {
    local path=$1 expected=$2
    for _ in {1..40}; do
        if [[ $(code "$path") == "$expected" ]]; then return; fi
        sleep .1
    done
    echo "Failed waiting for $path HTTP $expected" >&2
    return 1
}

original=/etc/nginx/conf.d/ue-dt-updates.conf
cp "$original" "$root/original"
apply_request "$one" coexist
printf '\ninvalid_directive;\n' >> /root/ue-dt-updates.candidate
expect_failure env PATH="$root_bin:$PATH" bash "$root/apply"
cmp "$root/original" "$original"
[[ $(code /catalogs/general/catalog.json) == 200 ]]
echo 'PASS generated nginx commands restored the original after nginx -t failed'

apply_request "$one" coexist
env PATH="$root_bin:$PATH" bash "$root/apply"
wait_http /api/v1/catalog 401
setup "$one" verify
if [[ $# == 3 ]]; then
    if [[ $(basename "$3") == test-dt-setup-disk.py ]]; then
        disk_mount=/dt/store/staging
        install -d -m 0700 -o uedt-fixture -g uedt-fixture "$disk_mount" "$disk_mount/directory"
        mkdir "$root/mounted-payload"
        printf 'excluded mount contents\n' > "$root/mounted-payload/source"
        touch "$disk_mount/file"
        mount --bind "$root/mounted-payload" "$disk_mount/directory"
        mount --bind "$root/mounted-payload/source" "$disk_mount/file"
    fi
    as_user python3 -B "$3" "$one/dt-setup.sh" cron
    if [[ -n $disk_mount ]]; then
        umount "$disk_mount/file"
        umount "$disk_mount/directory"
        rm "$disk_mount/file"
        rmdir "$disk_mount/directory" "$disk_mount"
        disk_mount=
    fi
    # Optional feature fixtures may deliberately publish releases.
    authority > "$root/authority"
fi
bad_command curl 'if [[ "$*" == *"/api/v1/auth/challenge"* ]]; then printf "%s" "{\"challenge\":\"fake\",\"expiresInSeconds\":60}"; exit; fi; exec /usr/bin/curl "$@"'
expect_failure as_user env PATH="$bad:$PATH" "$one/dt-setup.sh" verify
rm "$bad/curl"
echo 'PASS verify rejects unrelated 401 responses without the signed challenge format'
[[ $(code /catalogs/developer/catalog.json) == 401 ]]
[[ $(code /projects/demo/dev/dev.json) == 401 ]]
[[ $(code /catalogs/general/.secret) == 404 ]]
[[ $(curl --noproxy '*' -sS -u legacy:fixture 'http://updates.test/catalogs/developer/catalog.json') == '{}' ]]
curl --noproxy '*' -sSI 'http://updates.test/catalogs/general/catalog.json' | grep -i 'Cache-Control: no-store'
echo 'PASS coexist and legacy auth/cache behavior'

active=$(readlink /dt/publish/dt-current)
bad_command curl 'if [[ "$(readlink /dt/publish/dt-current)" != "'"$active"'" ]]; then printf 500; exit; fi; exec /usr/bin/curl "$@"'
expect_failure as_user env PATH="$bad:$PATH" "$two/dt-setup.sh" update
rm "$bad/curl"
[[ $(readlink /dt/publish/dt-current) == "$active" && ! -e /dt/.dt-setup/pending.json ]]
setup "$one" verify
echo 'PASS failed update restored the previous publish and service'

if ! cmp -s "$one/dt_setup_guard.py" "$two/dt_setup_guard.py"; then
    cat > "$root/guard-staging.py" <<'PYTHON'
import importlib.util
import io
import os
from pathlib import Path
import sys

script = Path(sys.argv[1])
fault = sys.argv[2]
sys.path.insert(0, str(script.parent))
spec = importlib.util.spec_from_file_location("fixture_dt_setup", str(script))
setup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(setup)
if fault == "digest":
    publish = setup.stage_publish
    path_open = Path.open

    def changed_guard(path, *args, **kwargs):
        if path == script.parent / "dt_setup_guard.py":
            return io.BytesIO(b"changed after manifest validation")
        return path_open(path, *args, **kwargs)

    def stage(tx, bundle):
        candidate = publish(tx, bundle)
        Path.open = changed_guard
        return candidate

    setup.stage_publish = stage
else:
    fsync = os.fsync

    def stop_during_copy(fd):
        if os.readlink("/proc/self/fd/{}".format(fd)).endswith("/new-guard.py"):
            os.ftruncate(fd, 1)
            os._exit(46)
        return fsync(fd)

    os.fsync = stop_during_copy
sys.argv = [str(script), "update"]
sys.exit(setup.main())
PYTHON
    service_before=$(ss -H -ltnp 'sport = :18500')
    sha256sum /dt/tools/dt_setup_guard.py /dt/.dt-setup/state.json > "$root/before-guard-stage"
    expect_failure as_user python3 -B "$root/guard-staging.py" "$two/dt-setup.py" digest > "$root/guard-digest" 2>&1
    grep -qF 'Startup guard no longer matches the verified bundle' "$root/guard-digest"
    [[ ! -e /dt/.dt-setup/pending.json ]]
    sha256sum -c "$root/before-guard-stage"
    [[ $(ss -H -ltnp 'sport = :18500') == "$service_before" ]]
    if as_user python3 -B "$root/guard-staging.py" "$two/dt-setup.py" interrupt; then
        echo 'Expected interruption during startup guard staging' >&2
        exit 1
    else
        [[ $? == 46 ]]
    fi
    [[ -f /dt/.dt-setup/pending.json ]]
    expect_failure setup "$two" install > "$root/guard-recovery" 2>&1
    grep -qF 'Another bundle is installed. Use update.' "$root/guard-recovery"
    [[ ! -e /dt/.dt-setup/pending.json && $(readlink /dt/publish/dt-current) == "$active" ]]
    sha256sum -c "$root/before-guard-stage"
    [[ $(ss -H -ltnp 'sport = :18500') == "$service_before" ]]
    echo 'PASS changed guard digest and interrupted guard staging preserve the active service'
fi

setup "$two" update
[[ $(readlink /dt/publish/dt-current) != "$active" ]]
if [[ $# == 3 && $(basename "$3") == test-dt-setup-disk.py ]]; then
    setup "$one" verify | grep -F 'legacy bundle'
fi
second=$(readlink /dt/publish/dt-current)
setup "$three" update
[[ $(readlink /dt/publish/dt-current) != "$second" ]]
authority | diff -u "$root/authority" -
setup "$three" verify
setup "$three" rollback
[[ $(readlink /dt/publish/dt-current) == "$second" ]]
setup "$two" rollback
[[ $(readlink /dt/publish/dt-current) == "$active" ]]
authority | diff -u "$root/authority" -
setup "$one" verify
echo 'PASS two updates and two ordered rollbacks with unchanged authority/key hashes'

sed -i 's/"coexist"/"cutover"/' "$one/dt-setup.conf"
apply_request "$one" cutover
reload_output=$(env PATH="$root_bin:$PATH" bash "$root/apply")
printf '%s\n' "$reload_output"
wait_http /catalogs/general/catalog.json 404
setup "$one" verify
backup=$(sed -n 's/^backup=//p' <<<"$reload_output")
awk '/^Rollback \(substitute/{p=1; next} p' "$one/admin-request.txt" |
    sed "s@/etc/nginx/ue-dt-updates.before.REPLACE_WITH_PRINTED_SUFFIX@$backup@" > "$root/root-rollback"
env PATH="$root_bin:$PATH" bash "$root/root-rollback"
wait_http /catalogs/general/catalog.json 200
sed -i 's/"cutover"/"coexist"/' "$one/dt-setup.conf"
setup "$one" verify
echo 'PASS cutover and administrator rollback'

setup "$one" rollback
[[ ! -L /dt/ue-dt-updates && -f /dt/incoming/original && ! -e /dt/publish/dt-current ]]
[[ -z $(ss -H -ltn 'sport = :18500') ]]
[[ $(code /catalogs/general/catalog.json) == 200 ]]
authority | diff -u "$root/authority" -
setup "$one" install
setup "$one" verify
authority | diff -u "$root/authority" -
echo 'PASS initial rollback and reinstall preserve authority and keys'

# The real format-transition rehearsal requires a legacy first bundle and an archive-capable second bundle.
capability='release format reports the current catalog schema and support for catalog schema 2.'
old_help=$(as_user "$one/server-linux-x64/UeDtLauncher.DistributionServer" --help)
new_help=$(as_user "$two/server-linux-x64/UeDtLauncher.DistributionServer" --help)
if [[ $old_help != *"$capability"* && $new_help == *"$capability"* ]]; then
    lifecycle=/dt/release-lifecycle-proof
    install -d -o uedt-fixture -g uedt-fixture -m 0700 "$lifecycle"
    original_active=$(readlink /dt/publish/dt-current)
    setup "$two" update
    server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
    launcher=/dt/publish/dt-current/linux-x64/UeDtLauncher
    config=/dt/config/server.json
    as_user "$server" usage --config "$config" > "$root/usage.json"
    as_user "$server" release prune --dry-run --config "$config" > "$root/preview.json"
    [[ $(as_user "$server" release format --config "$config") == 1 ]]
    setup "$one" rollback
    [[ $(readlink /dt/publish/dt-current) == "$original_active" ]]
    setup "$one" verify
    echo 'PASS preview and usage allow rollback to the legacy server'

    setup "$two" update
    incoming=/dt/store/incoming/release-lifecycle
    as_user mkdir "$incoming"
    as_user python3 -c 'import sys,zipfile; z=zipfile.ZipFile(sys.argv[1],"x"); z.writestr("game.bin",b"fixture"); z.close()' "$incoming/fixture.zip"
    track=(--project-id demo --environment prod --channel stable --platform linux-x64 --version 1.0.0)
    as_user "$launcher" release-metadata --zip "$incoming/fixture.zip" "${track[@]}" --entry-point game.bin --output "$incoming/release.json"
    job=$(as_user "$server" ingest "$incoming" --config "$config" | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])')
    as_user "$server" approve "$job" --config "$config"
    as_user python3 -B /dt/tools/dt-setup-cron.py stop
    as_user "$server" backup create --output "$lifecycle/pre-upgrade" --config "$config"
    as_user "$server" backup verify --backup "$lifecycle/pre-upgrade" --config "$config"
    as_user "$server" release delete "${track[@]}" --plan "$lifecycle/delete.json" --config "$config"
    if [[ -n $harness ]]; then
        sha256sum /dt/store/authority/HEAD /dt/.dt-setup/state.json > "$root/before-pending-archive"
        pending_active=$(readlink /dt/publish/dt-current)
        as_user python3 - "$server" "$config" "$lifecycle/delete.json" <<'PYTHON'
import os
import subprocess
import sys

sys.path.insert(0, "/dt/tools")
import dt_setup_guard

# Take exactly the legacy guard's lease, then attempt real archive apply before exec.
state = dt_setup_guard.read_control(dt_setup_guard.STATE)
lease = dt_setup_guard.admit_legacy(state["store_id"])
try:
    result = subprocess.run(
        [sys.argv[1], "release", "delete", "--apply", "--plan", sys.argv[3], "--confirm", "--config", sys.argv[2]],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
    if result.returncode == 0 or b"release-maintenance-lock" not in result.stderr:
        raise RuntimeError("Archive apply crossed legacy admission's shared lease")
finally:
    os.close(lease)
PYTHON
        [[ ! -e /dt/store/.release-retention.json ]]
        sha256sum -c "$root/before-pending-archive"
        echo 'PASS legacy startup admission holds the shared lease before server handoff'
        as_user python3 - "$harness" "$config" "$lifecycle/delete.json" <<'PYTHON'
import select
import subprocess
import sys

command = [sys.argv[1], "release-retention-crash", sys.argv[2], sys.argv[3], "journal-written"]
child = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
try:
    ready, _, _ = select.select([child.stdout], [], [], 30)
    if not ready or child.stdout.readline() != b"RELEASE-MAINTENANCE journal-written\n":
        raise RuntimeError("Owned archive apply did not reach its pre-HEAD boundary")
finally:
    child.kill()
    child.wait(timeout=10)
PYTHON
        sha256sum /dt/store/.release-retention.json >> "$root/before-pending-archive"
        expect_failure setup "$one" rollback > "$root/blocked-pending-archive" 2>&1
        grep -qF 'Release retention journal requires a compatible server' /dt/.dt-setup/cron.log
        sha256sum -c "$root/before-pending-archive"
        [[ $(readlink /dt/publish/dt-current) == "$pending_active" && ! -e /dt/.dt-setup/pending.json ]]
        [[ -z $(ss -H -ltn 'sport = :18500') ]]
        echo 'PASS retained legacy setup cannot start while the schema-1 archive journal is pending'
    else
        as_user "$server" release delete --apply --plan "$lifecycle/delete.json" --confirm --config "$config"
    fi
    as_user python3 -B /dt/tools/dt-setup-cron.py start
    wait_http /api/v1/catalog 401
    [[ $(as_user "$server" release format --config "$config") == 2 && ! -e /dt/store/.release-retention.json ]]
    as_user python3 -c 'import json,sys; p=sys.argv[1]; data=json.load(open(p)); data["releaseRetention"]={"maxReleasesPerTrack":4,"archiveDays":7}; open(p,"w").write(json.dumps(data))' "$config"
    setup "$two" verify
    upgraded_active=$(readlink /dt/publish/dt-current)
    service_before=$(ss -H -ltnp 'sport = :18500')
    sha256sum /dt/.dt-setup/state.json /dt/store/authority/HEAD > "$root/before-blocked-rollback"
    expect_failure setup "$two" rollback > "$root/blocked-rollback" 2>&1
    grep -qF 'Rollback refused before stopping the service' "$root/blocked-rollback"
    grep -qF 'pre-upgrade backup' "$root/blocked-rollback"
    # The retained older script validates the outer HEAD before it can open a rollback transaction.
    expect_failure setup "$one" rollback > "$root/blocked-legacy-entrypoint" 2>&1
    grep -qF 'Invalid authority HEAD schema' "$root/blocked-legacy-entrypoint"
    [[ $(readlink /dt/publish/dt-current) == "$upgraded_active" && ! -e /dt/.dt-setup/pending.json ]]
    [[ $(ss -H -ltnp 'sport = :18500') == "$service_before" ]]
    sha256sum -c "$root/before-blocked-rollback"
    setup "$two" verify
    echo 'PASS archive format transition refuses legacy rollback before touching the active service'
fi

# Test against an earlier bundle so a schema-2 marker alone cannot authorize schema 3.
project_capability='release format supports catalog schema 3 for project information.'
if [[ $old_help != *"$project_capability"* && $new_help == *"$project_capability"* ]]; then
    setup "$two" update
    server=/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer
    launcher=/dt/publish/dt-current/linux-x64/UeDtLauncher
    config=/dt/config/server.json
    incoming=/dt/store/incoming/project-info-proof
    as_user mkdir "$incoming"
    as_user python3 -c 'import sys,zipfile; z=zipfile.ZipFile(sys.argv[1],"x"); z.writestr("game.bin",b"fixture"); z.close()' "$incoming/fixture.zip"
    as_user "$launcher" release-metadata --zip "$incoming/fixture.zip" --project-id project-info-proof \
        --platform linux-x64 --version 1.0.0 --entry-point game.bin --output "$incoming/release.json"
    job=$(as_user "$server" ingest "$incoming" --config "$config" | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])')
    as_user "$server" approve "$job" --config "$config"
    cat > "$root/project-info-selection-race.py" <<'PYTHON'
import fcntl
import importlib.util
from pathlib import Path
import subprocess
import sys

script, operation, server, config = sys.argv[1:]
script = Path(script)
sys.path.insert(0, str(script.parent))
spec = importlib.util.spec_from_file_location("fixture_dt_setup", str(script))
setup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(setup)

def before_service(self, mode, restart):
    # This is the former gap after the compatibility check and before stopping the live service.
    with open("/dt/store/.catalog-format.lock", "rb") as probe:
        try:
            fcntl.flock(probe, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            pass
        else:
            raise AssertionError("Installer released the catalog format lock before service selection")
    claim = subprocess.run(
        ["script", "-q", "-e", "-c", server + " project-info set --project project-info-proof "
         "--display-name Raced --config " + config, "/dev/null"],
        input=b"project-info-proof\n", stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20)
    if claim.returncode == 0 or b"Type the project ID" not in claim.stdout or b"ERROR [catalog-format-lock]" not in claim.stdout:
        raise AssertionError("Confirmed project info could cross the publish selection guard")
    raise setup.SetupError("fixture stopped before service mutation")

setup.Transaction.service = before_service
sys.argv = [str(script), operation]
sys.exit(setup.main())
PYTHON
    service_before=$(ss -H -ltnp 'sport = :18500')
    prior_publish=$(readlink /dt/publish/dt-current)
    sha256sum /dt/store/authority/HEAD /dt/.dt-setup/state.json > "$root/before-project-info-race"
    for operation in update rollback; do
        bundle=$three
        [[ $operation != rollback ]] || bundle=$two
        expect_failure as_user python3 -B "$root/project-info-selection-race.py" "$bundle/dt-setup.py" \
            "$operation" "$server" "$config" > "$root/project-info-race-$operation" 2>&1
        grep -qF 'fixture stopped before service mutation' "$root/project-info-race-$operation"
        [[ $(ss -H -ltnp 'sport = :18500') == "$service_before" ]]
        [[ $(readlink /dt/publish/dt-current) == "$prior_publish" && ! -e /dt/.dt-setup/pending.json ]]
        sha256sum -c "$root/before-project-info-race"
    done
    echo 'PASS first project info change cannot cross update or rollback compatibility checks'

    if [[ $old_help == *"$capability"* || $(as_user "$server" release format --config "$config") == 1 ]]; then
        setup "$two" rollback
        expect_failure bash -c 'printf "project-info-proof\n" | runuser -u uedt-fixture -- script -q -e -c "$1" /dev/null' \
            _ "$prior_publish/server-linux-x64/UeDtLauncher.DistributionServer project-info set --project project-info-proof --display-name Stale --config $config" > "$root/project-info-stale" 2>&1
        grep -qF 'Type the project ID' "$root/project-info-stale"
        grep -qF 'ERROR [catalog-format-inactive-publish]' "$root/project-info-stale"
        as_user "$prior_publish/server-linux-x64/UeDtLauncher.DistributionServer" release format --config "$config" |
            grep -xE '1|2'
        setup "$two" update
        echo 'PASS previously selected project info executable cannot upgrade an older active publish'
    fi

    printf 'project-info-proof\n' | as_user script -q -e -c \
        "$server project-info set --project project-info-proof --display-name Changed --config $config" /dev/null
    [[ $(as_user "$server" release format --config "$config") == 3 ]]
    sha256sum /dt/store/authority/HEAD > "$root/project-info-head"

    as_user python3 -B /dt/tools/dt-setup-cron.py stop
    [[ -z $(ss -H -ltn 'sport = :18500') ]]
    as_user env LC_ALL=C "$two/dt-setup.sh" update
    wait_http /api/v1/catalog 401
    setup "$two" verify
    sha256sum -c "$root/project-info-head"

    second=$(readlink /dt/publish/dt-current)
    as_user env LC_ALL=C "$three/dt-setup.sh" update
    [[ $(readlink /dt/publish/dt-current) != "$second" ]]
    wait_http /api/v1/catalog 401
    setup "$three" verify
    setup "$three" rollback
    [[ $(readlink /dt/publish/dt-current) == "$second" ]]
    setup "$two" verify
    service_before=$(ss -H -ltnp 'sport = :18500')
    expect_failure setup "$two" rollback > "$root/blocked-project-info-rollback" 2>&1
    grep -qF 'Rollback refused before stopping the service' "$root/blocked-project-info-rollback"
    [[ $(readlink /dt/publish/dt-current) == "$second" && ! -e /dt/.dt-setup/pending.json ]]
    [[ $(ss -H -ltnp 'sport = :18500') == "$service_before" ]]
    incompatible=$root/incompatible-update
    cp -a "$one" "$incompatible"
    for helper in dt-setup.sh dt-setup.py dt_setup_guard.py; do
        cp "$two/$helper" "$incompatible/$helper"
        (cd "$incompatible"; sed -i "/  $helper\$/d" SHA256SUMS; sha256sum "$helper" >> SHA256SUMS)
    done
    expect_failure setup "$incompatible" update > "$root/blocked-project-info-update" 2>&1
    grep -qF 'Invalid authority HEAD schema' "$root/blocked-project-info-update"
    [[ $(readlink /dt/publish/dt-current) == "$second" && ! -e /dt/.dt-setup/pending.json ]]
    [[ $(ss -H -ltnp 'sport = :18500') == "$service_before" ]]
    as_user "$server" project-info show --project project-info-proof --config "$config" |
        python3 -c 'import json,sys; assert json.load(sys.stdin)["info"]["current"]["displayName"]=="Changed"'
    sha256sum -c "$root/project-info-head"
    echo 'PASS schema-3 project info through dt-setup restart, update and capability-checked rollback'
fi
