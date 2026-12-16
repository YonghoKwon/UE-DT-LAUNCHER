"""Copyable operator blocks used by the public and private rollout guides."""

from importlib import import_module
import base64
import gzip
import hashlib
from io import BytesIO
import re
import shlex
import textwrap


error_blocks = import_module("operator-error-blocks")


def server_step(operation, args, tool_directory, tool_hash, manifest_hash, version, bundle_hash):
    call = 'python3 -I -B "$tool/rollout-guide.py" {} {} {} {}'.format(operation, manifest_hash, version, bundle_hash)
    if args:
        call += " " + args
    values_required = operation in {"preflight", "apply", "verify", "rollback", "stage-launchers"}
    script = r"""(
  tool={directory}; fail() {{ local share; share=$(umask 077; mktemp -- /tmp/uedt-guide.XXXXXXXX.share.log) && printf '%s\n' "$3" >"$share" || share='전달용 로그를 기록할 수 없습니다.'; printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' "단계: $1   종료 코드: $2" "원인: $3" "로그: $share" '===== 끝 =====' >&2; exit "$2"; }}{values_guard}
  if [[ -d $tool && ! -L $tool && -O $tool && -f $tool/rollout-guide.py && ! -L $tool/rollout-guide.py ]] && (cd -- "$tool" && printf '%s  rollout-guide.py\n' '{sha}' | sha256sum --strict --check --status)
  then {call}; else fail prepare 1 '1장 2단계에서 승인 도구를 준비하세요.'; fi
) && :"""
    values_guard = (''' ; [[ -f "$HOME/uedt-server-values.json" && ! -L "$HOME/uedt-server-values.json" ]] || fail values 2 '값 세팅 블록부터 실행' '''
                    if values_required else "")
    if operation == "extract":
        values_guard = '''; [[ ${server_setup_archive:-} = /* ]] || fail extract 2 '값 세팅 블록부터 실행' '''
    return script.format(directory=tool_directory, values_guard=values_guard, sha=tool_hash, call=call)


def linux_new_install_step(install_root, archive_sha):
    return r"""uedt-linux-install() (
  set -o pipefail; umask 077 || exit $?
  if [[ $# != 1 || $EUID == 0 ]]; then printf '%s\n' '등록 계정으로 uedt-linux-install <새 PC 이름>을 실행하세요.' >&2; exit 2; fi
  upload="$HOME/uedt-upload"; zip="$upload/launcher-linux-x64.zip"
  owner_fix() { printf '관리자 계정에서 실행 · chown -- %q %q && chmod %s -- %q\n' "$(id -un)" "$1" "$2" "$1" >&2; exit 1; }
  [[ -d $upload && ! -L $upload ]] || { printf '링크 없는 반입 폴더를 확인하세요 · %s\n' "$upload" >&2; exit 1; }
  [[ -O $upload ]] || owner_fix "$upload" 0700
  [[ -f $zip && ! -L $zip && $(stat -c %h -- "$zip") == 1 ]] || { printf '링크 없는 일반 ZIP 파일을 확인하세요 · %s\n' "$zip" >&2; exit 1; }
  [[ -O $zip ]] || owner_fix "$zip" 0600
  work=$(mktemp -d -- "$HOME/.uedt-install.XXXXXXXX") || exit $?; trap 'rm -rf -- "$work"' EXIT
  cp -P -- "$zip" "$work/approved.zip" && [[ -f $work/approved.zip && ! -L $work/approved.zip ]] || exit $?
  (cd -- "$work" && printf '%s  approved.zip\n' '{sha}' | sha256sum -c --strict --quiet) || exit $?
  python3 -I -B -m zipfile -e "$work/approved.zip" "$work" || exit $?
  python3 -I -B "$work/rollout-linux-install.py" --new "$upload" {root} "$1" || exit $?
)""".replace("{sha}", archive_sha).replace("{root}", install_root)


