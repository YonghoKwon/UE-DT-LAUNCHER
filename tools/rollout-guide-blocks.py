"""Copyable operator blocks used by the public and private rollout guides."""

from importlib import import_module
import re
import shlex


error_blocks = import_module("operator-error-blocks")


def server_step(operation, args, tool_directory, tool_hash, manifest_hash, version, bundle_hash):
    call = 'python3 -I -B "$tool/rollout-guide.py" {} {} {} {}'.format(operation, manifest_hash, version, bundle_hash)
    if args:
        call += " " + args
    values_required = operation in {"preflight", "apply", "verify", "rollback", "stage-launchers"}
    script = r"""(
  tool={directory}; fail() {{ local share; share=$(umask 077; mktemp -- /tmp/uedt-guide.XXXXXXXX.share.log) && printf '%s\n' "$3" >"$share" || share='전달용 로그를 기록할 수 없습니다.'; printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' "단계: $1   종료 코드: $2" "원인: $3" "로그: $share" '===== 끝 =====' >&2; exit "$2"; }}{values_guard}
  if [[ -d $tool && ! -L $tool && -O $tool && -f $tool/rollout-guide.py && ! -L $tool/rollout-guide.py ]] && (cd -- "$tool" && printf '%s  rollout-guide.py\n' '{sha}' | sha256sum --strict --check --status); then
    {call}
  else
    fail prepare 1 '1장 2단계에서 승인 도구를 준비하세요.'
  fi
) && :"""
    values_guard = (''' ; [[ -f "$HOME/uedt-server-values.json" && ! -L "$HOME/uedt-server-values.json" ]] || fail values 2 '값 세팅 블록부터 실행' '''
                    if values_required else "")
    if operation == "extract":
        values_guard = '''; [[ ${server_setup_archive:-} = /* ]] || fail extract 2 '값 세팅 블록부터 실행' '''
    return script.format(directory=tool_directory, values_guard=values_guard, sha=tool_hash, call=call)


def linux_setup_step(stage, command):
    return (r'''( if [[ -n ${linux_tools:-} && -d $linux_tools && ! -L $linux_tools && -O $linux_tools && -f $linux_tools/operator-error.sh && ! -L $linux_tools/operator-error.sh ]]; then _uedt_error_python=$linux_tools/operator_error.py; source "$linux_tools/operator-error.sh" && uedt_run '''
            + stage + " " + command + r'''; else reason='값 세팅 블록부터 실행하고 승인 ZIP을 준비하세요.'; share=$(umask 077; mktemp -- /tmp/uedt-linux-guide.XXXXXXXX.share.log) && printf '%s\n' "$reason" >"$share"; printf '%s\n' '===== 오류 (이 부분을 복사해서 전달) =====' '단계: linux-setup   종료 코드: 2' "원인: $reason" "로그: ${share:--}" '===== 끝 =====' >&2; exit 2; fi ) && :''')


def powershell_guard(stage, body, rc=1):
    return """& {
%s
    $ErrorActionPreference = 'Stop'
    $global:LASTEXITCODE = 0
    try {
%s
    } catch {
        $global:LASTEXITCODE = %s
        & $writeUedtError '%s' %s '-' '' $_
    }
}""" % (error_blocks.powershell_helper(), body.rstrip(), rc, stage, rc)


def guard_template_blocks(guide):
    markers = re.compile(r"^```(bash|powershell)\n# uedt-error ([a-z-]+)([^\n]*)\n(.*?)^```$", re.M | re.S)

    def wrap(match):
        language, stage, declaration, body = match.groups()
        if language == "powershell":
            script = powershell_guard(stage, body)
        elif declaration.strip() == "guarded":
            script = error_blocks.guarded_bash(body.rstrip())
        elif declaration.strip() == "command":
            script = error_blocks.guarded_bash("(\n  uedt_run {} {}\n)".format(stage, body.strip()))
        else:
            variables = declaration.split()
            args = " ".join('"${' + name + '-}"' for name in variables)
            declarations = "".join("{}=${}\n".format(name, index)
                                   for index, name in enumerate(variables, 1))
            script = error_blocks.guarded_bash(
                "(\n  uedt_run {} env -u BASH_ENV bash -euo pipefail -s -- {} <<'UEDT_ACTION'\n"
                "{}{}UEDT_ACTION\n)".format(stage, args, declarations, body))
        return "```{}\n{}\n```".format(language, script)

    return markers.sub(wrap, guide)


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


