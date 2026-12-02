#!/usr/bin/env bash
# Disposable Rocky fixture. Run only in a dedicated container with no host services or host /dt mounted.
set -euo pipefail
[[ -d /dt && -z $(ls -A /dt) && $PUBLIC_URL =~ ^http://127\.0\.0\.1:[0-9]+$ ]]
root=$(mktemp -d /var/tmp/uedt-publish.XXXXXXXX)
loop=
backend=
cleanup() {
    local code=$?
    set +e
    if [[ -n $backend ]]; then kill "$backend" 2>/dev/null; wait "$backend"; fi
    nginx -s quit >/dev/null 2>&1
    if [[ -n $loop ]]; then umount /dt && losetup -d "$loop"; fi
    exit "$code"
}
trap cleanup EXIT
trap 'exit 0' TERM INT
truncate -s 16G "$root/data.xfs"
loop=$(losetup --find --show "$root/data.xfs")
mkfs.xfs -q "$loop"
mount -o noatime "$loop" /dt
install -d -m 0700 -o uedt-fixture -g uedt-fixture /dt/store /dt/config /dt/keys
install -d -m 0755 /dt/publish
cp -a /cohort/linux-server /cohort/linux-launcher /dt/publish/
server=/dt/publish/linux-server/UeDtLauncher.DistributionServer
launcher=/dt/publish/linux-launcher/UeDtLauncher
chmod +x "$server" "$launcher"
runuser -u uedt-fixture -- "$launcher" generate-signing-key --private-key /dt/keys/private.pem --public-key /dt/keys/public.pem
cp /dt/keys/public.pem /proof/release-public.pem
chmod 0400 /dt/keys/private.pem

python3 - <<'PY'
import json
import os

settings = {
    "root": "/dt/store", "publicUrl": os.environ["PUBLIC_URL"], "listenUrl": "http://127.0.0.1:18500",
    "signingKeyPath": "/dt/keys/private.pem", "signingKeyId": "release-1",
    "policyPath": "/dt/config/policy.json", "authenticationMode": "request-signature-v1",
    "httpUploads": {"enabled": True}
}
policy = {"clients": [{
    "id": "lab", "addresses": [], "uploadGrants": ["upload:demo:prod:stable"],
    "grants": [{"projectId": "demo", "environment": "prod", "channel": "stable"}]
}]}
for name, value in (("server", settings), ("policy", policy)):
    with open("/dt/config/" + name + ".json", "w", encoding="utf-8") as stream:
        json.dump(value, stream)
PY
chown uedt-fixture:uedt-fixture /dt/config/*.json
chmod 0600 /dt/config/*.json
runuser -u uedt-fixture -- "$server" list --config /dt/config/server.json
install -d -m 0700 -o uedt-fixture -g uedt-fixture /dt/store/ftp-inbox
cp /proof/device-public.json /dt/config/device-public.json
chown uedt-fixture:uedt-fixture /dt/config/device-public.json
chmod 0600 /dt/config/device-public.json
runuser -u uedt-fixture -- "$server" client-key add --client lab --public-key /dt/config/device-public.json --config /dt/config/server.json
install -m 0644 /templates/uedt-signed-proxy.inc /etc/nginx/uedt-signed-proxy.inc
install -m 0644 /templates/cutover/ue-dt-updates.conf /etc/nginx/conf.d/uedt-fixture.conf
cmp /templates/uedt-signed-proxy.inc /etc/nginx/uedt-signed-proxy.inc
cmp /templates/cutover/ue-dt-updates.conf /etc/nginx/conf.d/uedt-fixture.conf
cat >/etc/nginx/nginx.conf <<'NGINX'
user nginx;
worker_processes 1;
events { worker_connections 128; }
http { include /etc/nginx/conf.d/uedt-fixture.conf; }
NGINX
nginx -t
nginx
runuser -u uedt-fixture -- "$server" serve --config /dt/config/server.json &
backend=$!
for attempt in {1..120}; do
    if [[ $(curl --noproxy '*' --silent -o /dev/null -w '%{http_code}' http://127.0.0.1/api/v1/catalog) == 401 ]]; then
        touch /proof/ready
        wait "$backend"
        exit
    fi
    kill -0 "$backend"
    sleep .25
done
exit 1