def pinned_linux_setup_step(stage, command, prefix, wrapper, size, sha, archive_sha, values):
    settings = "; ".join("{}={}".format(key, value) for key, value in values.items())
    return r"""( umask 077; {settings}
  fail() {{ local log share=-; log=$4; if [[ -z $log ]]; then log=$(mktemp -- /tmp/uedt-linux-guide.XXXXXXXX.log) || log=; fi; if [[ -n $log ]] && (set -o noclobber; printf '%s\n' "$3" >"$log.share.log"); then share=$log.share.log; fi; printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' "단계: $1   종료 코드: $2" "원인: $3" "로그: $share" '===== 끝 =====' >&2; exit "$2"; }}; [[ $EUID -ne 0 && -n ${{HOME:-}} && -O $HOME && ! -L $HOME ]] && linux_tools=$(mktemp -d -- "$HOME/{prefix}XXXXXXXX") || fail linux-prepare "$?" '비root 등록 계정의 홈에 승인 도구를 준비할 수 없습니다.' ''; trap 'rm -rf -- "$linux_tools"' EXIT; trap 'exit 129' HUP; trap 'exit 130' INT; trap 'exit 143' TERM
  log=$(mktemp -- /tmp/uedt-linux-prepare.XXXXXXXX.log) || fail linux-prepare "$?" '도구 준비 로그를 만들 수 없습니다.' ''; (cd -- "$linux_tools" && [[ -f $upload/launcher-linux-x64.zip && ! -L $upload/launcher-linux-x64.zip ]] && cp -- "$upload/launcher-linux-x64.zip" . && printf '%s  launcher-linux-x64.zip\n' '{archive_sha}' | sha256sum --strict --check && python3 -I -B -m zipfile -e launcher-linux-x64.zip . && sha256sum --strict --check launcher-linux-x64.tar.gz.sha256) >"$log" 2>&1 || fail linux-prepare "$?" '반입한 ZIP과 승인 해시를 확인하세요.' "$log"; rm -f -- "$log"
  tool="$linux_tools/{wrapper}"; scratch="$linux_tools/call"; [[ -f $tool && ! -L $tool ]] && mkdir -- "$scratch" && cp -- "$tool" "$scratch/{wrapper}" && [[ $(stat -c %s -- "$scratch/{wrapper}") == {size} ]] && hash=$(sha256sum -- "$scratch/{wrapper}") && [[ ${{hash%% *}} == {sha} ]] || fail linux-setup 2 '이 가이드의 승인 ZIP과 도구 해시를 확인하세요.' ''
  env -u BASH_ENV bash "$scratch/{wrapper}" "$linux_tools" '{prefix}' {stage} {command} ) && :""".format(
        prefix=prefix, wrapper=wrapper, size=size, sha=sha, archive_sha=archive_sha,
        settings=settings, stage=stage, command=command)


def windows_setup_step(stage, reason, commands):
    return "\n".join(["try {", *("    " + line for line in commands), r"""} catch { $global:LASTEXITCODE = 1; $share = '전달용 로그를 기록할 수 없습니다.'
    try { $log = [IO.Path]::GetTempFileName(); [IO.File]::WriteAllText($log, $_.Exception.Message, [Text.UTF8Encoding]::new($false)); [IO.File]::WriteAllText("$log.share.log", '%s', [Text.UTF8Encoding]::new($false)); $share = "$log.share.log" } catch {}
    [Console]::Error.WriteLine((@('===== 오류 (이 부분을 복사해서 전달) =====','단계: %s   종료 코드: 1','원인: %s',"로그: $share",'===== 끝 =====') -join [Environment]::NewLine))
}""" % (reason, stage, reason)])


def linux_guide_steps(version, commit, hashes, site):
    save = error_blocks.guarded_bash("""(
  umask 077
  uedt_run linux-values python3 -I -B - linux uedt-linux-values.json \
    "account=$1" "launcher=$2" "config=$3" version={version} commit={commit} <<'UEDT_VALUES'
{write}UEDT_VALUES
)""".format(version=version, commit=commit, write=WRITE_VALUES))
    # The old Linux bootstrap cannot fetch a separate verifier. Carry the
    # reviewed commands in the approved guide and use the login shell's stdin.
    dispatch = ["stage=$1; shift", 'case "$stage" in']
    for operation, script in (("values", save), ("update", linux_update(version, commit, hashes)),
                              ("cleanup", linux_cleanup(version, commit, hashes)),
                              ("installed-apps", linux_installed_apps(version, commit, hashes)),
                              ("uninstall", linux_uninstall(version, commit, hashes))):
        dispatch.extend((operation + ")", script, ";;"))
    dispatch.extend(("*) exit 2 ;;", "esac"))
    code = ("\n".join(dispatch) + "\n").encode("utf-8")
    compressed = BytesIO()
    with gzip.GzipFile(fileobj=compressed, mode="wb", mtime=0) as stream:
        stream.write(code)
    encoded = base64.b64encode(compressed.getvalue()).decode("ascii")
    payload = "linux_guide_payload='" + "\n".join(textwrap.wrap(encoded, 2800)) + "'"
    checksum = hashlib.sha256(code).hexdigest()

    def invoke(operation, args=""):
        return r"""(
  set -o pipefail; script=$(printf '%s' "${{linux_guide_payload:-}}" | base64 -d | gzip -dc 2>/dev/null); hash=$(printf '%s\n' "$script" | sha256sum)
  if [[ ${{hash%% *}} == {sha} ]]; then env -u BASH_ENV bash -c "$script" uedt-linux {operation}{args}
  else reason='3장 값 세팅 블록부터 실행하세요.'; share=$(umask 077; mktemp -- /tmp/uedt-linux-values.XXXXXXXX.share.log) && printf '%s\n' "$reason" >"$share"; printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' '단계: values   종료 코드: 2' "원인: $reason" "로그: ${{share:--}}" '===== 끝 =====' >&2; exit 2; fi
) && :""".format(sha=checksum, operation=operation, args=args)

    values = {"account": '"$(id -un)"', "launcher": '"$HOME/uedt-launcher/UeDtLauncher"',
              "config": '"$HOME/uedt-launcher/launcher.config.json"'}
    if site:
        values = {field: shlex.quote(site[field]) for field in values}
    setup = ["{}={}".format(field, value) for field, value in values.items()]
    setup.extend((payload, invoke("values", ' "$account" "$launcher" "$config"')))
    return "\n".join(setup), invoke("update"), invoke("cleanup"), invoke("installed-apps"), invoke("uninstall")


