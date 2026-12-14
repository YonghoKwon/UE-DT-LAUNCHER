(r=$1
c=$2
[[ -O $r && $(realpath -e -- "$r") = "$r" ]] && cd -- "$r" || exit 4
[[ -O $c && -f $c && $(realpath -e -- "$c") = "$c" && -O UeDtLauncher ]] || exit 4
u=./UeDtLauncher; [[ -f $u && ! -L $u && -x $u ]] || exit 4
python3 -I -B - "$r/UeDtLauncher" "$c" <<'UEDT_INSTALL_PAIR'
import json
import os
import pwd
import stat
import sys

def read_record(path):
    if os.path.abspath(path) != os.path.realpath(path):
        raise ValueError()
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except FileNotFoundError:
        return None
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid()
                or info.st_mode & 0o022 or info.st_size > 2097152):
            raise ValueError()
        record = json.loads(stream.read(2097153).decode("utf-8"))
        if not isinstance(record, dict):
            raise ValueError()
        return record

launcher, config = sys.argv[1:]
account = pwd.getpwuid(os.geteuid())
pairs = []
try:
    local = read_record(".linux-enrollment.json")
    if local is not None:
        if local.get("schema") != 1:
            raise ValueError()
        pairs.append((launcher, local["config"]))
    legacy = read_record(os.path.join(account.pw_dir, "uedt-linux-values.json"))
    if legacy is not None:
        entry = legacy["linux"] if legacy.get("schemaVersion") == 1 else legacy
        if entry.get("account", account.pw_name) != account.pw_name:
            raise ValueError()
        pairs.append((entry["launcher"], entry["config"]))
    current = read_record(os.path.join(account.pw_dir, ".uedt-linux", "install.json"))
    if current is not None:
        if current.get("schema") != 1 or not isinstance(current.get("installations"), list):
            raise ValueError()
        pairs.extend((item["launcher"], item["config"]) for item in current["installations"])
    for pair in pairs:
        if not all(isinstance(path, str) and os.path.isabs(path) for path in pair):
            raise ValueError()
    pairs = [(os.path.realpath(exe), os.path.realpath(cfg)) for exe, cfg in pairs]
except (OSError, ValueError, KeyError, TypeError, AttributeError):
    print("설치 기록을 안전하게 읽을 수 없습니다. 운영자에게 확인하세요.", file=sys.stderr)
    sys.exit(4)
if any((exe == launcher or cfg == config) and (exe, cfg) != (launcher, config)
       for exe, cfg in pairs):
    print("설치 기록과 런처·설정 조합이 다릅니다. 권한을 바꾸지 않았습니다.", file=sys.stderr)
    sys.exit(4)
sys.exit(0 if (launcher, config) in pairs else 3)
UEDT_INSTALL_PAIR
case $? in
  0) ;;
  3) printf '설치 기록 없음\n런처: %s\n설정: %s\n' "$r/UeDtLauncher" "$c"
     printf '같은 설치가 맞으면 y를 입력하세요: '
     if ! IFS= read -r answer || [[ $answer != y ]]; then exit 4; fi ;;
  *) exit 4 ;;
esac
"$u" doctor --online --config "$c" >/dev/null || exit
umask 077; d='staging launcher-update-state launcher-versions staging/launcher'; for p in $d; do
  [[ ! -L $p && ( ! -e $p || -d $p && -O $p ) ]] && ! mountpoint -q "$p" || { echo "$p"; exit 4; }
done; for p in $d; do [[ ! -d $p ]] || chmod go-w -- "$p" || exit; done
for i in 1 2; do ./UeDtLauncher run --no-launch --config "$c" || exit; done
a=$(./UeDtLauncher --active-launcher-path --config "$c") && "$a" update-check --config "$c" )