def values_block(name, approved, site):
    values = dict(approved)
    if site:
        values.update(site)
        assignments = {key: shlex.quote(value) for key, value in values.items()}
    else:
        assignments = {key: shlex.quote(value) for key, value in values.items()}
        assignments["account"] = '"$(id -un)"'
        if name == "server":
            assignments.update(archive='"$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz"', previousConfig="''")
        else:
            assignments.update(launcher='"$HOME/uedt-launcher/UeDtLauncher"',
                               config='"$HOME/uedt-launcher/launcher.config.json"')
    target = "uedt-{}-values.json".format(name)
    fields = " ".join('"{}=${}"'.format(key, key) for key in assignments)
    return error_blocks.guarded_bash("\n".join(["(", "  set -u", "  umask 077"] +
                     ["  {}={}".format(key, value) for key, value in assignments.items()] +
                     ["  uedt_run {}-values python3 -I -B - {} {} {} <<'UEDT_VALUES'".format(name, name, target, fields),
                      WRITE_VALUES.rstrip(), "UEDT_VALUES", ")"]))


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


def linux_update(version, commit, hashes=None):
    run = """    "$launcher" run --no-launch --config "$config" </dev/null >>"$log" 2>&1
    rc=$?""" if hashes is not None else """    "$launcher" run --no-launch --config "$config" 2>&1 | tee -a -- "$log"
    statuses=("${PIPESTATUS[@]}")
    rc=${statuses[0]}"""
    tee_check = "" if hashes is not None else """    if (( statuses[1] != 0 )); then uedt_error log "${statuses[1]}" "$log" '로그 쓰기 권한을 확인하세요.'; exit "${statuses[1]}"; fi
"""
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
  for stage in run1 run2; do
{}
    if (( rc != 0 )); then uedt_error "$stage" "$rc" "$log"; exit "$rc"; fi
{}  done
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
)""".format(read_values("linux", version, commit, "values"), LINUX_PATH_GUARD, run, tee_check, lookup,
            version, commit, version, commit))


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


WINDOWS_UPDATE = r"""& {
__UEDT_REPORTER__
    $ErrorActionPreference = 'Stop'
    $stage = 'input'
    $rc = 1
    $log = '-'
    $oldEncoding = $env:UE_DT_OUTPUT_ENCODING
    $identity = $null
    $configHandle = $null
    $activeHandle = $null
    $fresh = $false
    try {
        if (!$UedtUpdate -or $UedtUpdate.Version -cne '{{VERSION}}' -or $UedtUpdate.Commit -cne '{{COMMIT}}') {
            $rc = 2
            throw '값 세팅 블록부터 실행하세요.'
        }
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        if ($identity.Name -ine $UedtUpdate.Account) { throw '등록한 Windows 계정으로 로그인하세요.' }
        $launcherName = Split-Path -Leaf $UedtUpdate.Launcher
        $edition = switch -CaseSensitive ($launcherName) {
            'UeDtLauncher.exe' { 'General' }
            'UeDtLauncher.Developer.exe' { 'Developer' }
            default { throw '기본 런처 파일 이름을 확인하세요.' }
        }
        foreach ($path in @($UedtUpdate.Launcher, $UedtUpdate.Config)) {
            if ($path -notmatch '^[A-Za-z]:[\\/]' -or $path -match '["\p{Cc}]') { throw '실제 로컬 절대 경로를 지정하세요.' }
            $file = Get-Item -LiteralPath $path -Force
            if ($file.PSIsContainer) { throw '파일 경로를 확인하세요.' }
            for ($entry = $file; $entry; $entry = $(if ($entry -is [IO.FileInfo]) { $entry.Directory } else { $entry.Parent })) {
                if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '링크 없는 경로를 지정하세요.' }
            }
        }
        if ((Get-Acl -LiteralPath $UedtUpdate.Config).GetOwner([Security.Principal.SecurityIdentifier]) -ne $identity.User) {
            throw '등록 설정 파일의 소유자를 확인하세요.'
        }
        $configHandle = [IO.File]::Open($UedtUpdate.Config, 'Open', 'Read', 'Read')
        $stage = 'log'
        $dir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('uedt-update-' + [guid]::NewGuid().ToString('N'))
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        [void][IO.Directory]::CreateDirectory($dir, $acl)
        $log = Join-Path $dir 'active.err.log'
        $out = Join-Path $dir 'active.stdout'
        $env:UE_DT_OUTPUT_ENCODING = 'utf-8'
        $cfg = '"' + $UedtUpdate.Config + '"'
        $stage = 'active-path'
        $p = Start-Process -FilePath $UedtUpdate.Launcher -ArgumentList "--active-launcher-path --config $cfg" -Wait -PassThru -RedirectStandardOutput $out -RedirectStandardError $log
        $rc = $p.ExitCode
        $active = Get-Content -Encoding UTF8 -LiteralPath $out
        if ($rc -eq 8 -and !$active -and (Get-Content -Raw -Encoding UTF8 -LiteralPath $log).Trim() -ceq 'launcher-slot-absent' -and
            $UedtFreshLauncher -and $UedtFreshLauncher.Path -ieq $UedtUpdate.Launcher -and
            $UedtFreshLauncher.Version -ceq $UedtUpdate.Version -and $UedtFreshLauncher.Commit -ceq $UedtUpdate.Commit) {
            $active = $UedtUpdate.Launcher
            $fresh = $true
        } elseif ($rc -ne 0 -or $active -isnot [string] -or $active -notmatch '^[A-Za-z]:[\\/]' -or
            (Split-Path -Leaf $active) -cne $launcherName -or
            !(Test-Path -LiteralPath $active -PathType Leaf)) { throw '검증된 활성 런처를 찾지 못했습니다.' }
        $activeHandle = [IO.File]::Open($active, 'Open', 'Read', 'Read')
        if ($fresh -and (Get-FileHash -LiteralPath $active -Algorithm SHA256).Hash -ine $UedtFreshLauncher.Sha256) {
            throw '신규 배치 후 기본 런처 해시가 달라졌습니다.'
        }
        $stage = 'build'
        $log = Join-Path $dir 'build.err.log'
        $out = Join-Path $dir 'build.stdout'
        $p = Start-Process -FilePath $active -ArgumentList '--build-info' -Wait -PassThru -RedirectStandardOutput $out -RedirectStandardError $log
        $rc = $p.ExitCode
        if ($rc -ne 0) { throw '활성 런처의 빌드 정보를 읽을 수 없습니다.' }
        $build = Get-Content -Raw -Encoding UTF8 -LiteralPath $out | ConvertFrom-Json
        if ($build.version -cne "$($UedtUpdate.Version)+$($UedtUpdate.Commit)" -or
            $build.edition -cne $edition -or $build.platform -cne 'windows-x64') {
            throw '활성 런처의 버전, 커밋 또는 에디션이 승인본과 다릅니다.'
        }
        $stage = 'verify'
        $log = Join-Path $dir 'verify.err.log'
        $out = Join-Path $dir 'verify.stdout'
        if ($fresh) {
            $p = Start-Process -FilePath $active -ArgumentList "doctor --online --config $cfg --format json" -Wait -PassThru -RedirectStandardOutput $out -RedirectStandardError $log
            $rc = $p.ExitCode
            if ($rc -ne 0) { throw "신규 설치의 온라인 진단에 실패했습니다. 진단 출력: $out" }
            $report = Get-Content -Raw -Encoding UTF8 -LiteralPath $out | ConvertFrom-Json
            if (!($report.checks | Where-Object { $_.name -eq 'catalog-online' -and $_.success -eq $true })) {
                throw "등록한 온라인 Catalog 연결을 확인하지 못했습니다. 진단 출력: $out"
            }
            $diagnostic = $out
            $stage = 'active-path'
            $log = Join-Path $dir 'recheck.err.log'
            $out = Join-Path $dir 'recheck.stdout'
            $p = Start-Process -FilePath $active -ArgumentList "--active-launcher-path --config $cfg" -Wait -PassThru -RedirectStandardOutput $out -RedirectStandardError $log
            $rc = $p.ExitCode
            if ($rc -ne 8 -or (Get-Item -LiteralPath $out).Length -ne 0 -or
                ([string](Get-Content -Raw -Encoding UTF8 -LiteralPath $log)).Trim() -cne 'launcher-slot-absent') {
                throw '온라인 점검 중 런처 슬롯 상태가 바뀌었거나 조회에 실패했습니다.'
            }
            $rc = 0
            "OK installed=$($UedtUpdate.Version) doctor=ok log=$diagnostic"
            return
        }
        $p = Start-Process -FilePath $active -ArgumentList "update-check --expect $($UedtUpdate.Version) --commit $($UedtUpdate.Commit) --config $cfg" -Wait -PassThru -RedirectStandardOutput $out -RedirectStandardError $log
        $rc = $p.ExitCode
        $line = Get-Content -Encoding UTF8 -LiteralPath $out | Select-Object -Last 1
        if ($rc -eq 0 -and $line -like "OK active=$($UedtUpdate.Version) doctor=ok log=*") {
            $line
            return
        }
        if ($rc -ne 0 -and $line -match ('^FAIL stage=([a-z-]+) rc=' + $rc + ' log=([^\p{C}]+)$')) {
            $stage = $Matches[1]
            $nativeLog = $Matches[2]
            if ($nativeLog -match '^[A-Za-z]:[\\/]' -and [IO.File]::Exists($nativeLog)) { $log = $nativeLog }
            & $writeUedtError $stage $rc $log
            return
        }
        throw '업데이트 확인 결과 줄을 찾지 못했습니다.'
    } catch {
        if ($rc -eq 0) { $rc = 1 }
        if ($log -ne '-') { Add-Content -LiteralPath $log -Encoding UTF8 -Value $_.Exception.Message -ErrorAction SilentlyContinue }
        & $writeUedtError $stage $rc $log '' $_
    } finally {
        $global:LASTEXITCODE = $rc
        if ($activeHandle) { $activeHandle.Dispose() }
        if ($configHandle) { $configHandle.Dispose() }
        $env:UE_DT_OUTPUT_ENCODING = $oldEncoding
        if ($identity) { $identity.Dispose() }
    }
}""".replace("__UEDT_REPORTER__", error_blocks.powershell_helper())