WRITE_VALUES = """import json, os, pwd, re, sys, tempfile
from pathlib import Path
name, target = sys.argv[1:3]
values = dict(item.split("=", 1) for item in sys.argv[3:])
if values.get("previousConfig") == "":
    del values["previousConfig"]
account = pwd.getpwuid(os.getuid())
home = Path(account.pw_dir)
def require(ok, message):
    if not ok:
        sys.exit(message)
require(os.getuid() == os.geteuid() != 0 and account.pw_name == values.get("account")
        and re.fullmatch(r"[a-z_][a-z0-9_.-]{0,63}", account.pw_name)
        and str(home) == os.environ.get("HOME") and home.resolve() == home
        and home.stat().st_uid == os.getuid() and not home.stat().st_mode & 0o022,
        "지정한 비root 계정의 로그인 홈에서 실행하세요.")
version_pattern = r"(?:0|[1-9][0-9]{0,8})(?:[.](?:0|[1-9][0-9]{0,8})){2}"
for field, pattern in (("version", version_pattern),
                       ("previousVersion", version_pattern),
                       ("sha256", r"[a-f0-9]{64}"), ("commit", r"[a-f0-9]{40}")):
    if field in values:
        require(re.fullmatch(pattern, values[field]), field + " 형식을 확인하세요.")
required = ("archive",) if name == "server" else ("launcher", "config")
for field in required + (("previousConfig",) if "previousConfig" in values else ()):
    value = values.get(field, "")
    path = Path(value)
    require(path.is_absolute() and path.resolve() == path and path.is_file() and ".." not in path.parts
            and not any(ord(char) < 32 or ord(char) == 127 for char in value),
            field + "의 실제 절대 파일 경로를 확인하세요.")
path = home / target
fd, temporary = tempfile.mkstemp(prefix="." + target + ".", dir=str(home))
try:
    with os.fdopen(fd, "w", encoding="utf-8") as output:
        json.dump({"schemaVersion": 1, name: values}, output, ensure_ascii=False)
        output.flush()
        os.fsync(output.fileno())
    os.replace(temporary, str(path))
finally:
    if os.path.exists(temporary):
        os.unlink(temporary)
print("OK values=" + str(path))
"""


READ_VALUES = """import json, os, pwd, re, stat, sys
from pathlib import Path
name, target, version, fingerprint = sys.argv[1:]
try:
    fd = os.open(target, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or stat.S_IMODE(info.st_mode) != 0o600
                or info.st_uid != os.getuid() or info.st_nlink != 1):
            raise ValueError()
        data = json.loads(stream.read(32768).decode("utf-8"))
    value = data[name]
    account = pwd.getpwuid(os.getuid())
    field = "sha256" if name == "server" else "commit"
    if (data["schemaVersion"] != 1 or value["version"] != version or value[field] != fingerprint
            or value["account"] != account.pw_name or os.getuid() == 0 or os.getuid() != os.geteuid()
            or os.environ.get("HOME") != account.pw_dir):
        raise ValueError()
    fields = ("archive",) if name == "server" else ("launcher", "config")
    for key in fields:
        path = Path(value[key])
        if (not path.is_absolute() or path.resolve() != path or not path.is_file()
                or re.search(r"[\\x00-\\x1f\\x7f]", value[key])):
            raise ValueError()
    print("\\n".join(value[key] for key in fields))
except (OSError, ValueError, TypeError, KeyError):
    sys.exit(1)
"""


LINUX_PATH_GUARD = """import os, shlex, stat, sys
from pathlib import Path
launcher, config = map(Path, sys.argv[1:])
uid = os.geteuid()
for path in (launcher, config):
    for folder in reversed(path.parents):
        info = folder.lstat()
        if not stat.S_ISDIR(info.st_mode):
            sys.exit("링크 없는 상위 폴더를 확인하세요 · " + str(folder))
        bits = info.st_mode & 0o022
        if bits and not (folder != path.parent and info.st_uid == 0 and info.st_mode & stat.S_ISVTX):
            mode = {0o002: "o-w", 0o020: "g-w", 0o022: "go-w"}[bits]
            command = "chmod " + mode + " -- " + shlex.quote(str(folder))
            sys.exit("공유 쓰기 폴더 " + shlex.quote(str(folder)) + " · "
                     + (command if info.st_uid == uid else "관리자에게 요청: " + command))
        if info.st_uid not in (0, uid):
            sys.exit("상위 폴더 소유자를 확인하세요 · " + str(folder))
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid not in ((uid,) if path == config else (0, uid))
            or info.st_mode & 0o022 or info.st_nlink != 1):
        sys.exit("파일 소유자와 권한을 확인하세요 · " + str(path))
if not os.access(str(launcher), os.X_OK):
    sys.exit("런처 실행 권한을 확인하세요 · " + str(launcher))
"""


def read_values(name, version, fingerprint, variable):
    path = '"$HOME/uedt-{}-values.json"'.format(name)
    return """  {}=$(python3 -I -B - {} {} '{}' '{}' <<'UEDT_VALUES'
{}UEDT_VALUES
  ) || {{ uedt_error values 2 - '값 세팅 블록부터 실행'; exit 2; }}""".format(
        variable, name, path, version, fingerprint, READ_VALUES)


LINUX_APPROVED_SLOT = r"""import hashlib, json, os, re, stat, subprocess, sys
from pathlib import Path
from urllib.parse import urlsplit

base, config, version, general_sha, developer_sha = sys.argv[1:]
base = Path(base)

def fail(message, rc=1):
    print(message, file=sys.stderr)
    sys.exit(rc)

def checked_file(path):
    for folder in reversed(path.parents):
        info = folder.lstat()
        sticky = folder != path.parent and info.st_uid == 0 and info.st_mode & stat.S_ISVTX
        if not stat.S_ISDIR(info.st_mode) or info.st_uid not in (0, os.getuid()) or (info.st_mode & 0o022 and not sticky):
            raise ValueError("슬롯의 상위 폴더 소유자와 쓰기 권한을 확인하세요.")
    fd = os.open(str(path), os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    stream = os.fdopen(fd, "rb")
    info = os.fstat(fd)
    if not stat.S_ISREG(info.st_mode) or info.st_uid not in (0, os.getuid()) or info.st_mode & 0o022 or info.st_nlink != 1:
        stream.close()
        raise ValueError("슬롯 파일의 소유자, 링크 수 또는 권한을 확인하세요.")
    return stream

def unique_object(items):
    result = dict(items)
    if len(result) != len(items):
        raise ValueError("슬롯 상태에 중복 항목이 있습니다.")
    return result

try:
    profile, sha = {"UeDtLauncher": ("general", general_sha),
                    "UeDtLauncher.Developer": ("developer", developer_sha)}[base.name]
    result = subprocess.run([str(base), "--active-launcher-path", "--config", config],
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
    if result.returncode != 0:
        legacy = (result.returncode == 1 and not result.stdout and
                  b"Unknown command. Use --help to list supported commands." in result.stderr.splitlines())
        if not legacy:
            sys.stderr.buffer.write(result.stderr)
            sys.exit(result.returncode if result.returncode > 0 else 1)
        print("구형 기본 런처(rc 1) · 승인된 활성 슬롯을 확인합니다.", file=sys.stderr)
    state_dir = base.parent / "launcher-update-state"
    marker = state_dir / (profile + ".json")
    with checked_file(marker) as stream:
        state_bytes = stream.read(1024 * 1024 + 1)
    if len(state_bytes) > 1024 * 1024:
        fail("슬롯 상태 파일 크기를 확인하세요.")
    state = json.loads(state_bytes.decode("utf-8"), object_pairs_hook=unique_object)
    slot = state.get("active")
    attempt = state.get("acceptedAttempt")
    if (type(state.get("schema")) is not int or state["schema"] != 1 or
            state.get("pending") is not None or state.get("trial") is not None or
            not re.fullmatch(r"[a-f0-9]{32}", attempt or "") or
            not isinstance(slot, dict) or slot.get("version") != version or
            not re.fullmatch(r"[a-f0-9]{64}", slot.get("manifestHash") or "")):
        fail("승인된 활성 슬롯이 없습니다. 같은 등록으로 런처를 다시 시작하세요.")
    origin = urlsplit(slot.get("origin") or "")
    if origin.scheme not in ("http", "https") or not origin.netloc:
        fail("활성 슬롯의 서버 출처를 확인하세요.")
    try:
        with checked_file(state_dir / (attempt + ".confirmed")) as stream:
            proof_bytes = stream.read(4097)
    except FileNotFoundError:
        fail("활성 슬롯의 승인 확인 기록이 없습니다. 같은 등록으로 런처를 다시 시작하세요.")
    if len(proof_bytes) > 4096:
        fail("활성 슬롯의 승인 확인 기록 크기를 확인하세요.")
    proof = json.loads(proof_bytes.decode("utf-8"), object_pairs_hook=unique_object)
    pid = proof.get("pid")
    if (type(pid) is not int or not 0 < pid <= 2147483647 or proof.get("attempt") != attempt or
            proof.get("slot") != slot):
        fail("활성 슬롯과 승인 확인 기록이 일치하지 않습니다.")
    candidate = base.parent / "launcher-versions" / (version + "-" + slot["manifestHash"]) / base.name
    if result.returncode == 0 and result.stdout.decode("utf-8") != str(candidate) + "\n":
        fail("조회 경로와 활성 슬롯 기록이 일치하지 않습니다.")
    with checked_file(candidate) as stream:
        digest = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    if not os.access(str(candidate), os.X_OK) or digest.hexdigest() != sha:
        fail("활성 실행 파일이 승인된 배포본과 다릅니다. 관리자에게 업데이트 상태 확인을 요청하세요.")
    print(str(candidate))
except (OSError, ValueError, AttributeError, KeyError, TypeError, subprocess.TimeoutExpired) as error:
    fail("승인된 활성 슬롯을 확인할 수 없습니다 · " + str(error))
"""


def active_query(version, hashes):
    if hashes is None:
        return '"$launcher" --active-launcher-path --config "$config"'
    general, developer = (hashes[name] for name in ("UeDtLauncher", "UeDtLauncher.Developer"))
    if not all(re.fullmatch(r"[a-f0-9]{64}", digest) for digest in (general, developer)):
        raise ValueError("Invalid approved Linux launcher executable hash.")
    return ("""python3 -I -B - "$launcher" "$config" {} {} {} <<'UEDT_SLOT'
{}UEDT_SLOT
""".format(shlex.quote(version), general, developer, LINUX_APPROVED_SLOT))


LINUX_LEGACY_UPDATE_DIRECTORY = """import json, os, re, stat, sys
from pathlib import Path
launcher, configuration = sys.argv[1:]
root = os.path.dirname(launcher)
profile = 'developer' if sys.argv[1].endswith('.Developer') else 'general'
flags = os.O_RDONLY | os.O_NOFOLLOW | os.O_DIRECTORY
repairs = []
unowned = set()

def object_setting(value):
    if not isinstance(value, dict):
        raise ValueError('expected a settings object')
    return value

def properties(value):
    return {key.lower(): setting for key, setting in object_setting(value).items()}

def json_object(items):
    result = {}
    for key, value in items:
        result.pop(key, None)
        result[key] = value
    return result

def stored_install_path(field, value):
    if not isinstance(value, str) or not os.path.isabs(value):
        sys.exit(configuration + ': ' + field + '의 절대 설치 경로를 확인하세요.')
    return value

def invalid_json_constant(value):
    raise ValueError('invalid JSON constant: ' + value)

def paths(settings):
    for key, default in (('installDir', 'app'), ('stateRootDir', '.state'), ('logDir', 'logs')):
        yield key, settings.get(key.lower(), default), True
    for key in ('catalogPublicKeyPath', 'manifestPublicKeyPath'):
        yield key, settings.get(key.lower()), False
    self_update = settings.get('selfupdate')
    if self_update is not None:
        yield 'selfUpdate.installDir', properties(self_update).get('installdir', 'launcher-update'), True
    security = settings.get('security', {})
    security = properties(security)
    yield 'security.customCaCertificatePath', security.get('customcacertificatepath'), False
    keys = security.get('trustedsigningkeys', [])
    if not isinstance(keys, list):
        raise ValueError('expected a signing key list')
    for key in keys:
        yield 'trustedSigningKeys.publicKeyPath', properties(key).get('publickeypath'), True
    locations = settings.get('portableinstalllocations')
    if locations is not None:
        field = 'portableInstallLocations.installDirectory'
        for location in object_setting(locations).values():
            yield field, stored_install_path(field, properties(location).get('installdirectory')), True
    layouts = settings.get('portableinstalllayouts')
    if layouts is not None:
        field = 'portableInstallLayouts'
        for directory in object_setting(layouts).values():
            yield field, stored_install_path(field, directory), True

def fingerprint(info):
    return identity(info), info.st_size, info.st_mtime_ns, info.st_ctime_ns

def check_configuration():
    scopes = [os.path.join(root, name) for name in ('launcher-update-state', 'launcher-versions', 'staging/launcher')]
    try:
        fd = os.open(configuration, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, encoding='utf-8-sig') as stream:
            before = os.fstat(fd)
            if (not stat.S_ISREG(before.st_mode) or before.st_nlink != 1 or before.st_uid != os.geteuid() or
                    before.st_mode & 0o022):
                raise ValueError('unsafe settings file')
            settings = properties(json.load(stream, object_pairs_hook=json_object, parse_constant=invalid_json_constant))
            if fingerprint(os.fstat(fd)) != fingerprint(before):
                raise ValueError('settings changed while reading')
        for field, value, required in [('config', configuration, True), *paths(settings)]:
            if not required and (value is None or isinstance(value, str) and not value.strip()):
                continue
            if (not isinstance(value, str) or not value.strip() or
                    any(ord(char) < 32 or ord(char) == 127 for char in value)):
                sys.exit(configuration + ': ' + field + ' 설정 경로를 확인하세요.')
            absolute = os.path.join(os.path.dirname(configuration), value)
            for candidate in (os.path.normpath(absolute), str(Path(absolute).resolve())):
                for scope in scopes:
                    if os.path.commonpath((candidate, scope)) in (candidate, scope):
                        sys.exit(configuration + ': ' + field + ' 경로 ' + candidate + ' · 런처 업데이트 폴더와 겹칩니다. ' + scope)
        return fingerprint(before)
    except (OSError, ValueError, RuntimeError):
        sys.exit(configuration + ': 런처 설정 JSON 또는 설정 경로를 확인하세요.')

def mount(descriptor):
    with open('/proc/self/fdinfo/' + str(descriptor)) as info:
        return next(line for line in info if line.startswith('mnt_id:'))

def identity(entry):
    return entry.st_dev, entry.st_ino, entry.st_uid, entry.st_gid, entry.st_mode

def inspect(parent, name, path, children=None):
    try:
        observed = os.stat(name, dir_fd=parent, follow_symlinks=False)
    except OSError:
        return None
    writable = observed.st_mode & 0o022
    try:
        directory = os.open(name, flags, dir_fd=parent)
    except OSError:
        if writable:
            sys.exit(path + ': 런처 업데이트 폴더의 링크 또는 접근 권한을 확인하세요.')
        return None
    try:
        bound = os.fstat(directory)
        mode = stat.S_IMODE(bound.st_mode)
        if identity(bound) != identity(observed) or mount(anchor) != mount(directory):
            if writable or mode & 0o022:
                sys.exit(path + ': 런처 업데이트 폴더의 신원과 마운트를 확인하세요.')
            os.close(directory)
            return None
        if bound.st_uid != os.geteuid() or parent in unowned:
            unowned.add(directory)
        if mode & 0o022:
            if directory in unowned:
                sys.exit(path + ': 현재 계정이 소유한 런처 업데이트 폴더인지 확인하세요.')
            if children is not None and any(not children.fullmatch(item) for item in os.listdir(directory)):
                sys.exit(path + ': 런처 전용 경로인지 확인할 수 없는 파일이 있습니다.')
            repairs.append((parent, name, directory, path, identity(bound), mode))
    except (OSError, StopIteration):
        if writable:
            sys.exit(path + ': 런처 업데이트 폴더의 마운트 또는 접근 권한을 확인하세요.')
        os.close(directory)
        return None
    return directory

def entries(directory, path):
    try:
        return sorted(os.listdir(directory))
    except OSError:
        if any(bound_path == path for _, _, _, bound_path, _, _ in repairs):
            sys.exit(path + ': 런처 업데이트 폴더의 접근 권한을 확인하세요.')
        return []

try:
    anchor = os.open(root, flags)
except OSError:
    sys.exit(0)
state_path = os.path.join(root, 'launcher-update-state')
state = inspect(anchor, 'launcher-update-state', state_path)
if state is not None:
    inspect(state, profile, os.path.join(state_path, profile))

versions_path = os.path.join(root, 'launcher-versions')
slot = re.compile(r'[0-9]+[.][0-9]+[.][0-9]+-[a-fA-F0-9]{64}')
versions = inspect(anchor, 'launcher-versions', versions_path, slot)
if versions is not None:
    for name in entries(versions, versions_path):
        if slot.fullmatch(name):
            inspect(versions, name, os.path.join(versions_path, name))

staging_path = os.path.join(root, 'staging')
if os.path.lexists(os.path.join(staging_path, 'launcher')):
    staging = inspect(anchor, 'staging', staging_path, re.compile('launcher'))
    transfer_path = os.path.join(staging_path, 'launcher')
    cache_name = 'transfer-linux-x64-' + profile
    transfer = inspect(staging, 'launcher', transfer_path, re.compile(re.escape(cache_name))) if staging is not None else None
    cache_path = os.path.join(transfer_path, cache_name)
    digest = re.compile(r'[a-fA-F0-9]{64}')
    cache = inspect(transfer, cache_name, cache_path, digest) if transfer is not None else None
    if cache is not None:
        for name in entries(cache, cache_path):
            if digest.fullmatch(name):
                inspect(cache, name, os.path.join(cache_path, name))

changed = []
if not repairs:
    sys.exit(0)
approved_configuration = check_configuration()
try:
    if fingerprint(os.stat(configuration, follow_symlinks=False)) != approved_configuration:
        raise OSError('settings changed')
except OSError:
    sys.exit(configuration + ': 런처 설정이 바뀌었습니다. 설정을 확인한 뒤 다시 실행하세요.')
try:
    for parent, name, directory, path, bound, mode in repairs:
        if identity(os.stat(name, dir_fd=parent, follow_symlinks=False)) != bound:
            raise OSError('directory changed')
        os.fchmod(directory, mode & ~0o022)
        changed.append((directory, mode))
except OSError:
    for directory, mode in reversed(changed):
        os.fchmod(directory, mode)
    sys.exit(path + ': 런처 업데이트 폴더를 안전하게 변경할 수 없습니다.')
for _, _, _, path, _, _ in repairs:
    print('런처 업데이트 폴더 쓰기 권한 정리: ' + path)
"""


def linux_update(version, commit, hashes=None):
    query = active_query(version, hashes)
    lookup = query + ' 2>>"$log"' if hashes is None else '{\n' + query + '  } 2>>"$log"'
    return error_blocks.guarded_bash("""(
  set +e
  set -o pipefail
  umask 077
{}
  launcher=${{values%%$'\\n'*}}
  config=${{values#*$'\\n'}}
  uedt_run launcher python3 -I -B - "$launcher" "$config" <<'UEDT_PATHS'
{}UEDT_PATHS
  rc=$?
  if (( rc != 0 )); then exit "$rc"; fi
  case "${{launcher##*/}}" in
    UeDtLauncher) edition=General ;;
    UeDtLauncher.Developer) edition=Developer ;;
    *) uedt_error launcher 1 - '기본 런처 파일 이름을 확인하세요.'; exit 1 ;;
  esac
  log=$(mktemp -- "$HOME/uedt-linux-update.XXXXXXXX.log") || {{ uedt_error log 1 - '홈의 로그 쓰기 권한을 확인하세요.'; exit 1; }}
  uedt_run update-permissions python3 -I -B - "$launcher" "$config" <<'UEDT_UPDATE_PERMISSIONS'
{}UEDT_UPDATE_PERMISSIONS
  rc=$?
  if (( rc != 0 )); then exit "$rc"; fi
  for stage in run1 run2; do
    "$launcher" run --no-launch --config "$config" 2>&1 | tee -a -- "$log"
    statuses=("${{PIPESTATUS[@]}}")
    rc=${{statuses[0]}}
    if (( rc != 0 )); then uedt_error "$stage" "$rc" "$log"; exit "$rc"; fi
    if (( statuses[1] != 0 )); then uedt_error log "${{statuses[1]}}" "$log" '로그 쓰기 권한을 확인하세요.'; exit "${{statuses[1]}}"; fi
  done
  active=$({})
  rc=$?
  if (( rc != 0 )) || ! [[ "$active" = /* && "$active" != *$'\\n'* && -f "$active" && -x "$active" &&
                           "${{active##*/}}" = "${{launcher##*/}}" ]]; then
    (( rc != 0 )) || rc=1
    uedt_error active-path "$rc" "$log" '검증된 활성 런처 경로를 찾지 못했습니다.'
    exit "$rc"
  fi
  build=$("$active" --build-info 2>>"$log")
  rc=$?
  printf '%s\\n' "$build" >>"$log"
  if (( rc != 0 )) || ! python3 -I -B -c 'import json, sys
build = json.loads(sys.argv[1])
sys.exit(0 if isinstance(build, dict) and build.get("version") == sys.argv[2]
         and build.get("edition") == sys.argv[3] and build.get("platform") == "linux-x64" else 1)
' "$build" '{}+{}' "$edition" 2>>"$log"; then
    (( rc != 0 )) || rc=1
    uedt_error build "$rc" "$log" '활성 런처의 버전, 커밋 또는 에디션을 확인하세요.'
    exit "$rc"
  fi
  result=$("$active" update-check --expect '{}' --commit '{}' --config "$config" 2>>"$log")
  rc=$?
  if (( rc == 0 )); then
    printf '%s\\n' "$result"
  else
    stage=verify
    if [[ $result =~ ^FAIL\\ stage=([a-z-]+)\\ rc=$rc\\ log=([^[:cntrl:]]+)$ ]]; then
      stage=${{BASH_REMATCH[1]}}
      if [[ ${{BASH_REMATCH[2]}} == /* && -f ${{BASH_REMATCH[2]}} ]]; then log=${{BASH_REMATCH[2]}}; fi
    fi
    uedt_error "$stage" "$rc" "$log"
  fi
  exit "$rc"
)""".format(read_values("linux", version, commit, "values"), LINUX_PATH_GUARD, LINUX_LEGACY_UPDATE_DIRECTORY, lookup,
            version, commit, version, commit))


def linux_installed_apps(version, commit, hashes=None):
    query = active_query(version, hashes)
    lookup = query + ' 2>"$query_log"' if hashes is None else "{\n" + query + '  } 2>"$query_log"'
    return r"""(
  uedt_error() {{ printf 'FAIL %s\n' "$4" >&2; }}
{}
  launcher=${{values%%$'\n'*}}
  config=${{values#*$'\n'}}
  if ! python3 -I -B - "$launcher" "$config" >/dev/null 2>&1 <<'UEDT_PATHS'; then
{}UEDT_PATHS
    printf 'FAIL 기본 런처와 설정 파일의 경로·권한을 확인하세요. %s\n' "$launcher" >&2; exit 1
  fi
  query_log=$(mktemp) || {{ printf 'FAIL 활성 경로 조회에 필요한 임시 파일을 만들 수 없습니다.\n' >&2; exit 1; }}
  trap 'rm -f -- "$query_log"' EXIT
  if active=$({}); then
    :
  else
    rc=$?
    if [[ $rc == 8 && -z $active && $(<"$query_log") == launcher-slot-absent ]]; then
      active=$launcher
    else
      printf 'FAIL 활성 런처를 확인할 수 없습니다. 3장 업데이트 및 확인을 먼저 마치세요.\n' >&2; exit "$rc"
    fi
  fi
  if ! [[ $active = /* && $active != *$'\n'* && -f $active && -x $active &&
          ${{active##*/}} = "${{launcher##*/}}" ]]; then
    printf 'FAIL 검증된 활성 런처 경로를 찾지 못했습니다. 3장 업데이트 및 확인을 먼저 마치세요.\n' >&2; exit 1
  fi
  if [[ $active == "$launcher" ]] && ! "$active" installed-apps --help >/dev/null 2>&1; then
    printf 'FAIL 기본 런처가 설치 목록 조회를 지원하지 않습니다. 3장 업데이트 및 확인을 먼저 마치세요.\n' >&2; exit 1
  fi
  "$active" installed-apps --config "$config"
) && :""".format(read_values("linux", version, commit, "values"), LINUX_PATH_GUARD, lookup)


def linux_uninstall(version, commit, hashes=None):
    query = active_query(version, hashes)
    lookup = query + ' 2>"$query_log"' if hashes is None else "{\n" + query + '  } 2>"$query_log"'
    return r"""(
  uedt_error() {{ printf 'FAIL %s\n' "$4" >&2; }}
{}
  launcher=${{values%%$'\n'*}}
  config=${{values#*$'\n'}}
  if ! python3 -I -B - "$launcher" "$config" >/dev/null 2>&1 <<'UEDT_PATHS'; then
{}UEDT_PATHS
    printf 'FAIL 기본 런처와 설정 파일의 경로·권한을 확인하세요. %s\n' "$launcher" >&2; exit 1
  fi
  query_log=$(mktemp) || {{ printf 'FAIL 활성 경로 조회에 필요한 임시 파일을 만들 수 없습니다.\n' >&2; exit 1; }}
  trap 'rm -f -- "$query_log"' EXIT
  if active=$({}); then
    :
  else
    rc=$?
    if [[ $rc == 8 && -z $active && $(<"$query_log") == launcher-slot-absent ]]; then
      active=$launcher
    else
      printf 'FAIL 활성 런처를 확인할 수 없습니다. 3장 업데이트 및 확인을 먼저 마치세요.\n' >&2; exit "$rc"
    fi
  fi
  if ! [[ $active = /* && $active != *$'\n'* && -f $active && -x $active &&
          ${{active##*/}} = "${{launcher##*/}}" ]]; then
    printf 'FAIL 검증된 활성 런처 경로를 찾지 못했습니다. 3장 업데이트 및 확인을 먼저 마치세요.\n' >&2; exit 1
  fi
  if ! "$active" uninstall --help 2>/dev/null | grep -q '^uninstall \[--plan\]'; then
    printf 'FAIL 활성 런처가 제거 명령을 지원하지 않습니다. 3장 업데이트 및 확인을 먼저 마치세요.\n' >&2; exit 4
  fi
  "$active" uninstall --plan --config "$config" &&
    "$active" uninstall --config "$config"
) && :""".format(read_values("linux", version, commit, "values"), LINUX_PATH_GUARD, lookup)


def linux_cleanup(version, commit, hashes=None):
    verify = "" if hashes is None else """  if [[ "$active" != "$launcher" ]]; then
    uedt_run active-slot "$active" update-check --slot-only --expect '{}' --commit '{}' --config "$config" >"$log"
    rc=$?
    if (( rc != 0 )); then exit "$rc"; fi
  fi
""".format(version, commit)
    query = active_query(version, hashes)
    lookup = query + ' 2>"$log"' if hashes is None else '{\n' + query + '  } 2>"$log"'
    return error_blocks.guarded_bash("""(
{}
  launcher=${{values%%$'\\n'*}}
  config=${{values#*$'\\n'}}
  uedt_run launcher python3 -I -B - "$launcher" "$config" <<'UEDT_PATHS'
{}UEDT_PATHS
  rc=$?
  if (( rc != 0 )); then exit "$rc"; fi
  log=$(mktemp -- "${{TMPDIR:-/tmp}}/uedt-active.XXXXXXXX.log") || {{
    uedt_error active-path 1 - '활성 런처의 조회 로그를 만들 수 없습니다.'
    exit 1
  }}
  if active=$({}); then
    :
  else
    rc=$?
    if [[ $rc == 8 && -z "$active" && $(<"$log") == launcher-slot-absent ]]; then
      active="$launcher"
    else
      uedt_error active-path "$rc" "$log"
      exit "$rc"
    fi
  fi
  if ! [[ "$active" = /* && "$active" != *$'\\n'* && -f "$active" && -x "$active" &&
          "${{active##*/}}" = "${{launcher##*/}}" ]]; then
    uedt_error active-path 1 "$log" '검증된 활성 런처 경로를 찾지 못했습니다.'
    exit 1
  fi
{}  uedt_run log-clean "$active" log clean --config "$config"
)""".format(read_values("linux", version, commit, "values"), LINUX_PATH_GUARD, lookup, verify))
