# UE-DT Launcher 1.1.7 반영 가이드

태그 `company-pilot-20261210-1.1.7` (예정 태그) · 대상 커밋 `226ff8260adb7bfe2d5fb7bb71a717716a1a5994`

계정·경로는 공개 예시입니다. 값 블록에서 실제 장비의 절대 경로를 지정하세요.

> ⚠️ SSH 접속마다 값 세팅 블록부터. 계정을 바꿀 때는 `su - uedt-operator` 또는 `su - uedt-client`로 로그인하세요. 같은 세션에서 한 단계씩 실행하고 끝줄의 `OK` 또는 `✅`를 확인하세요. 실패하면 오류 묶음을 복사하고 해당 단계부터 확인하세요.

전송 담당자는 승인 채널의 `SHA256SUMS.txt`를 받아 자산 폴더에서 `sha256sum --strict --check SHA256SUMS.txt`를 실행합니다. 모든 파일이 OK일 때 진행합니다. 실패하면 승인 원본에서 다시 받으세요.

<!-- assets:begin -->
| 파일 | 바이트 | SHA-256 |
|---|---:|---|
| BUILD-INFO.json | 231 | 4a4eed0c17eeeb301504ff8d5568220279a10c21c23dc23345766c22e0d23b51 |
| launcher-linux-x64.zip | 38126807 | 24e9252ae222765348078bff07f75e88f5c26c9cf930f9410a07809c7a8115eb |
| launcher-linux-x64.zip.sha256 | 89 | 51ee0b23ce2e37a301a711ffb06335091aad883685ee95e111c7be070761470a |
| launcher-win-x64-developer.zip | 40577608 | 3c6184bc006b4bbeda499dcffe433e898e99be2841779c4cac54f8b4ab867374 |
| launcher-win-x64-developer.zip.sha256 | 97 | a87b9db752ba0df89ce04f9a7f066d86f5318f9edfee08db77f06df62133a9cf |
| launcher-win-x64.zip | 40581755 | 6e5fb5e6f19f41b381f18dd6d8ae0b8e7b4f8f85b50d5de1d414a3084313b53a |
| launcher-win-x64.zip.sha256 | 87 | 1f5e9de47fa6455e27b5926dfa5c980f00b1c2982660f39a6839d96f6eaefe6d |
| prepare-launcher-folder.ps1 | 32770 | aa9829cdf544228781eeed5e8bd09b706ea8ad294caad6a8f0a182d55d3a16a9 |
| ue-dt-launcher-1.1.7-linux-x64.release.json | 592 | 6d9342193b6be361c8ebfaf1e6b954ab8c12633083ddb773c1be5221abecec37 |
| ue-dt-launcher-1.1.7-linux-x64.zip | 76754272 | daa7d4bc0e40ae4fdfe2695793599bcf36a9ae888872ae0d88d59bba609a0c7f |
| ue-dt-launcher-1.1.7-windows-x64.release.json | 626 | 89094b485a7049f4c1f6b90ea07ecfe0753d998b3a303cbce2c931be74f2d65c |
| ue-dt-launcher-1.1.7-windows-x64.zip | 81136796 | 9c43988194d4b229d30c6628a78af633f52da31d825e3fcea25a156ef2548047 |
| ue-dt-launcher-1.1.7.spdx.json | 121245 | ce48220c185da903eda8c8d07c486b8f04eeece9b6e39b0f4f9847128d559ab5 |
| ue-dt-server-rhel84.tar.gz | 89807204 | ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe |
| ue-dt-server-rhel84.tar.gz.sha256 | 93 | b66479c269a29ca5d5f18a7952d9c37f5c4f34ed361bbb5011e0267fb51f2a0d |
<!-- assets:end -->

## 1. 패키징 서버 업데이트

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-server-rhel84.tar.gz`, `ue-dt-server-rhel84.tar.gz.sha256` | 패키징 서버 | `uedt-operator` | `$HOME/uedt-upload` |
| `ue-dt-launcher-1.1.7-linux-x64.zip`, `ue-dt-launcher-1.1.7-linux-x64.release.json` | 패키징 서버 | `uedt-operator` | `/dt/store/ftp-inbox/ue-dt-launcher-1.1.7-linux-x64/` |
| `ue-dt-launcher-1.1.7-windows-x64.zip`, `ue-dt-launcher-1.1.7-windows-x64.release.json` | 패키징 서버 | `uedt-operator` | `/dt/store/ftp-inbox/ue-dt-launcher-1.1.7-windows-x64/` |

3D 앱의 ZIP과 `release.json`은 [8장의 전용 FTP 폴더](#8-3d-앱-패키지-올리기와-등록)로 보냅니다.

서버 운영 계정으로 로그인하고 홈에서 실행합니다. 승인한 서버 번들 사본의 경로는 <code>$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz</code>입니다.

### 2단계 · 값 세팅과 서버 도구 준비

SSH에 접속할 때마다 이 값 블록을 먼저 실행하세요. 직전 설정을 비우면 활성 게시본과 매니페스트가 일치하는 직전 설정 하나를 찾습니다. 후보 개수가 다르면 로그의 목록을 확인해 지정하세요.
FTP 반입 위치가 다르면 `ftp_inbox`에 운영자가 지정한 실제 절대 경로를 넣으세요.

```bash
ftp_inbox=/dt/store/ftp-inbox
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  set -u
  umask 077
  version=1.1.7
  sha256=ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe
  previousVersion=1.1.6
  account="$(id -un)"
  archive="$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz"
  previousConfig=''
  uedt_run server-values python3 -I -B - server uedt-server-values.json "version=$version" "sha256=$sha256" "previousVersion=$previousVersion" "account=$account" "archive=$archive" "previousConfig=$previousConfig" <<'UEDT_VALUES'
import json, os, pwd, re, sys, tempfile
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
UEDT_VALUES
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

FTP가 끝나면 두 런처 패키지의 해시를 대조하고 반영 도구가 읽는 홈의 `uedt-upload`에 사본을 둡니다. 이전 반영의 파일은 보존합니다. 이름은 같은데 해시가 다르면 기존 파일을 따로 보관하고 이 블록을 다시 실행하세요.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
    archive=$(python3 -I -B - server "$HOME/uedt-server-values.json" '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe' <<'UEDT_VALUES'
import json, os, pwd, re, stat, sys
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
                or re.search(r"[\x00-\x1f\x7f]", value[key])):
            raise ValueError()
    print("\n".join(value[key] for key in fields))
except (OSError, ValueError, TypeError, KeyError):
    sys.exit(1)
UEDT_VALUES
  ) || { uedt_error values 2 - '값 세팅 블록부터 실행'; exit 2; }
  uedt_run stage-launchers env -u BASH_ENV bash -euo pipefail -s -- "${ftp_inbox:-}" <<'UEDT_STAGE'
  umask 077
  ftp_inbox=$1
  [[ $ftp_inbox = /* ]] || { printf '%s\n' '값 세팅 블록의 FTP 절대 경로를 확인하세요.' >&2; exit 2; }
  upload="$HOME/uedt-upload"
  [[ -d "$upload" && ! -L "$upload" && -O "$upload" ]] || exit 1
  stage_input() {
    local source=$1 name=$2 sha=$3 target temporary
    target="$upload/$name"
    if [[ ! -e "$target" && ! -L "$target" ]]; then
      [[ $(realpath -e -- "$ftp_inbox") = "$ftp_inbox" ]] || { printf 'FTP 폴더를 확인하세요 · %s\n' "$ftp_inbox" >&2; return 1; }
      [[ -f "$source" && ! -L "$source" ]] || { printf 'FTP 파일을 확인하세요 · %s\n' "$source" >&2; return 1; }
      temporary=$(mktemp -- "$upload/.stage.XXXXXXXX")
      if ! cp -- "$source" "$temporary" ||
         ! printf '%s  %s\n' "$sha" "$temporary" | sha256sum --strict --check ||
         ! mv -nT -- "$temporary" "$target"; then
        rm -f -- "$temporary"
        return 1
      fi
      rm -f -- "$temporary"
    fi
    [[ -f "$target" && ! -L "$target" && -O "$target" ]] || return 1
    printf '%s  %s\n' "$sha" "$target" | sha256sum --strict --check
  }
  stage_input "$ftp_inbox/ue-dt-launcher-1.1.7-linux-x64/ue-dt-launcher-1.1.7-linux-x64.zip" ue-dt-launcher-1.1.7-linux-x64.zip daa7d4bc0e40ae4fdfe2695793599bcf36a9ae888872ae0d88d59bba609a0c7f
  stage_input "$ftp_inbox/ue-dt-launcher-1.1.7-linux-x64/ue-dt-launcher-1.1.7-linux-x64.release.json" ue-dt-launcher-1.1.7-linux-x64.release.json 6d9342193b6be361c8ebfaf1e6b954ab8c12633083ddb773c1be5221abecec37
  stage_input "$ftp_inbox/ue-dt-launcher-1.1.7-windows-x64/ue-dt-launcher-1.1.7-windows-x64.zip" ue-dt-launcher-1.1.7-windows-x64.zip 9c43988194d4b229d30c6628a78af633f52da31d825e3fcea25a156ef2548047
  stage_input "$ftp_inbox/ue-dt-launcher-1.1.7-windows-x64/ue-dt-launcher-1.1.7-windows-x64.release.json" ue-dt-launcher-1.1.7-windows-x64.release.json 89094b485a7049f4c1f6b90ea07ecfe0753d998b3a303cbce2c931be74f2d65c
UEDT_STAGE
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

입력에 사용할 번들은 운영 계정만 쓸 수 있는 승인된 사본에 둡니다. 도구는 홈의 버전·번들 해시별 폴더에 준비합니다. 승인 번들의 해시 목록과 폴더 전체를 대조합니다. 추가 모듈이나 `__pycache__`가 있거나 기존 파일과 권한이 다르면 곧바로 중단하며 기존 폴더를 그대로 남깁니다. 운영 책임자가 기존 폴더를 다른 이름으로 보관한 뒤 다시 준비하세요.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  set +e
  umask 077
  archive=$(python3 -I -B - server "$HOME/uedt-server-values.json" '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe' <<'UEDT_VALUES'
import json, os, pwd, re, stat, sys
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
                or re.search(r"[\x00-\x1f\x7f]", value[key])):
            raise ValueError()
    print("\n".join(value[key] for key in fields))
except (OSError, ValueError, TypeError, KeyError):
    sys.exit(1)
UEDT_VALUES
  ) || { uedt_error values 2 - '값 세팅 블록부터 실행'; exit 2; }
  log=$(mktemp -- "$HOME/.uedt-tool-prepare.XXXXXXXX.log" 2>/dev/null) || {
    rc=$?
    uedt_error prepare "$rc" - '도구 준비 로그를 만들 수 없습니다.'
    exit "$rc"
  }
  env -u BASH_ENV bash -euo pipefail -s -- "$archive" "$HOME/uedt-tools-1.1.7-ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe" >"$log" 2>&1 <<'UEDT_PREPARE'
    umask 077
    archive=$1
    target=$2
    work=$(mktemp -d -- "$HOME/.uedt-tools.XXXXXXXX")
    trap 'rm -f -- "$work/archive" "$work/tools/update-site.py" "$work/tools/site_values.py" "$work/tools/operator_error.py" "$work/tools/SHA256SUMS"; if [[ -d "$work/tools" ]]; then rmdir -- "$work/tools"; fi; rmdir -- "$work"' EXIT
    cp -- "$archive" "$work/archive"
    printf '%s  %s\n' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe' "$work/archive" | sha256sum --strict --check
    mkdir -- "$work/tools"
    names=(update-site.py site_values.py operator_error.py)
    tar -xzf "$work/archive" -C "$work/tools" --no-same-owner --no-same-permissions --strip-components=1 "${names[@]/#/ue-dt-server-rhel84/}"
    tar -xOzf "$work/archive" ue-dt-server-rhel84/SHA256SUMS |
      awk '$2 == "update-site.py" || $2 == "site_values.py" || $2 == "operator_error.py" { if (seen[$2]++) exit 1; print }
           END { if (length(seen) != 3) exit 1 }' > "$work/tools/SHA256SUMS"
    chmod 600 -- "$work/tools/"{update-site.py,site_values.py,operator_error.py,SHA256SUMS}
    (cd -- "$work/tools" && sha256sum --strict --check SHA256SUMS)
    if [[ ! -e "$target" && ! -L "$target" ]]; then
      mv -T -n -- "$work/tools" "$target" || [[ -e "$target" || -L "$target" ]]
    fi
    if [[ -d "$work/tools" ]]; then
      if ! [[ -d "$target" && ! -L "$target" && -O "$target" && $(stat -c %a -- "$target") == 700 ]]; then
        printf '기존 도구 폴더의 소유권과 권한을 확인하세요 · %s\n' "$target" >&2
        exit 1
      fi
      shopt -s dotglob nullglob
      entries=("$target"/*)
      if [[ ${#entries[@]} -ne 4 ]]; then
        printf '기존 도구 폴더의 파일 목록이 승인본과 다릅니다 · %s\n' "$target" >&2
        exit 1
      fi
      for name in "${names[@]}" SHA256SUMS; do
        if ! [[ -f "$target/$name" && ! -L "$target/$name" && -O "$target/$name" && $(stat -c %a -- "$target/$name") == 600 ]]; then
          printf '기존 도구 파일의 소유권과 권한을 확인하세요 · %s\n' "$target/$name" >&2
          exit 1
        fi
      done
      if ! cmp -s -- "$work/tools/SHA256SUMS" "$target/SHA256SUMS" ||
         ! (cd -- "$target" && sha256sum --strict --check SHA256SUMS); then
        printf '기존 도구가 승인본과 다릅니다 · %s\n' "$target" >&2
        exit 1
      fi
    fi
UEDT_PREPARE
  rc=$?
  if (( rc == 0 )); then
    printf 'OK stage=prepare log=%q\n' "$log"
  else
    uedt_error prepare "$rc" "$log"
  fi
  exit "$rc"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

### 3단계 · 반영 전 상태 확인

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  stage='preflight'
  tool="$HOME/uedt-tools-1.1.7-ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe"/update-site.py
  values="$HOME/uedt-server-values.json"
  if ! [[ -f "$values" && ! -L "$values" ]]; then
    uedt_error values 2 - '값 세팅 블록부터 실행'
    exit 2
  fi
  if ! [[ -f "$tool" && ! -L "$tool" ]]; then
    uedt_error prepare 1 - '승인 번들의 도구 준비 블록부터 실행하세요.'
    exit 1
  fi
  if ! [[ -r "${tool%/*}/site_values.py" && -r "${tool%/*}/operator_error.py" ]]; then
    uedt_error prepare 1 - '동봉 모듈을 확인하고 도구 준비 블록을 다시 실행하세요.'
    exit 1
  fi
  if ! command -v python3 >/dev/null; then
    uedt_error "$stage" 127 - '서버에 Python 3를 준비하세요.'
    exit 127
  fi
  python3 -I -B "$tool" "$stage" --site-values "$values" --expect '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe'
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

등록 상태 표의 **관리자 검토 대상**을 관리자에게 전달합니다. 마지막 줄의 ✅와 로그를 확인합니다.

### 4단계 · 서버 반영

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  stage='apply'
  tool="$HOME/uedt-tools-1.1.7-ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe"/update-site.py
  values="$HOME/uedt-server-values.json"
  if ! [[ -f "$values" && ! -L "$values" ]]; then
    uedt_error values 2 - '값 세팅 블록부터 실행'
    exit 2
  fi
  if ! [[ -f "$tool" && ! -L "$tool" ]]; then
    uedt_error prepare 1 - '승인 번들의 도구 준비 블록부터 실행하세요.'
    exit 1
  fi
  if ! [[ -r "${tool%/*}/site_values.py" && -r "${tool%/*}/operator_error.py" ]]; then
    uedt_error prepare 1 - '동봉 모듈을 확인하고 도구 준비 블록을 다시 실행하세요.'
    exit 1
  fi
  if ! command -v python3 >/dev/null; then
    uedt_error "$stage" 127 - '서버에 Python 3를 준비하세요.'
    exit 127
  fi
  python3 -I -B "$tool" "$stage" --site-values "$values" --expect '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe'
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

이 블록만 실행합니다. 버전·해시·대상을 확인하고 진행을 승인합니다. 키 백업 암호는 요청할 때 입력합니다. ✅ 확인 후 암호화한 키 백업을 승인된 외부 저장소에 보관합니다. 중단 후 재시도할 때는 같은 값과 진행 기록을 사용합니다.

### 5단계 · 반영 결과 확인

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  stage='verify'
  tool="$HOME/uedt-tools-1.1.7-ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe"/update-site.py
  values="$HOME/uedt-server-values.json"
  if ! [[ -f "$values" && ! -L "$values" ]]; then
    uedt_error values 2 - '값 세팅 블록부터 실행'
    exit 2
  fi
  if ! [[ -f "$tool" && ! -L "$tool" ]]; then
    uedt_error prepare 1 - '승인 번들의 도구 준비 블록부터 실행하세요.'
    exit 1
  fi
  if ! [[ -r "${tool%/*}/site_values.py" && -r "${tool%/*}/operator_error.py" ]]; then
    uedt_error prepare 1 - '동봉 모듈을 확인하고 도구 준비 블록을 다시 실행하세요.'
    exit 1
  fi
  if ! command -v python3 >/dev/null; then
    uedt_error "$stage" 127 - '서버에 Python 3를 준비하세요.'
    exit 127
  fi
  python3 -I -B "$tool" "$stage" --site-values "$values" --expect '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe'
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

✅이면 활성 게시본·실행 서비스·두 OS 권장판·PC 권한 점검을 통과했습니다. 새 SSH 세션이면 값 블록부터 실행하세요.

운영 책임자가 원복을 승인하면 같은 운영 계정에서 다음 블록을 단독 실행합니다. 이전 게시본과 실행 서비스가 일치하는지 로그를 확인합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  stage='rollback'
  tool="$HOME/uedt-tools-1.1.7-ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe"/update-site.py
  values="$HOME/uedt-server-values.json"
  if ! [[ -f "$values" && ! -L "$values" ]]; then
    uedt_error values 2 - '값 세팅 블록부터 실행'
    exit 2
  fi
  if ! [[ -f "$tool" && ! -L "$tool" ]]; then
    uedt_error prepare 1 - '승인 번들의 도구 준비 블록부터 실행하세요.'
    exit 1
  fi
  if ! [[ -r "${tool%/*}/site_values.py" && -r "${tool%/*}/operator_error.py" ]]; then
    uedt_error prepare 1 - '동봉 모듈을 확인하고 도구 준비 블록을 다시 실행하세요.'
    exit 1
  fi
  if ! command -v python3 >/dev/null; then
    uedt_error "$stage" 127 - '서버에 Python 3를 준비하세요.'
    exit 127
  fi
  python3 -I -B "$tool" "$stage" --site-values "$values" --expect '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe'
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

## 2. 패키징 서버 초기 세팅

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 인프라 관리자는 서버의 Rocky/RHEL 8.4 x86-64, /dt의 로컬 XFS, 비root 운영 계정과 사용자 systemd·linger, 공개 nginx 및 승인된 origin을 준비합니다. 운영 계정 홈과 반입 폴더는 운영 계정만 쓸 수 있게 합니다. 1장의 서버 번들과 해시를 FTP 바이너리로 반입합니다.
2. 운영 계정의 로그인 Bash에서 다음 값 블록을 실행합니다. 다음 블록으로 승인된 번들 사본을 풀고 내부 해시를 확인합니다. 이미 있는 폴더는 보존하고 출력된 경로를 확인합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  set -u
  umask 077
  version=1.1.7
  sha256=ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe
  previousVersion=1.1.6
  account="$(id -un)"
  archive="$HOME/uedt-upload/ue-dt-server-rhel84.tar.gz"
  previousConfig=''
  uedt_run server-values python3 -I -B - server uedt-server-values.json "version=$version" "sha256=$sha256" "previousVersion=$previousVersion" "account=$account" "archive=$archive" "previousConfig=$previousConfig" <<'UEDT_VALUES'
import json, os, pwd, re, sys, tempfile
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
UEDT_VALUES
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
    archive=$(python3 -I -B - server "$HOME/uedt-server-values.json" '1.1.7' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe' <<'UEDT_VALUES'
import json, os, pwd, re, stat, sys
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
                or re.search(r"[\x00-\x1f\x7f]", value[key])):
            raise ValueError()
    print("\n".join(value[key] for key in fields))
except (OSError, ValueError, TypeError, KeyError):
    sys.exit(1)
UEDT_VALUES
  ) || { uedt_error values 2 - '값 세팅 블록부터 실행'; exit 2; }
  uedt_run extract env -u BASH_ENV bash -euo pipefail -s -- "$archive" <<'UEDT_EXTRACT'
  umask 077
  [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" ]] || {
    printf '%s\n' '비root 운영 계정의 홈에서 실행하세요.' >&2
    exit 1
  }
  archive=$1
  stage="$HOME/uedt-bundle/release-1.1.7"
  mkdir -p -- "$HOME/uedt-bundle"
  mkdir -- "$stage"
  cp -- "$archive" "$stage/archive.tar.gz"
  cd -- "$stage"
  printf '%s  archive.tar.gz\n' 'ae6ccccdd7756a4b6dcfbc7ebf83ae22e7e217b9329fed7c0814615e646aabfe' | sha256sum --strict --check
  tar --no-same-owner --no-same-permissions -xzf archive.tar.gz
  cd -- ue-dt-server-rhel84
  sha256sum --strict --check SHA256SUMS
  cp --no-clobber dt-setup.conf.example company-dt-setup.conf
UEDT_EXTRACT
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

3. 풀린 폴더의 `company-dt-setup.conf`에서 승인된 `publicUrl`, `signingKeyId`, `operatorUser`와 `legacyProbe`를 지정합니다. 정적 배포가 없고 지정한 점검 URL이 404인 새 서버는 `nginxMode`를 `cutover`로 지정합니다. 기존 정적 배포를 병행할 때는 `coexist`와 기존 점검 URL을 사용합니다. 아래 명령에서 정상 설치와 관리자 인계서 경로를 확인하세요. 공간·포트·권한 오류는 check의 안내대로 조치합니다.

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  cd -- "$HOME/uedt-bundle/release-1.1.7/ue-dt-server-rhel84" 2>/dev/null || {
    uedt_error server-setup 1 - '승인 번들을 먼저 풀어 주세요.'
    exit 1
  }
  uedt_setup ./dt-setup.sh check --config company-dt-setup.conf &&
  uedt_setup ./dt-setup.sh install --config company-dt-setup.conf &&
  uedt_setup ./dt-setup.sh admin-request --config company-dt-setup.conf
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

4. nginx 관리자는 인계서의 서명 경로·백업·적용 절차를 승인된 nginx 설정에 반영하고 nginx -t와 reload 결과를 확인합니다. 운영자는 설치 번들의 verify로 공개·loopback 확인 결과를 확인합니다.

> ⚠️ SSH 접속마다 값 세팅 블록부터.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  cd -- "$HOME/uedt-bundle/release-1.1.7/ue-dt-server-rhel84" 2>/dev/null || {
    uedt_error server-verify 1 - '승인 번들을 먼저 풀어 주세요.'
    exit 1
  }
  uedt_setup ./dt-setup.sh verify --config company-dt-setup.conf
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

5. 서버 콘솔의 등록 프로필 발급에서 승인한 프로젝트·에디션을 선택하고 생성된 company-enrollment.json을 신규 PC 담당자에게 승인 채널로 전달합니다. 기존 DT와 두 OS 런처 트랙은 서명된 ZIP과 .release.json을 운영 절차대로 접수, 승인 및 각각 권장판으로 승격합니다. 등록 요청은 4장과 6장의 승인 절차를 사용합니다.

## 3. 런처 Linux 업데이트

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요. 대화형 Bash에서 실패 직후 `$?`로 원래 종료 코드를 확인합니다.

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-1.1.7-linux-x64.zip`, `ue-dt-launcher-1.1.7-linux-x64.release.json` | 패키징 서버 | uedt-operator | 1장의 Linux FTP 폴더 |
| 기존 PC에 추가 반입할 파일 없음 | Linux PC | uedt-client | 기존 등록 유지 |

### 2단계 · 값 세팅

등록 계정의 로그인 Bash에서 실행합니다. 기본 런처와 기존 등록 설정 파일을 지정하세요.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  set -u
  umask 077
  version=1.1.7
  commit=226ff8260adb7bfe2d5fb7bb71a717716a1a5994
  account="$(id -un)"
  launcher="$HOME/uedt-launcher/UeDtLauncher"
  config="$HOME/uedt-launcher/launcher.config.json"
  uedt_run linux-values python3 -I -B - linux uedt-linux-values.json "version=$version" "commit=$commit" "account=$account" "launcher=$launcher" "config=$config" <<'UEDT_VALUES'
import json, os, pwd, re, sys, tempfile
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
UEDT_VALUES
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

### 3단계 · 업데이트 및 확인

아래 괄호 전체를 한 번에 붙여넣습니다. 보관 확인을 물으면 목록을 보고 응답하세요. 첫 실행이 성공하면 두 번째 실행에서 후보를 활성화합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  set +e
  set -o pipefail
  umask 077
  values=$(python3 -I -B - linux "$HOME/uedt-linux-values.json" '1.1.7' '226ff8260adb7bfe2d5fb7bb71a717716a1a5994' <<'UEDT_VALUES'
import json, os, pwd, re, stat, sys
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
                or re.search(r"[\x00-\x1f\x7f]", value[key])):
            raise ValueError()
    print("\n".join(value[key] for key in fields))
except (OSError, ValueError, TypeError, KeyError):
    sys.exit(1)
UEDT_VALUES
  ) || { uedt_error values 2 - '값 세팅 블록부터 실행'; exit 2; }
  launcher=${values%%$'\n'*}
  config=${values#*$'\n'}
  uedt_run launcher python3 -I -B - "$launcher" "$config" <<'UEDT_PATHS'
import os, shlex, stat, sys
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
UEDT_PATHS
  rc=$?
  if (( rc != 0 )); then exit "$rc"; fi
  case "${launcher##*/}" in
    UeDtLauncher) edition=General ;;
    UeDtLauncher.Developer) edition=Developer ;;
    *) uedt_error launcher 1 - '기본 런처 파일 이름을 확인하세요.'; exit 1 ;;
  esac
  log=$(mktemp -- "$HOME/uedt-linux-update.XXXXXXXX.log") || { uedt_error log 1 - '홈의 로그 쓰기 권한을 확인하세요.'; exit 1; }
  for stage in run1 run2; do
    "$launcher" run --no-launch --config "$config" 2>&1 | tee -a -- "$log"
    statuses=("${PIPESTATUS[@]}")
    rc=${statuses[0]}
    if (( rc != 0 )); then uedt_error "$stage" "$rc" "$log"; exit "$rc"; fi
    if (( statuses[1] != 0 )); then uedt_error log "${statuses[1]}" "$log" '로그 쓰기 권한을 확인하세요.'; exit "${statuses[1]}"; fi
  done
  active=$("$launcher" --active-launcher-path --config "$config" 2>>"$log")
  rc=$?
  if (( rc != 0 )) || ! [[ "$active" = /* && "$active" != *$'\n'* && -f "$active" && -x "$active" &&
                           "${active##*/}" = "${launcher##*/}" ]]; then
    (( rc != 0 )) || rc=1
    uedt_error active-path "$rc" "$log" '검증된 활성 런처 경로를 찾지 못했습니다.'
    exit "$rc"
  fi
  build=$("$active" --build-info 2>>"$log")
  rc=$?
  printf '%s\n' "$build" >>"$log"
  if (( rc != 0 )) || ! python3 -I -B -c 'import json, sys
build = json.loads(sys.argv[1])
sys.exit(0 if isinstance(build, dict) and build.get("version") == sys.argv[2]
         and build.get("edition") == sys.argv[3] and build.get("platform") == "linux-x64" else 1)
' "$build" '1.1.7+226ff8260adb7bfe2d5fb7bb71a717716a1a5994' "$edition" 2>>"$log"; then
    (( rc != 0 )) || rc=1
    uedt_error build "$rc" "$log" '활성 런처의 버전, 커밋 또는 에디션을 확인하세요.'
    exit "$rc"
  fi
  result=$("$active" update-check --expect '1.1.7' --commit '226ff8260adb7bfe2d5fb7bb71a717716a1a5994' --config "$config" 2>>"$log")
  rc=$?
  if (( rc == 0 )); then
    printf '%s\n' "$result"
  else
    stage=verify
    if [[ $result =~ ^FAIL\ stage=([a-z-]+)\ rc=$rc\ log=([^[:cntrl:]]+)$ ]]; then
      stage=${BASH_REMATCH[1]}
      if [[ ${BASH_REMATCH[2]} == /* && -f ${BASH_REMATCH[2]} ]]; then log=${BASH_REMATCH[2]}; fi
    fi
    uedt_error "$stage" "$rc" "$log"
  fi
  exit "$rc"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. 공유 경로 안내가 나오면 표시된 권한 수정 명령을 해당 소유자가 실행하거나 관리자에게 요청한 뒤 다시 확인합니다.

다운로드가 끊기면 같은 블록을 다시 실행합니다. 런처는 검증 가능한 위치부터 이어받습니다. 디스크 공간이 부족하면 해당 볼륨의 여유 공간을 확보한 뒤 재시도합니다.

## 4. 런처 Linux 처음 세팅

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 전송 담당자는 승인된 launcher-linux-x64.zip과 등록 프로필 company-enrollment.json을 Linux 등록 계정의 홈 uedt-upload에 FTP 바이너리로 반입합니다. x86-64, glibc 2.28 이상, Python 3, unzip, readelf가 필요합니다.
2. 등록 계정 Bash에서 경로와 운영자가 배정한 고유 PC 이름을 확인합니다. 아래 예시에서 PC 이름을 바꿉니다. 압축을 푼 뒤 실행 파일·내부 해시·등록 프로필을 확인합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
  UEDT_EXIT_CODE=0
  if [[ -z ${HOME:-} ]]; then
    UEDT_EXIT_CODE=2
    uedt_error linux-values "$UEDT_EXIT_CODE" - '등록 계정의 로그인 홈에서 실행하세요.'
  else
    upload="$HOME/uedt-upload"
    install_dir="$HOME/uedt-launcher"
    config="$install_dir/launcher.config.json"
    profile="$install_dir/company-enrollment.json"
    launcher="$install_dir/UeDtLauncher"
    request_dir="$HOME/uedt-enrollment"
    pc_name=demo-linux-pc
  fi
  uedt_status "$UEDT_EXIT_CODE"
} && :
```

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run linux-setup env -u BASH_ENV bash -euo pipefail -s -- "${upload-}" "${install_dir-}" "${profile-}" "${config-}" "${launcher-}" "${request_dir-}" "${pc_name-}" <<'UEDT_ACTION'
upload=$1
install_dir=$2
profile=$3
config=$4
launcher=$5
request_dir=$6
pc_name=$7
  umask 077
  if [[ -z ${upload:-} || -z ${install_dir:-} || -z ${profile:-} || -z ${config:-} ||
        -z ${launcher:-} || -z ${request_dir:-} || -z ${pc_name:-} ]]; then
    printf '%s\n' '값 세팅 블록부터 실행' >&2
    exit 2
  fi
  [[ $EUID -ne 0 && -O "$HOME" && ! -L "$HOME" ]] || {
    printf '%s\n' '비root 등록 계정의 홈에서 실행하세요.' >&2
    exit 1
  }
  for path in "$install_dir" "$config" "$profile" "$request_dir"; do
    if [[ -e "$path" || -L "$path" ]]; then
      printf '기존 경로를 보존하세요 · %s\n' "$path" >&2
      exit 1
    fi
  done
  [[ -f "$upload/launcher-linux-x64.zip" && -f "$upload/company-enrollment.json" ]] || {
    printf '%s\n' '승인 ZIP과 등록 프로필의 실제 경로를 확인하세요.' >&2
    exit 1
  }
  work=$(mktemp -d -- "$HOME/uedt-linux-setup.XXXXXXXX")
  cp -- "$upload/launcher-linux-x64.zip" "$work/"
  cd -- "$work"
  printf '%s  launcher-linux-x64.zip\n' '24e9252ae222765348078bff07f75e88f5c26c9cf930f9410a07809c7a8115eb' | sha256sum --strict --check
  unzip -q launcher-linux-x64.zip
  sha256sum --strict --check launcher-linux-x64.tar.gz.sha256
  read -r sha _ < launcher-linux-x64.tar.gz.sha256
  mkdir -- "$install_dir" || exit 1
  (set -o noclobber; cat -- "$upload/company-enrollment.json" >"$profile") || exit 1
  python3 ./install-linux-portable.py --archive ./launcher-linux-x64.tar.gz --sha256 "$sha" \
    --install-dir "$install_dir" --config "$config" --enrollment-profile "$profile"
UEDT_ACTION
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

3. 이름이 사용자와 맞는지 확인한 뒤 요청을 만듭니다. 표시된 .enroll.json 한 개를 서버 운영자에게 전달합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run enroll-prepare "${launcher:-}" enroll prepare --profile "${profile:-}" --name "${pc_name:-}" --output "${request_dir:-}"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

4. 서버 운영자는 출처와 IP/CIDR를 확인하고 ~/uedt-enroll에 요청을 둡니다. 서버 Bash에서 아래 줄을 단독 실행한 뒤 **14 신규 PC 등록**에서 요청과 승인된 DT 및 런처 트랙을 선택합니다. 공개키 지문과 권한을 확인하고 승인하세요.

> ⚠️ SSH 접속마다 값 세팅 블록부터. 서버 계정에서 2장의 값 세팅 블록을 사용합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run enroll-console /dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer console --config /dt/config/server.json
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

5. 승인 통보 후 같은 Linux 계정에서 등록을 마치고 온라인 진단 후 승인 DT를 실행합니다. 실패하면 설정·권한·네트워크를 확인한 뒤 해당 단계부터 재시도합니다.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run enroll-finish "${launcher:-}" enroll finish --profile "${profile:-}" --session "${request_dir:-}/enrollment-session.json" --output "${config:-}"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run doctor "${launcher:-}" doctor --online --config "${config:-}"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run run "${launcher:-}" run --config "${config:-}"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

### 수동 배포한 Linux 앱 넘겨받기

 앱과 스트리밍을 정상 종료하고 런처를 등록한 계정으로 진행합니다. 현재 폴더를 설치 대상 밖에 두세요. 아래 블록에서 대상 경로와 설치 방식을 정합니다. `simple`은 기존 스트리밍 스크립트가 쓰는 고정 폴더에 설치하고, `versioned`는 지정 위치 아래 프로젝트·환경·채널·버전·플랫폼별로 설치합니다. 서비스에서 실제 설치 경로를 확인하세요.

```bash
destination=/srv/uedt-streaming/app
layout=simple
```

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run adopt-preview "${launcher:-}" install-location adopt "${destination:-}" --config "${config:-}" --layout "${layout:-}" --confirm-stopped
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

대상에 수동 파일이 있으면 런처 안내대로 사용자 파일을 보관하고 폴더를 직접 옮기거나 지웁니다. 대상이 비었는지 다시 미리보기로 확인한 뒤 적용합니다. `--confirm-stopped`를 사용하기 전에 운영자가 호스트에서 스트리밍 스크립트와 서비스의 종료를 확인하세요.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run adopt-apply "${launcher:-}" install-location adopt "${destination:-}" --config "${config:-}" --layout "${layout:-}" --confirm-stopped --apply
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  uedt_run adopt-verify "${launcher:-}" doctor --verify-install --config "${config:-}"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

설정 교체 중 중단되면 다음 설정 조회가 전환 저널로 원래 설정을 복구합니다. `RECOVERED`의 로그를 확인하세요. 다른 작업의 전환·복구로 조회가 10초 안에 끝나지 않으면 작업이 끝난 뒤 다시 조회합니다. 완료된 저널에 다른 계정으로 접근해 실패하면 전환한 계정으로 점검하세요. 드물게 마지막 확인과 파일 정리 사이에 같은 계정이 파일을 바꾸거나 저널을 읽을 수 없어 계속 실패하면, 보호 기록과 사용자 파일을 보관한 후 문제 설치 폴더를 직접 지우고 다시 설치하세요.

## 5. 런처 Windows 업데이트

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

### 1단계 · FTP 바이너리 전송

| 파일 | 장비 | FTP 계정 | 폴더 |
|---|---|---|---|
| `ue-dt-launcher-1.1.7-windows-x64.zip`, `ue-dt-launcher-1.1.7-windows-x64.release.json` | 패키징 서버 | uedt-operator | 1장의 Windows FTP 폴더 |
| 기존 PC에 추가 반입할 파일 없음 | Windows PC | 등록 사용자 | 기존 등록 바로가기 사용 |

### 2단계 · 업데이트 준비와 재시작

등록 사용자로 로그인하고 기존 바로가기를 엽니다. 트레이 **새 버전 확인**을 눌러 준비 완료를 확인하고 **완전 종료**를 선택합니다. 같은 바로가기로 다시 시작하세요.

### 3단계 · 값 세팅과 확인

Windows PowerShell 5.1에서 해당 PC의 값 블록을 실행합니다. 바로가기가 여러 개면 실제로 다시 시작한 바로가기의 기본 EXE와 등록 설정을 사용합니다.

**PC1 값 세팅**

```powershell
$UedtUpdate = & {
$writeUedtError = {
param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog)

$utf8 = [Text.UTF8Encoding]::new($false)
$word = '(?:"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^\s''"\\])+'
$option = '(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(' + $word + ')'
$fields = '[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호'
$field = '(?im)(?=\b(?:' + $fields + ')\b["'']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))'
$tokenParser = [regex]::new('\G' + $word)
$authorization = '(?im)\bauthorization\b["'']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)'
$pem = '(?is)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----.*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\z)'

function Normalize-UedtText([string]$Text) {
    $Text = $Text -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    [regex]::Replace($Text, '\\u00([2-7][a-fA-F0-9])', {
        param($escape)
        [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
    })
}

function Get-UedtSecretSpellings([string]$Text) {
    $Text = Normalize-UedtText $Text
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Text, $option)) { $tokens.Add($match.Groups[2].Value) }
    foreach ($match in [regex]::Matches($Text, $field)) {
        $tail = $match.Groups[1].Value.Trim()
        if ($tail) { $tail }
        $value = $tokenParser.Match($tail)
        if ($value.Success) { $tokens.Add($value.Value) }
    }
    foreach ($token in $tokens) {
        if ($token.StartsWith('"') -and $token.EndsWith('"')) { $token.Substring(1, $token.Length - 2) }
        if ($token -cmatch '^''(?:[^'']|'''')*''$') {
            $raw = $token.Substring(1, $token.Length - 2).Replace("''", "'")
        } else {
            $fragments = [regex]::Matches($token, '"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^''"\\]+')
            $raw = -join $(foreach ($fragment in $fragments) {
                $word = $fragment.Value
                if ($word.StartsWith("'") -or $word.StartsWith('"')) {
                    $word.Substring(1, $word.Length - 2)
                } elseif ($word.StartsWith('\')) {
                    $word.Substring(1)
                } else { $word }
            })
        }
        if ($raw) {
            $posixQuote = "'" + [char]34 + "'" + [char]34 + "'"
            $token
            $raw
            "'" + $raw.Replace("'", "''") + "'"
            "'" + $raw.Replace("'", $posixQuote) + "'"
        }
    }
    foreach ($match in [regex]::Matches($Text, $authorization)) {
        foreach ($entry in ($match.Groups[1].Value -split '\r?\n')) {
            $value = $entry.Trim()
            if (!$value) { continue }
            $value
            $value -replace '^(?:basic|bearer)\s+', ''
            if ($value -match '^("(?:\\.|[^"\\])*"|''[^'']*'')') { $Matches[1].Substring(1, $Matches[1].Length - 2) }
        }
    }
    foreach ($pattern in '(?i)\bbearer[ \t]+(\S+)', '(?i)(?:https?|wss?|ftp)://([^/@\s]+)@') {
        foreach ($match in [regex]::Matches($Text, $pattern)) { $match.Groups[1].Value }
    }
    foreach ($match in [regex]::Matches($Text, $pem)) { $match.Value }
}

function Protect-UedtText([string]$Text, [string]$SecretPattern) {
    $Text = Normalize-UedtText $Text
    if ($SecretPattern) { [regex]::Replace($Text, $SecretPattern, '<redacted>') } else { $Text }
}

function Read-UedtLog([string]$Path) {
    if (!$Path -or $Path -eq '-') { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (!$item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::ReadAllText($item.FullName, $utf8)
        }
    } catch {}
}

function Write-UedtPrivateLog([string]$Path, [string]$Text) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $acl = [Security.AccessControl.FileSecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
        $stream = [IO.FileStream]::new($Path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
        try {
            $bytes = $utf8.GetBytes($Text)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $identity.Dispose() }
}

function Limit-UedtLine([string]$Line) {
    $Line = ($Line -replace '\p{C}', ' ').Trim()
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

$original = Read-UedtLog $Log
$details = if ($DetailLog) { Read-UedtLog $DetailLog } else { $original }
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $exceptionText = '{0}: {1}' -f $exception.GetType().Name, $exception.Message
    if (!$Reason) { $Reason = $exceptionText }
    $details = $details + "`n" + $exceptionText
}
$seed = @($original, $details, $Reason) -join "`n"
$pattern = (Get-UedtSecretSpellings $seed | Where-Object { $_ } | Sort-Object Length -Descending |
    ForEach-Object { [regex]::Escape($_) }) -join '|'
$lines = @((Protect-UedtText $details $pattern) -split '\r?\n' | ForEach-Object { Limit-UedtLine $_ } |
    Where-Object { $_ -and $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
$cause = if ($Reason) { (Protect-UedtText $Reason $pattern) -split '\r?\n' | Select-Object -First 1 } else { $lines | Select-Object -Last 1 }
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause

$share = '전달용 로그를 기록할 수 없습니다.'
try {
    if ($null -eq $original) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $original = (@($cause) + $lines -join [Environment]::NewLine)
        Write-UedtPrivateLog $Log $original
    }
    $path = [IO.Path]::GetFullPath($Log) + '.share.log'
    Write-UedtPrivateLog $path (Protect-UedtText $original $pattern)
    $share = $path -replace '\p{C}', ' '
} catch {}

$block = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + @($lines | Where-Object { $_ -cne $cause }) +
    @("로그: $share", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine([Environment]::NewLine + ($block -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
}
    $ErrorActionPreference = 'Stop'
    $global:LASTEXITCODE = 0
    try {
        $values = [pscustomobject]@{
            Account = ([Security.Principal.WindowsIdentity]::GetCurrent().Name)
            Launcher = (Join-Path $env:LOCALAPPDATA 'DT Launcher\UeDtLauncher.exe')
            Config = (Join-Path $env:LOCALAPPDATA 'DT Launcher\launcher.config.json')
            Version = '1.1.7'
            Commit = '226ff8260adb7bfe2d5fb7bb71a717716a1a5994'
        }
        if (!$values.Account -or !$values.Launcher -or !$values.Config) {
            throw '계정, 기본 런처와 등록 설정 경로를 입력하세요.'
        }
        $values
    } catch {
        $global:LASTEXITCODE = 2
        & $writeUedtError 'windows-values' 2 '-' '' $_
    }
}
```

아래 확인 블록을 한 번 붙여넣습니다.

```powershell
& {
$writeUedtError = {
param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog)

$utf8 = [Text.UTF8Encoding]::new($false)
$word = '(?:"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^\s''"\\])+'
$option = '(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(' + $word + ')'
$fields = '[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호'
$field = '(?im)(?=\b(?:' + $fields + ')\b["'']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))'
$tokenParser = [regex]::new('\G' + $word)
$authorization = '(?im)\bauthorization\b["'']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)'
$pem = '(?is)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----.*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\z)'

function Normalize-UedtText([string]$Text) {
    $Text = $Text -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    [regex]::Replace($Text, '\\u00([2-7][a-fA-F0-9])', {
        param($escape)
        [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
    })
}

function Get-UedtSecretSpellings([string]$Text) {
    $Text = Normalize-UedtText $Text
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Text, $option)) { $tokens.Add($match.Groups[2].Value) }
    foreach ($match in [regex]::Matches($Text, $field)) {
        $tail = $match.Groups[1].Value.Trim()
        if ($tail) { $tail }
        $value = $tokenParser.Match($tail)
        if ($value.Success) { $tokens.Add($value.Value) }
    }
    foreach ($token in $tokens) {
        if ($token.StartsWith('"') -and $token.EndsWith('"')) { $token.Substring(1, $token.Length - 2) }
        if ($token -cmatch '^''(?:[^'']|'''')*''$') {
            $raw = $token.Substring(1, $token.Length - 2).Replace("''", "'")
        } else {
            $fragments = [regex]::Matches($token, '"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^''"\\]+')
            $raw = -join $(foreach ($fragment in $fragments) {
                $word = $fragment.Value
                if ($word.StartsWith("'") -or $word.StartsWith('"')) {
                    $word.Substring(1, $word.Length - 2)
                } elseif ($word.StartsWith('\')) {
                    $word.Substring(1)
                } else { $word }
            })
        }
        if ($raw) {
            $posixQuote = "'" + [char]34 + "'" + [char]34 + "'"
            $token
            $raw
            "'" + $raw.Replace("'", "''") + "'"
            "'" + $raw.Replace("'", $posixQuote) + "'"
        }
    }
    foreach ($match in [regex]::Matches($Text, $authorization)) {
        foreach ($entry in ($match.Groups[1].Value -split '\r?\n')) {
            $value = $entry.Trim()
            if (!$value) { continue }
            $value
            $value -replace '^(?:basic|bearer)\s+', ''
            if ($value -match '^("(?:\\.|[^"\\])*"|''[^'']*'')') { $Matches[1].Substring(1, $Matches[1].Length - 2) }
        }
    }
    foreach ($pattern in '(?i)\bbearer[ \t]+(\S+)', '(?i)(?:https?|wss?|ftp)://([^/@\s]+)@') {
        foreach ($match in [regex]::Matches($Text, $pattern)) { $match.Groups[1].Value }
    }
    foreach ($match in [regex]::Matches($Text, $pem)) { $match.Value }
}

function Protect-UedtText([string]$Text, [string]$SecretPattern) {
    $Text = Normalize-UedtText $Text
    if ($SecretPattern) { [regex]::Replace($Text, $SecretPattern, '<redacted>') } else { $Text }
}

function Read-UedtLog([string]$Path) {
    if (!$Path -or $Path -eq '-') { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (!$item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::ReadAllText($item.FullName, $utf8)
        }
    } catch {}
}

function Write-UedtPrivateLog([string]$Path, [string]$Text) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $acl = [Security.AccessControl.FileSecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
        $stream = [IO.FileStream]::new($Path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
        try {
            $bytes = $utf8.GetBytes($Text)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $identity.Dispose() }
}

function Limit-UedtLine([string]$Line) {
    $Line = ($Line -replace '\p{C}', ' ').Trim()
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

$original = Read-UedtLog $Log
$details = if ($DetailLog) { Read-UedtLog $DetailLog } else { $original }
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $exceptionText = '{0}: {1}' -f $exception.GetType().Name, $exception.Message
    if (!$Reason) { $Reason = $exceptionText }
    $details = $details + "`n" + $exceptionText
}
$seed = @($original, $details, $Reason) -join "`n"
$pattern = (Get-UedtSecretSpellings $seed | Where-Object { $_ } | Sort-Object Length -Descending |
    ForEach-Object { [regex]::Escape($_) }) -join '|'
$lines = @((Protect-UedtText $details $pattern) -split '\r?\n' | ForEach-Object { Limit-UedtLine $_ } |
    Where-Object { $_ -and $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
$cause = if ($Reason) { (Protect-UedtText $Reason $pattern) -split '\r?\n' | Select-Object -First 1 } else { $lines | Select-Object -Last 1 }
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause

$share = '전달용 로그를 기록할 수 없습니다.'
try {
    if ($null -eq $original) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $original = (@($cause) + $lines -join [Environment]::NewLine)
        Write-UedtPrivateLog $Log $original
    }
    $path = [IO.Path]::GetFullPath($Log) + '.share.log'
    Write-UedtPrivateLog $path (Protect-UedtText $original $pattern)
    $share = $path -replace '\p{C}', ' '
} catch {}

$block = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + @($lines | Where-Object { $_ -cne $cause }) +
    @("로그: $share", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine([Environment]::NewLine + ($block -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
}
    $ErrorActionPreference = 'Stop'
    $stage = 'input'
    $rc = 1
    $log = '-'
    $oldEncoding = $env:UE_DT_OUTPUT_ENCODING
    $identity = $null
    $configHandle = $null
    $activeHandle = $null
    try {
        if (!$UedtUpdate -or $UedtUpdate.Version -cne '1.1.7' -or $UedtUpdate.Commit -cne '226ff8260adb7bfe2d5fb7bb71a717716a1a5994') {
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
        if ($rc -ne 0 -or $active -isnot [string] -or $active -notmatch '^[A-Za-z]:[\\/]' -or
            (Split-Path -Leaf $active) -cne $launcherName -or
            !(Test-Path -LiteralPath $active -PathType Leaf)) { throw '검증된 활성 런처를 찾지 못했습니다.' }
        $activeHandle = [IO.File]::Open($active, 'Open', 'Read', 'Read')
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
}
```

마지막 줄의 OK active=… doctor=ok log=…를 확인합니다. 폴더 권한 오류는 관리자가 승인된 prepare-launcher-folder.ps1에서 대상 폴더를 확인한 뒤 조치합니다. PC1이 성공하면 PC2로 진행합니다.

같은 PowerShell의 `$LASTEXITCODE`에서 확인 블록의 종료 코드를 읽을 수 있습니다.

알림 영역 자동 적용은 **설정 → 일반 → 런처 업데이트 자동 적용**에서 켭니다. 기본값은 꺼짐입니다. 켜면 새 런처가 준비되고 진행 작업·대화창·실행 중인 DT 앱이 없을 때 기존 등록 바로가기로 한 번 재시작합니다. 시작 확인에 실패하면 직전 정상판이 실행됩니다.

## 6. 런처 Windows 처음 세팅

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

1. 전송 담당자는 승인된 launcher-win-x64.zip과 company-enrollment.json을 등록 사용자만 쓰는 반입 폴더에 FTP 바이너리로 전달합니다. 실제 실행 사용자로 로그인합니다. 공용 경로를 쓸 경우 관리자가 경로와 필요한 상속 권한을 사전에 확인합니다.

- PC1 · `%USERPROFILE%\uedt-upload\launcher-win-x64.zip`

2. PowerShell 5.1에서 반입과 배치 경로를 확인하고 다음 블록을 실행하세요. 새 배치 폴더와 승인 ZIP 해시가 일치할 때만 준비합니다.

```powershell
$UedtSetup = & {
$writeUedtError = {
param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog)

$utf8 = [Text.UTF8Encoding]::new($false)
$word = '(?:"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^\s''"\\])+'
$option = '(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(' + $word + ')'
$fields = '[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호'
$field = '(?im)(?=\b(?:' + $fields + ')\b["'']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))'
$tokenParser = [regex]::new('\G' + $word)
$authorization = '(?im)\bauthorization\b["'']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)'
$pem = '(?is)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----.*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\z)'

function Normalize-UedtText([string]$Text) {
    $Text = $Text -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    [regex]::Replace($Text, '\\u00([2-7][a-fA-F0-9])', {
        param($escape)
        [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
    })
}

function Get-UedtSecretSpellings([string]$Text) {
    $Text = Normalize-UedtText $Text
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Text, $option)) { $tokens.Add($match.Groups[2].Value) }
    foreach ($match in [regex]::Matches($Text, $field)) {
        $tail = $match.Groups[1].Value.Trim()
        if ($tail) { $tail }
        $value = $tokenParser.Match($tail)
        if ($value.Success) { $tokens.Add($value.Value) }
    }
    foreach ($token in $tokens) {
        if ($token.StartsWith('"') -and $token.EndsWith('"')) { $token.Substring(1, $token.Length - 2) }
        if ($token -cmatch '^''(?:[^'']|'''')*''$') {
            $raw = $token.Substring(1, $token.Length - 2).Replace("''", "'")
        } else {
            $fragments = [regex]::Matches($token, '"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^''"\\]+')
            $raw = -join $(foreach ($fragment in $fragments) {
                $word = $fragment.Value
                if ($word.StartsWith("'") -or $word.StartsWith('"')) {
                    $word.Substring(1, $word.Length - 2)
                } elseif ($word.StartsWith('\')) {
                    $word.Substring(1)
                } else { $word }
            })
        }
        if ($raw) {
            $posixQuote = "'" + [char]34 + "'" + [char]34 + "'"
            $token
            $raw
            "'" + $raw.Replace("'", "''") + "'"
            "'" + $raw.Replace("'", $posixQuote) + "'"
        }
    }
    foreach ($match in [regex]::Matches($Text, $authorization)) {
        foreach ($entry in ($match.Groups[1].Value -split '\r?\n')) {
            $value = $entry.Trim()
            if (!$value) { continue }
            $value
            $value -replace '^(?:basic|bearer)\s+', ''
            if ($value -match '^("(?:\\.|[^"\\])*"|''[^'']*'')') { $Matches[1].Substring(1, $Matches[1].Length - 2) }
        }
    }
    foreach ($pattern in '(?i)\bbearer[ \t]+(\S+)', '(?i)(?:https?|wss?|ftp)://([^/@\s]+)@') {
        foreach ($match in [regex]::Matches($Text, $pattern)) { $match.Groups[1].Value }
    }
    foreach ($match in [regex]::Matches($Text, $pem)) { $match.Value }
}

function Protect-UedtText([string]$Text, [string]$SecretPattern) {
    $Text = Normalize-UedtText $Text
    if ($SecretPattern) { [regex]::Replace($Text, $SecretPattern, '<redacted>') } else { $Text }
}

function Read-UedtLog([string]$Path) {
    if (!$Path -or $Path -eq '-') { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (!$item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::ReadAllText($item.FullName, $utf8)
        }
    } catch {}
}

function Write-UedtPrivateLog([string]$Path, [string]$Text) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $acl = [Security.AccessControl.FileSecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
        $stream = [IO.FileStream]::new($Path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
        try {
            $bytes = $utf8.GetBytes($Text)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $identity.Dispose() }
}

function Limit-UedtLine([string]$Line) {
    $Line = ($Line -replace '\p{C}', ' ').Trim()
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

$original = Read-UedtLog $Log
$details = if ($DetailLog) { Read-UedtLog $DetailLog } else { $original }
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $exceptionText = '{0}: {1}' -f $exception.GetType().Name, $exception.Message
    if (!$Reason) { $Reason = $exceptionText }
    $details = $details + "`n" + $exceptionText
}
$seed = @($original, $details, $Reason) -join "`n"
$pattern = (Get-UedtSecretSpellings $seed | Where-Object { $_ } | Sort-Object Length -Descending |
    ForEach-Object { [regex]::Escape($_) }) -join '|'
$lines = @((Protect-UedtText $details $pattern) -split '\r?\n' | ForEach-Object { Limit-UedtLine $_ } |
    Where-Object { $_ -and $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
$cause = if ($Reason) { (Protect-UedtText $Reason $pattern) -split '\r?\n' | Select-Object -First 1 } else { $lines | Select-Object -Last 1 }
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause

$share = '전달용 로그를 기록할 수 없습니다.'
try {
    if ($null -eq $original) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $original = (@($cause) + $lines -join [Environment]::NewLine)
        Write-UedtPrivateLog $Log $original
    }
    $path = [IO.Path]::GetFullPath($Log) + '.share.log'
    Write-UedtPrivateLog $path (Protect-UedtText $original $pattern)
    $share = $path -replace '\p{C}', ' '
} catch {}

$block = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + @($lines | Where-Object { $_ -cne $cause }) +
    @("로그: $share", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine([Environment]::NewLine + ($block -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
}
    $ErrorActionPreference = 'Stop'
    $global:LASTEXITCODE = 0
    try {
        [pscustomobject]@{
            Upload = (Join-Path $env:USERPROFILE 'uedt-upload')
            Install = (Join-Path $env:LOCALAPPDATA 'UE-DT Launcher\portable')
        }
    } catch {
        $global:LASTEXITCODE = 2
        & $writeUedtError 'windows-setup-values' 2 '-' '' $_
    }
}
```

```powershell
& {
$writeUedtError = {
param([string]$Stage, [int]$Code, [string]$Log, [string]$Reason,
      [System.Management.Automation.ErrorRecord]$Failure, [string]$DetailLog)

$utf8 = [Text.UTF8Encoding]::new($false)
$word = '(?:"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^\s''"\\])+'
$option = '(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(' + $word + ')'
$fields = '[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호'
$field = '(?im)(?=\b(?:' + $fields + ')\b["'']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))'
$tokenParser = [regex]::new('\G' + $word)
$authorization = '(?im)\bauthorization\b["'']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)'
$pem = '(?is)-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----.*?(?:-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\z)'

function Normalize-UedtText([string]$Text) {
    $Text = $Text -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    [regex]::Replace($Text, '\\u00([2-7][a-fA-F0-9])', {
        param($escape)
        [string][char][Convert]::ToInt32($escape.Groups[1].Value, 16)
    })
}

function Get-UedtSecretSpellings([string]$Text) {
    $Text = Normalize-UedtText $Text
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Text, $option)) { $tokens.Add($match.Groups[2].Value) }
    foreach ($match in [regex]::Matches($Text, $field)) {
        $tail = $match.Groups[1].Value.Trim()
        if ($tail) { $tail }
        $value = $tokenParser.Match($tail)
        if ($value.Success) { $tokens.Add($value.Value) }
    }
    foreach ($token in $tokens) {
        if ($token.StartsWith('"') -and $token.EndsWith('"')) { $token.Substring(1, $token.Length - 2) }
        if ($token -cmatch '^''(?:[^'']|'''')*''$') {
            $raw = $token.Substring(1, $token.Length - 2).Replace("''", "'")
        } else {
            $fragments = [regex]::Matches($token, '"(?:\\.|[^"\\])*"|''[^'']*''|\\[^\r\n]|[^''"\\]+')
            $raw = -join $(foreach ($fragment in $fragments) {
                $word = $fragment.Value
                if ($word.StartsWith("'") -or $word.StartsWith('"')) {
                    $word.Substring(1, $word.Length - 2)
                } elseif ($word.StartsWith('\')) {
                    $word.Substring(1)
                } else { $word }
            })
        }
        if ($raw) {
            $posixQuote = "'" + [char]34 + "'" + [char]34 + "'"
            $token
            $raw
            "'" + $raw.Replace("'", "''") + "'"
            "'" + $raw.Replace("'", $posixQuote) + "'"
        }
    }
    foreach ($match in [regex]::Matches($Text, $authorization)) {
        foreach ($entry in ($match.Groups[1].Value -split '\r?\n')) {
            $value = $entry.Trim()
            if (!$value) { continue }
            $value
            $value -replace '^(?:basic|bearer)\s+', ''
            if ($value -match '^("(?:\\.|[^"\\])*"|''[^'']*'')') { $Matches[1].Substring(1, $Matches[1].Length - 2) }
        }
    }
    foreach ($pattern in '(?i)\bbearer[ \t]+(\S+)', '(?i)(?:https?|wss?|ftp)://([^/@\s]+)@') {
        foreach ($match in [regex]::Matches($Text, $pattern)) { $match.Groups[1].Value }
    }
    foreach ($match in [regex]::Matches($Text, $pem)) { $match.Value }
}

function Protect-UedtText([string]$Text, [string]$SecretPattern) {
    $Text = Normalize-UedtText $Text
    if ($SecretPattern) { [regex]::Replace($Text, $SecretPattern, '<redacted>') } else { $Text }
}

function Read-UedtLog([string]$Path) {
    if (!$Path -or $Path -eq '-') { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if (!$item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::ReadAllText($item.FullName, $utf8)
        }
    } catch {}
}

function Write-UedtPrivateLog([string]$Path, [string]$Text) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $acl = [Security.AccessControl.FileSecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity.User, 'FullControl', 'Allow'))
        $stream = [IO.FileStream]::new($Path, 'CreateNew', 'WriteData', 'None', 4096, 'None', $acl)
        try {
            $bytes = $utf8.GetBytes($Text)
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $identity.Dispose() }
}

function Limit-UedtLine([string]$Line) {
    $Line = ($Line -replace '\p{C}', ' ').Trim()
    if ($Line.Length -gt 200) { return ($Line.Substring(0, 199) + '…') }
    $Line
}

$original = Read-UedtLog $Log
$details = if ($DetailLog) { Read-UedtLog $DetailLog } else { $original }
if ($Failure) {
    $exception = $Failure.Exception.GetBaseException()
    $exceptionText = '{0}: {1}' -f $exception.GetType().Name, $exception.Message
    if (!$Reason) { $Reason = $exceptionText }
    $details = $details + "`n" + $exceptionText
}
$seed = @($original, $details, $Reason) -join "`n"
$pattern = (Get-UedtSecretSpellings $seed | Where-Object { $_ } | Sort-Object Length -Descending |
    ForEach-Object { [regex]::Escape($_) }) -join '|'
$lines = @((Protect-UedtText $details $pattern) -split '\r?\n' | ForEach-Object { Limit-UedtLine $_ } |
    Where-Object { $_ -and $_ -notmatch '^(?:[\w-]+ rc=|exit )-?\d+$' } | Select-Object -Last 10)
$cause = if ($Reason) { (Protect-UedtText $Reason $pattern) -split '\r?\n' | Select-Object -First 1 } else { $lines | Select-Object -Last 1 }
if (!$cause) { $cause = '표시할 세부 원인이 없습니다.' }
$cause = Limit-UedtLine $cause

$share = '전달용 로그를 기록할 수 없습니다.'
try {
    if ($null -eq $original) {
        $Log = Join-Path ([IO.Path]::GetTempPath()) ('uedt-operator-error-' + [guid]::NewGuid().ToString('N') + '.log')
        $original = (@($cause) + $lines -join [Environment]::NewLine)
        Write-UedtPrivateLog $Log $original
    }
    $path = [IO.Path]::GetFullPath($Log) + '.share.log'
    Write-UedtPrivateLog $path (Protect-UedtText $original $pattern)
    $share = $path -replace '\p{C}', ' '
} catch {}

$block = @('===== 오류 (이 부분을 복사해서 전달) =====',
    "단계: $Stage   종료 코드: $Code", "원인: $cause") + @($lines | Where-Object { $_ -cne $cause }) +
    @("로그: $share", '===== 끝 =====')
$previousEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = $utf8
    [Console]::Error.WriteLine([Environment]::NewLine + ($block -join [Environment]::NewLine))
} finally { [Console]::OutputEncoding = $previousEncoding }
}
    $ErrorActionPreference = 'Stop'
    $global:LASTEXITCODE = 0
    try {
    if (!$UedtSetup -or !$UedtSetup.Upload -or !$UedtSetup.Install) { throw '값 세팅 블록부터 실행하세요.' }
    $Upload = $UedtSetup.Upload
    $Install = $UedtSetup.Install
    $ErrorActionPreference = 'Stop'
    $zip = Join-Path $Upload 'launcher-win-x64.zip'
    $profile = Join-Path $Upload 'company-enrollment.json'
    if (!(Test-Path -LiteralPath $profile -PathType Leaf) -or (Test-Path -LiteralPath $Install)) {
        throw '신규 폴더와 등록 프로필 경로를 확인하세요.'
    }
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine '6e5fb5e6f19f41b381f18dd6d8ae0b8e7b4f8f85b50d5de1d414a3084313b53a') {
        throw '승인 ZIP 해시가 다릅니다.'
    }
    [void](New-Item -ItemType Directory -Path $Install)
    Expand-Archive -LiteralPath $zip -DestinationPath $Install
    Copy-Item -LiteralPath $profile -Destination (Join-Path $Install 'company-enrollment.json')
    Start-Process -FilePath (Join-Path $Install 'UeDtLauncher.exe')
    Write-Output ('OK stage=windows-setup install={0}' -f $Install)
    } catch {
        $global:LASTEXITCODE = 1
        & $writeUedtError 'windows-setup' 1 '-' '' $_
    }
}
```

3. **이 PC 등록**에서 배포 대상과 출처 확인을 진행합니다. 운영자가 배정한 고유 PC 이름으로 요청을 만든 뒤 **공개 요청 파일 만들기**에서 나온 .enroll.json만 운영자에게 전달합니다.
4. 서버 운영자가 4장 4단계와 같은 방법으로 요청을 승인하면 같은 Windows 계정에서 **전달 후 등록 확인**을 누릅니다. 등록 완료와 새 바로가기를 확인하세요. 키와 설정은 현재 사용자의 LocalAppData에 보존됩니다.
5. 새 바로가기에서 **연결 진단**과 승인 DT의 설치·실행을 확인합니다. 실패하면 진단 보고서를 보존하고 IP/권한/트랙 및 등록 설정을 확인한 뒤 등록 확인을 반복합니다.

Windows 로그인 때 실행하려면 같은 사용자로 **Win+R**에서 `shell:startup`을 열고 등록이 만든 바로가기를 복사하세요. **설치된 프로그램 자동 업데이트**는 기본 꺼짐이며, **설정 → 일반**에서 켜고 저장하면 등록·트랙에서 기존 설치의 서명된 권장판을 확인해 설치합니다. 앱을 사용 중이면 종료한 뒤 갱신을 기다리세요. 갱신한 프로그램은 프로그램 화면에서 **실행**을 누릅니다.

## 7. 주의사항

- 실행 창에서 실패를 보면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.
- 로그를 전달하려면 결과에 표시된 `.share.log` 내용을 확인하고 승인된 전달 채널을 사용하세요. 특수 형식으로 반복된 비밀값 일부가 남을 수 있으므로 전달 전에 키·토큰·비밀번호를 한 번 더 확인하세요.
- 승인 채널에서 받은 외부 SHA-256을 먼저 대조하세요. FTP는 바이너리 모드를 사용하세요. 3D 앱 전송 완료 폴더와 권한은 [8장](#8-3d-앱-패키지-올리기와-등록)에서 확인합니다.
- 서버와 Linux 런처는 비root 계정으로 실행합니다. 전환할 때는 su - 뒤에 승인 계정명을 지정하고 홈인지 확인하세요. SSH를 다시 열면 해당 값 세팅 블록부터 실행합니다.
- 다른 사용자가 쓰는 상위 폴더는 런처가 거부할 수 있습니다. 표시된 폴더만 권한을 정비하고 링크와 소유자를 확인하세요.
- 암호·승인·콘솔 입력을 묻는 명령은 한 줄씩 실행하세요. Linux 업데이트의 괄호 블록 안에서 보관 확인이 나오면 표시된 질문에만 응답합니다.
- 서버 점검 로그는 결과 줄에 표시된 경로와 ~/uedt-update-logs에서 확인하세요. Linux는 홈의 uedt-linux-update 로그와 확인 결과의 log 경로, Windows는 LocalAppData의 uedt-update 폴더와 확인 결과의 log 경로를 확인합니다. 실패 단계·종료 코드·로그 경로를 기록합니다.
- 값 블록, 등록 설정, 키·암호와 현장 로그는 승인된 저장소와 전달 경로에서만 공유하세요. 각 장비에서 승인 DT 실행과 실제 화면·스트리밍·장시간 동작을 확인하세요.

Linux 런처 로그를 정리하려면 같은 등록 계정에서 3장의 값 세팅을 실행한 뒤 다음 블록을 실행합니다. 대상과 용량을 읽고 삭제할 때만 `y`를 입력하세요.

```bash
{
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
UEDT_EXIT_CODE=0
(
  values=$(python3 -I -B - linux "$HOME/uedt-linux-values.json" '1.1.7' '226ff8260adb7bfe2d5fb7bb71a717716a1a5994' <<'UEDT_VALUES'
import json, os, pwd, re, stat, sys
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
                or re.search(r"[\x00-\x1f\x7f]", value[key])):
            raise ValueError()
    print("\n".join(value[key] for key in fields))
except (OSError, ValueError, TypeError, KeyError):
    sys.exit(1)
UEDT_VALUES
  ) || { uedt_error values 2 - '값 세팅 블록부터 실행'; exit 2; }
  launcher=${values%%$'\n'*}
  config=${values#*$'\n'}
  uedt_run launcher python3 -I -B - "$launcher" "$config" <<'UEDT_PATHS'
import os, shlex, stat, sys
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
UEDT_PATHS
  rc=$?
  if (( rc != 0 )); then exit "$rc"; fi
  active=$(uedt_run active-path "$launcher" --active-launcher-path --config "$config") || exit $?
  if ! [[ "$active" = /* && "$active" != *$'\n'* && -f "$active" && -x "$active" &&
          "${active##*/}" = "${launcher##*/}" ]]; then
    uedt_error active-path 1 - '검증된 활성 런처 경로를 찾지 못했습니다.'
    exit 1
  fi
  uedt_run log-clean "$active" log clean --config "$config"
) || UEDT_EXIT_CODE=$?
uedt_status "$UEDT_EXIT_CODE"
} && :
```

패키징 서버에서는 운영 계정으로 `/dt/publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer log clean --config /dt/config/server.json`을 실행합니다. Linux 런처는 활성 실행 파일의 폴더에서 `./UeDtLauncher log clean --config "$config"`를 실행하거나 위 확인 블록을 사용하세요. Windows는 알림 영역 **로그 파일 정리 → 로그 파일 삭제**를 사용합니다. 후보와 용량을 먼저 확인합니다. 제품이 허용한 로그만 대상이며 최근 20개 점검 로그, 상태·저널·키 백업·감사 기록·UE 로그는 보존합니다.

## 8. 3D 앱 패키지 올리기와 등록

> ⚠️ SSH 접속마다 값 세팅 블록부터.

실패하면 `===== 오류`부터 `===== 끝 =====`까지 복사해서 전달하세요.

**패키징 서버 / `uedt-operator`의 비root SSH Bash.** 새 반입마다 이 블록 전체를 실행합니다. 프로젝트 ID, 환경, 채널, 앱 버전, 플랫폼을 개발자가 준비한 `release.json`에 맞추고 이번에만 사용할 FTP 폴더명을 지정합니다. 이후 확인과 복구까지 같은 SSH 세션을 사용합니다. `OK stage=values`의 로그에 적힌 대상과 경로를 확인하세요. 이 절차는 해당 세션의 보호된 홈 폴더에 작업 기록을 남깁니다. 세션이 끊기면 기존 단계 로그와 서버 작업 상태를 운영 책임자와 대조한 뒤 이어갈 방법을 정합니다.

단계 명령은 줄 끝의 `&& :`까지 붙여넣으세요. `set -e`가 켜진 SSH에서도 실패 후 다음 명령에서 `$?`로 원래 종료 코드를 확인합니다.

```bash
# Source from a verified bundle or embed in a rollout block.
uedt_error() {
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then
        if [[ -r ${3:-} ]]; then tail -n 15 -- "$3" >&2; fi
        if [[ -n ${4:-} ]]; then printf '%s\n' "$4" >&2; fi
        return 0
    fi
    if _uedt_render_error "$@" >&2 2>/dev/null; then
        return 0
    fi
    local log=${3:-} share= reason='Python 오류 표시 도구를 실행할 수 없습니다.'
    if [[ ! -f $log ]]; then
        log=$(mktemp -- /tmp/uedt-operator-error.XXXXXXXX.log 2>/dev/null) || log=
        if [[ -n $log ]]; then printf '%s\n' "$reason" >"$log"; fi
    fi
    if [[ -n $log ]] && (umask 077; set -o noclobber; printf '%s\n' "$reason" >"$log.share.log") 2>/dev/null; then
        share=$log.share.log
    fi
    printf '%s\n' '' '===== 오류 (이 부분을 복사해서 전달) =====' \
        "단계: $1   종료 코드: $2" "원인: $reason" \
        "로그: ${share:-전달용 로그를 기록할 수 없습니다.}" '===== 끝 =====' >&2
}

_uedt_render_error() {
    PYTHONIOENCODING=utf-8 python3 -I -B - "$@" <<'UEDT_OPERATOR_ERROR'
"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
from collections import deque
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary.
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."

_SECRET_NAME = (r"[\w.-]*(?:password|passwd|passphrase|passcode|token|secret|private[-_ ]?key|signing[-_ ]?key)"
                r"(?:[-_]?pem)?|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호")
_FIELD = re.compile(
    r"""(?im)(?=\b(?:%s)\b["']?(?:[ \t]*[:=][ \t]*(?:\r?\n[ \t]*)?|[ \t]+)([^\r\n]+))"""
    % _SECRET_NAME
)
_WORD = r"""(?:"(?:\\.|[^"\\])*"|'[^']*'|\\[^\r\n]|[^\s'"\\])+"""
_TOKEN = re.compile(_WORD)
_OPTION = re.compile(
    r"""(?i)((?:--[\w-]*(?:password|passwd|passphrase|passcode|token|secret|authorization|private-key|signing-key)|"""
    r"""(?<!\S)-pass(?:in|out))\b(?:[ \t]*=[ \t]*|\s+))(""" + _WORD + ")"
)
_AUTHORIZATION = re.compile(r"""(?im)\bauthorization\b["']?(?:[ \t]*[:=][ \t]*|[ \t]+)([^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""")
_PEM = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----[\s\S]*?(?:"
                  r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----|\Z)", re.I)


def secret_spellings(text):
    text = normalized(text)
    spellings = set()
    tokens = [match[2] for match in _OPTION.finditer(text)]
    for match in _FIELD.finditer(text):
        tail = match[1].strip()
        spellings.add(tail)
        value = _TOKEN.match(tail)
        if value:
            tokens.append(value[0])
    for token in tokens:
        if token.startswith('"') and token.endswith('"'):
            spellings.add(token[1:-1])
        if re.fullmatch(r"'(?:[^']|'')*'", token):
            raw = token[1:-1].replace("''", "'")
        else:
            try:
                raw = shlex.split(token)[0]
            except (ValueError, IndexError):
                raw = token
        if raw:
            spellings.update((token, raw, shlex.quote(raw), "'" + raw.replace("'", "''") + "'"))
    for match in _AUTHORIZATION.finditer(text):
        for entry in match[1].splitlines():
            value = entry.strip()
            spellings.add(value)
            # Capture the credential separately from its authorization scheme.
            spellings.add(re.sub(r"(?i)^(?:basic|bearer)\s+", "", value))
            quoted = re.match(r"""^("(?:\\.|[^"\\])*"|'[^']*')""", value)
            if quoted:
                spellings.add(quoted[1][1:-1])
    spellings.update(match[1] for match in re.finditer(r"(?i)\bbearer[ \t]+(\S+)", text))
    spellings.update(match[1] for match in re.finditer(r"(?i)(?:https?|wss?|ftp)://([^/@\s]+)@", text))
    spellings.update(match[0] for match in _PEM.finditer(text))
    spellings.discard("")
    return spellings


def normalized(value):
    value = ANSI.sub("", value)
    return JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), value)


def mask_text(value, spellings=None):
    value = normalized(value)
    spellings = (spellings or set()) | secret_spellings(value)
    if spellings:
        pattern = "|".join(map(re.escape, sorted(spellings, key=len, reverse=True)))
        value = re.sub(pattern, "<redacted>", value)
    return value


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


def redacted(lines, spellings=None):
    in_traceback = False
    frame = None
    for line in mask_text("\n".join(line.rstrip("\r\n") for line in lines), spellings).splitlines():
        if line.startswith("Traceback (most recent call last):"):
            in_traceback = True
            frame = None
            continue
        if in_traceback:
            if line.lstrip().startswith("File "):
                frame = line.strip()
                continue
            if line[:1].isspace():
                continue
            in_traceback = False
            if frame:
                yield readable(frame)
        line = readable(line).strip()
        if line:
            yield line


def short(line):
    return line if len(line) <= 200 else line[:199] + "…"


def exit_code(rc):
    return 128 - rc if rc < 0 else rc


def exception_lines(error):
    if isinstance(error, subprocess.CalledProcessError):
        # str(error) includes the full argv, which can carry credentials.
        yield "외부 명령이 종료 코드 {}로 실패했습니다.".format(exit_code(error.returncode))
        if error.stderr:
            detail = error.stderr
            if isinstance(detail, bytes):
                detail = detail.decode("utf-8", errors="replace")
            yield from detail.splitlines()
        return
    frames = traceback.extract_tb(error.__traceback__)
    message = "작업을 중단했습니다." if isinstance(error, KeyboardInterrupt) else str(error)
    yield from ("{}: {}".format(type(error).__name__, message)).splitlines()
    if frames:
        frame = frames[-1]
        # Source text and local variables can expose credentials.
        yield "{}:{} ({})".format(Path(frame.filename).name, frame.lineno, frame.name)


def write_utf8(lines):
    text = "\n" + "\n".join(lines) + "\n"
    if hasattr(sys.stderr, "buffer"):
        sys.stderr.flush()
        sys.stderr.buffer.write(text.encode("utf-8", errors="replace"))
        sys.stderr.buffer.flush()
    else:
        sys.stderr.write(text)


def failure_log(lines):
    """Keep a private failure-only log when the operation has no existing log."""
    try:
        # TMPDIR can point inside a signed launcher slot. A failure report must
        # never create a new file in that namespace.
        fd, name = tempfile.mkstemp(prefix="uedt-operator-error-", suffix=".log", dir="/tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            for line in lines:
                print(line, file=stream)
        return os.path.abspath(name)
    except OSError:
        return None


def read_log(path):
    if not path or path == "-":
        return None
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        with os.fdopen(fd, "r", encoding="utf-8", errors="replace") as source:
            if stat.S_ISREG(os.fstat(source.fileno()).st_mode):
                return source.read()
    except OSError:
        pass
    return None


def share_log(log, text, spellings):
    if not log:
        return None
    try:
        path = os.path.abspath(log) + ".share.log"
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as stream:
            stream.write(mask_text(text, spellings))
        return path
    except OSError:
        return None


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    original = read_log(log)
    source = read_log(detail_log) if detail_log else original
    exception = list(exception_lines(error)) if error is not None else []
    spellings = secret_spellings("\n".join([original or "", source or "", reason or "", *exception]))
    evidence = list(redacted(exception, spellings))
    details = deque(maxlen=10)
    if source:
        tail = source.encode("utf-8")[offset:].decode("utf-8", errors="replace")
        for line in redacted(tail.splitlines(), spellings):
            if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                    ("===== ", "단계: ", "로그: ")):
                details.append(short(line))
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines(), spellings), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if os.environ.get("UEDT_OPERATOR_TTY_LOG") == "1":
        try:
            os.write(9, ("\n".join([cause, *(line for line in details if line != cause)]) + "\n").encode("utf-8"))
        except OSError:
            pass
        return rc
    if os.environ.get("UEDT_OPERATOR_PARENT") == "1":
        write_utf8([cause, *(line for line in details if line != cause)])
        return rc
    if original is None:
        log = failure_log([stage, cause, *details])
        original = read_log(log)
    share = share_log(log, original, spellings) if original is not None else None
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(share) if share else "전달용 로그를 기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    sys.stderr = sys.stdout
    report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
UEDT_OPERATOR_ERROR
}

uedt_run() {
    local stage=$1 rc=0 log scratch stdout_pid stderr_pid
    shift
    if [[ ${UEDT_OPERATOR_PARENT:-} == 1 ]]; then "$@"; return; fi
    log=$(mktemp -- /tmp/uedt-command.XXXXXXXX.log) || return
    scratch=$(mktemp -d -- /tmp/uedt-command.XXXXXXXX) || return
    mkfifo -- "$scratch/stdout" "$scratch/stderr" || { rc=$?; uedt_error "$stage" "$rc" "$log"; return "$rc"; }
    tee -- "$log" <"$scratch/stdout" &
    stdout_pid=$!
    tee -- "$scratch/error.log" <"$scratch/stderr" >&2 &
    stderr_pid=$!
    UEDT_OPERATOR_PARENT=1 "$@" >"$scratch/stdout" 2>"$scratch/stderr" || rc=$?
    wait "$stdout_pid" || :
    wait "$stderr_pid" || :
    if [[ -s $scratch/error.log ]]; then
        printf '\n' >>"$log" || :
        cat -- "$scratch/error.log" >>"$log" || :
    fi
    rm -f -- "$scratch/stdout" "$scratch/stderr" "$scratch/error.log" || :
    rmdir -- "$scratch" || :
    if (( rc != 0 )); then
        uedt_error "$stage" "$rc" "$log"
    else
        rm -f -- "$log" || :
    fi
    return "$rc"
}

uedt_status() {
    UEDT_EXIT_CODE=$1
    return "$1"
}

uedt_setup() {
    local script=$1 stage=$2 rc
    shift
    if [[ ! -f $script ]]; then rc=127
    elif [[ ! -x $script ]]; then rc=126
    elif ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r ${script%/*}/dt-setup.py || ! -r ${script%/*}/dt_setup_guard.py || ! -r ${script%/*}/operator_error.py ]]; then rc=1
    else
        "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - '승인 번들의 실행 권한, Python 3와 동봉 모듈을 확인하세요.'
    return "$rc"
}

uedt_python() {
    local stage=$1 script=$2 rc
    shift 2
    if ! command -v python3 >/dev/null; then rc=127
    elif [[ ! -r $script || ! -r $_uedt_error_python ]]; then rc=2
    else
        python3 "$script" "$@"
        return
    fi
    uedt_error "$stage" "$rc" - 'Python 3, 실행 스크립트와 동봉 모듈을 확인하세요.'
    return "$rc"
}
project=demo-city
environment=prod
channel=stable
app_version=2.4.0
platform=linux-x64
package_folder="upload-${project}-${app_version}-${environment}-${channel}-${platform}"
package_root='/srv/uedt-example'
package_account='uedt-operator'
package_run=
unset package_intake_confirmation package_job package_confirmation package_rollback_confirmation

uedt_package_step() {
  local stage=$1 answer= rc=0
  case "$stage" in
    intake) answer=${package_intake_confirmation:-}; unset package_intake_confirmation ;;
    approve) answer=${package_job:-}; unset package_job ;;
    promote) answer=${package_confirmation:-}; unset package_confirmation ;;
    rollback) answer=${package_rollback_confirmation:-}; unset package_rollback_confirmation ;;
  esac
  package_log=$(mktemp -- "$HOME/uedt-package-$stage.XXXXXXXX.log" 2>/dev/null) || {
    rc=$?
    UEDT_EXIT_CODE=$rc
    uedt_error "$stage" "$rc" - '홈에 작업 로그를 만들 수 없습니다.'
    return "$rc"
  }
  if [[ $stage == values ]]; then
    package_run=$(mktemp -d -- "$HOME/.uedt-package.XXXXXXXX" 2>>"$package_log") || rc=$?
  fi
  if [[ $rc == 0 ]]; then
    uedt_package_run "$stage" "$answer" >"$package_log" 2>&1 || rc=$?
  fi
  if [[ $rc == 0 ]]; then
    printf 'OK stage=%s log=%s\n' "$stage" "$package_log"
  else
    uedt_error "$stage" "$rc" "$package_log"
  fi
  UEDT_EXIT_CODE=$rc
  return "$rc"
}

uedt_package_run() {
  python3 - "$1" "$2" "$package_run" "$$" "$package_account" "$package_root" \
    "$project" "$environment" "$channel" "$app_version" "$platform" "$package_folder" <<'PY'
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import stat
import subprocess
import sys

stage, answer, run, shell, account, root, project, env, channel, version, platform, folder = sys.argv[1:]
fields = ("projectId", "environment", "channel", "version", "platform")
target = [project, env, channel, version, platform]
release = "/".join(target)
track = "/".join([project, env, channel, platform])
flags = ["--project-id", project, "--environment", env, "--channel", channel, "--platform", platform]
base = Path(root)
store = base / "store"
server = base / "publish/dt-current/server-linux-x64/UeDtLauncher.DistributionServer"
config = base / "config/server.json"
inputs = [shell, account, root, folder, target]
state_file = Path(run) / "state.json"

def require(condition, message):
    if not condition:
        sys.exit(message)

def unique_fields(pairs):
    result, keys = {}, set()
    for key, value in pairs:
        folded = key.casefold()
        require(folded not in keys, "JSON의 중복 필드를 확인하세요. " + key)
        keys.add(folded)
        result[key] = value
    return result

def document(path):
    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_fields)

def protected(path, kind):
    info = path.lstat()
    require(kind(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o022,
            "파일 종류·소유자·그룹/기타 쓰기 권한을 확인하세요. " + str(path))
    return info

def command(*args):
    sys.stdout.flush()
    result = subprocess.run([str(server), *args, "--config", str(config)], stdout=subprocess.PIPE)
    sys.stdout.buffer.write(result.stdout)
    sys.stdout.buffer.flush()
    if result.returncode:
        sys.exit(result.returncode if result.returncode > 0 else 128 - result.returncode)
    output = result.stdout.decode("utf-8")
    start = re.search(r"^{", output, re.M)
    require(start is not None, "서버 로그에서 JSON 결과를 확인하세요.")
    return json.loads(output[start.start():])

def package_metadata(directory, digest, verify_zip):
    protected(directory, stat.S_ISDIR)
    sidecar = directory / "release.json"
    protected(sidecar, stat.S_ISREG)
    with sidecar.open("rb") as stream:
        raw = stream.read(1024 * 1024 + 1)
    require(0 < len(raw) <= 1024 * 1024, "release.json 크기를 확인하세요.")
    meta = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_fields)
    require([meta[key] for key in fields] == target, "release.json의 대상이 값 블록과 다릅니다.")
    require(meta["packageSha256"].lower() == digest, "release.json의 SHA-256이 승인한 ZIP과 다릅니다.")
    name = meta["packageFile"]
    require(name == Path(name).name and re.fullmatch(r"[^/\\:]+\.zip", name, re.I), "ZIP 이름을 확인하세요.")
    archive = directory / name
    require(protected(archive, stat.S_ISREG).st_size == meta["packageSize"], "ZIP 크기가 다릅니다.")
    if verify_zip:
        actual = hashlib.sha256()
        with archive.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                actual.update(chunk)
        require(actual.hexdigest() == digest, "ZIP 파일의 SHA-256이 다릅니다.")
    return hashlib.sha256(raw).hexdigest()

def inspect_job(receipt):
    job = command("inspect", receipt["jobId"])
    require(job["id"] == receipt["jobId"] and
            Path(job["source"]) == store / "incoming" / ("ftp-" + receipt["uploadId"]),
            "서버 작업이 이번 FTP 접수와 다릅니다.")
    return job

def check_publication(receipt, job):
    require(job["state"] == "published", "이번 FTP 작업의 게시 상태를 확인하세요.")
    published = document(store / "releases" / release / "publication.json")
    require(published["jobId"] == receipt["jobId"] and published["packageSha256"].lower() == receipt["sha256"],
            "게시 기록의 작업 ID 또는 ZIP 해시가 이번 접수와 다릅니다.")

def recommendation():
    result = command("promotion", "inspect", *flags)
    require(result["track"] == track and type(result["revision"]) is int and result["revision"] >= 0,
            "트랙과 revision을 확인하세요.")
    return [result["recommendedRelease"], result["revision"]]

def change_recommendation(selected, revision, reason):
    parts = selected.split("/")
    require(len(parts) == 5 and [parts[0], parts[1], parts[2], parts[4]] == [project, env, channel, platform],
            "권장판 대상이 이번 접수의 트랙과 다릅니다.")
    result = command("promote", *flags, "--version", parts[3], "--expected-revision", str(revision), "--reason", reason)
    require(result["track"] == track and result["recommendedRelease"] == selected,
            "서버 권장판 결과를 확인하세요.")
    return [selected, result["revision"]]

def save(state):
    temporary = state_file.with_suffix(".next")
    with temporary.open("w", encoding="utf-8") as stream:
        json.dump(state, stream)
    os.replace(str(temporary), str(state_file))

def run_stage():
    require(os.getuid() != 0 and pwd.getpwuid(os.getuid()).pw_name == account,
            "지정한 비root 운영 계정의 Bash에서 실행하세요.")
    require(run, "값 블록부터 실행하세요.")
    protected(Path(run), stat.S_ISDIR)
    if stage == "values":
        require(not state_file.exists(), "값 블록 전체를 다시 붙여넣으세요.")
        require(all(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,127}", value) for value in target + [folder])
                and platform in ("linux-x64", "windows-x64"), "대상 값과 FTP 폴더 이름을 확인하세요.")
        require(Path(document(config)["root"]) == store, "서버 설정의 저장소가 FTP 경로와 다릅니다.")
        state = {"inputs": inputs, "intakeStarted": False}
        save(state)
        print(release + " " + str(store / "ftp-inbox" / folder))
        return
    protected(state_file, stat.S_ISREG)
    state = document(state_file)
    require(state["inputs"] == inputs, "값 블록 이후 대상이 바뀌었습니다. 값을 확인하고 처음부터 실행하세요.")
    require(Path(document(config)["root"]) == store, "서버 설정의 저장소가 FTP 경로와 다릅니다.")
    if stage == "intake":
        require(not state["intakeStarted"], "이미 접수를 시도했습니다. 원래 로그와 작업 상태를 확인하세요.")
        match = re.fullmatch(r"접수 " + re.escape(folder) + r" ([0-9A-Fa-f]{64})", answer)
        require(match is not None, "이번 FTP 완료 폴더와 승인한 ZIP의 SHA-256을 새로 입력하세요.")
        digest = match[1].lower()
        directory = store / "ftp-inbox" / folder
        metadata_digest = package_metadata(directory, digest, verify_zip=True)
        require(len(list(directory.iterdir())) == 2, "완료 폴더에 ZIP과 release.json 두 파일만 두세요.")
        state["intakeStarted"] = True
        save(state)
        result = command("release", "intake-ftp", "--source", str(directory))
        require(result["state"] == "pending" and result["originalRemoved"] and not result["preservedAt"] and
                re.fullmatch("[0-9a-f]{24}", result["jobId"]) and re.fullmatch("[0-9a-f]{32}", result["uploadId"]),
                "접수 결과가 pending 상태인지와 원본 보존 위치를 확인하세요.")
        receipt = {"jobId": result["jobId"], "uploadId": result["uploadId"], "releaseId": release,
                   "sha256": digest, "metadataSha256": metadata_digest}
        job = inspect_job(receipt)
        require(job["state"] == "pending" and job["snapshot"], "접수한 작업의 스냅샷을 확인하세요.")
        require(package_metadata(Path(job["snapshot"]), digest, verify_zip=False) == metadata_digest,
                "접수 스냅샷의 release.json이 승인한 반입물과 다릅니다.")
        state["receipt"] = receipt
        print(json.dumps(receipt))
    else:
        receipt = state.get("receipt")
        require(receipt and receipt["releaseId"] == release, "이번 접수 기록이 없습니다. 접수 로그를 확인하세요.")
        print(json.dumps(receipt))
        if stage == "approve":
            require(answer == receipt["jobId"], "입력한 작업 ID가 이번 접수와 다릅니다.")
            job = inspect_job(receipt)
            if job["state"] != "published":
                require(job["state"] in ("pending", "publishing") and job["snapshot"], "승인할 스냅샷을 확인하세요.")
                require(package_metadata(Path(job["snapshot"]), receipt["sha256"], verify_zip=True) == receipt["metadataSha256"],
                        "작업 스냅샷의 release.json이 이번 접수와 다릅니다.")
                result = command("approve", receipt["jobId"])
                require(result["releaseId"] == release and result["jobId"] == receipt["jobId"] and
                        result["metadata"]["packageSha256"].lower() == receipt["sha256"], "게시 결과가 접수 기록과 다릅니다.")
                job = inspect_job(receipt)
            check_publication(receipt, job)
        else:
            check_publication(receipt, inspect_job(receipt))
            if stage == "preview":
                require("promotion" not in state, "이번 권장판 지정이 이미 끝났습니다. 확인 또는 복구로 진행하세요.")
                state["preview"] = recommendation()
                require(state["preview"][0] != release, "현재 권장판이 이미 이 버전입니다. 기존 승격 기록을 확인하세요.")
            elif stage == "promote":
                prior = state.get("preview")
                require(prior and "promotion" not in state and answer == "승격 " + release,
                        "현재 권장판을 조회하고 이번 릴리스 ID를 확인하세요.")
                require(recommendation() == prior, "조회 뒤 권장판 또는 revision이 바뀌었습니다. 다시 조회하세요.")
                state["promotion"] = change_recommendation(release, prior[1], "정확한 버전 설치·실행 검증 완료")
            elif stage in ("rollback-preview", "rollback"):
                previous = state.get("preview", [None])[0]
                require(previous and "promotion" in state and "restored" not in state,
                        "이전 권장판 또는 이번 승격 기록이 없습니다. 운영 책임자에게 인계하세요.")
                require(recommendation() == state["promotion"], "권장판 또는 revision이 바뀌었습니다. 운영 책임자에게 인계하세요.")
                print("복구 대상: " + previous)
                if stage == "rollback":
                    require(state.get("rollbackPreview") == state["promotion"] and answer == "복구 " + previous,
                            "복구 조회를 실행하고 이전 릴리스 ID를 확인하세요.")
                    state["restored"] = change_recommendation(previous, state["promotion"][1], "승격 후 문제 확인 · 이전 권장판 복구")
                else:
                    state["rollbackPreview"] = state["promotion"]
            elif stage == "verify":
                expected = state.get("restored") or state.get("promotion")
                require(expected and recommendation() == expected, "현재 권장판 또는 revision이 이번 기록과 다릅니다.")
                projects = command("overview", "--section", "projects", "--format", "json")["projects"]["data"] or []
                require(any(row["track"] == track and row["recommendedRelease"] == expected[0]
                            for item in projects for row in item["tracks"]), "overview에서 권장판을 확인할 수 없습니다.")
            else:
                sys.exit("단계 이름을 확인하세요.")
    save(state)

try:
    run_stage()
except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
    sys.exit(str(error))
PY
}

uedt_package_step values && :
```

### 1단계 · 개발 PC에서 준비하고 FTP로 전송

UE 패키징을 끝낸 개발자가 Developer 런처의 `prepare-package`로 패키징 폴더 또는 ZIP과 프로젝트 프로필을 검사하고 반입물을 만듭니다. Linux 개발 PC 예시는 `./UeDtLauncher.Developer prepare-package --project-profile ./project.json --source ./DemoCity/Linux --version 2.4.0`입니다. Windows PowerShell에서는 개발자 EXE를 호출하고 출력에 `| Out-Host`를 붙입니다. `--project-profile`에는 승인 프로필, `--source`에는 완성한 UE 패키지, `--version`에는 앱 버전을 지정합니다. 생성 위치는 명령 출력에서 확인합니다. 생성된 `package.zip`(또는 `release.json`의 `packageFile`에 적힌 ZIP)과 외부 `release.json`을 그대로 사용합니다. 메타데이터에 있는 프로젝트·환경·채널·버전·플랫폼과 ZIP 이름·크기·SHA-256을 확인합니다. 일반 운영용 Shipping 예시는 `prod/stable`입니다.

FTP 클라이언트에서 **바이너리**를 선택하고, 패키징 서버에 `uedt-operator`로 접속해 **`/srv/uedt-example/store/ftp-inbox/` 바로 아래의 새 `package_folder`**에 두 파일만 올립니다. 전송 내역에서 두 파일 모두 완료인지 확인하고 전송을 닫습니다. 실패하면 전송 로그에서 파일 이름·크기와 대상 경로를 확인합니다. [1장 FTP 표](#1-패키징-서버-업데이트)의 제품 업데이트 반입물은 그 장의 폴더를 사용합니다.

운영자는 완료 폴더가 자기 소유이고 inbox와 incoming이 같은 로컬 마운트인지 확인합니다. 1장의 도구 준비와 마찬가지로 완료된 반입물에 다른 계정의 쓰기 권한을 남기지 않습니다. `stat` 또는 `namei`로 확인하고, 그룹·기타 쓰기가 열린 경우 소유자가 링크가 아닌 완료 폴더와 두 파일에만 `chmod go-w`를 적용합니다. 상위 폴더나 다른 소유자의 파일은 운영 관리자에게 확인을 요청합니다. [7장 주의사항](#7-주의사항)

### 2단계 · 접수

이번 전송 완료 내역에서 폴더명을 확인하고 개발자가 승인 전달한 `release.json`의 `packageSha256`을 준비합니다. 확인 입력은 **`접수 폴더명 SHA-256`**입니다. 폴더명과 64자리 해시를 지금 받은 값으로 입력하세요. 예시 폴더명은 `upload-demo-city-2.4.0-prod-stable-linux-x64`입니다.

```bash
{ read -r -p '접수 폴더명 SHA-256 입력: ' package_intake_confirmation || { UEDT_EXIT_CODE=$?; package_intake_confirmation=; uedt_error intake "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step intake && :
```

서버에 접수하기 전에 이번 입력과 값 블록, FTP 폴더의 `release.json` 및 실제 ZIP 해시를 대조합니다. 하나라도 다르면 접수하지 않습니다. `OK stage=intake log=…`이면 로그의 `state: pending`과 마지막 접수 기록의 `uploadId`, `jobId`, `releaseId`, `sha256`을 확인하세요. 다음 단계에서 이 접수 기록을 사용합니다. 소형은 보통 수 초, 큰 ZIP은 해시 검사·복사·압축 검증으로 수 분 이상 걸릴 수 있습니다. 출력은 로그에 저장되므로 프롬프트가 돌아올 때까지 화면이 조용할 수 있습니다. 기다리는 동안 별도 SSH에서 로그나 콘솔 작업 상세를 읽을 수 있습니다.

접수 오류가 나면 완료 파일 누락·이름·크기·해시·소유자·마운트와 `preservedAt`을 확인합니다. 접수 ID나 작업 ID가 남았으면 같은 내용을 다시 전송하기 전에 콘솔 **2 작업 상세**에서 상태를 확인합니다. 접수 명령을 서버에 보낸 뒤에는 같은 실행의 재접수를 막습니다. FTP 완료 폴더명은 서버 이력에 남습니다.

### 3단계 · 승인과 정확한 버전 확인

운영 책임자의 게시 승인을 받은 뒤 이번 접수 로그의 `jobId`를 입력합니다. 입력과 기록이 일치하고 서버 스냅샷의 대상과 실제 ZIP 해시도 일치할 때만 이번 `jobId`를 승인합니다.

```bash
{ read -r -p '접수 로그의 jobId: ' package_job || { UEDT_EXIT_CODE=$?; package_job=; uedt_error approve "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step approve && :
```

`approve`는 게시만 합니다. `OK stage=approve log=…`의 `releaseId`가 값 블록의 대상과 같은지 확인합니다. 작은 패키지는 수 초, 큰 패키지는 압축 해제와 파일별 Manifest 해시·서명으로 수 분 이상 걸릴 수 있습니다. 시간이 길어지면 작업 상태를 조회합니다. 실패하면 로그의 작업 상태, 디스크 여유, 동일 릴리스 ID의 기존 게시 여부를 확인합니다. 이미 게시된 작업은 기록과 동일한 `releaseId`를 확인하고 이어서 검증합니다.

승격 전 개발자는 해당 트랙 권한이 있는 Developer 런처에서 방금 게시한 정확한 버전을 선택해 설치·실행합니다. 앱의 첫 화면, 필수 동작과 종료를 확인하고 실제 결과를 운영자에게 전달합니다.

### 4단계 · 권장판 지정

```bash
uedt_package_step preview && :
```

`OK stage=preview log=…`의 `track`, 현재 `recommendedRelease`와 `revision`을 확인하고 기록합니다. 새 트랙의 revision은 `0`입니다. 이 조회 결과를 다음 명령이 자동으로 사용합니다. 그사이 다른 승격이 있었다면 멈춥니다.

이 가이드의 확인 질문에 `승격 ` 뒤로 프로젝트/환경/채널/버전/플랫폼을 입력합니다. 위 예시의 전체 입력은 `승격 demo-city/prod/stable/2.4.0/linux-x64`입니다. Enter로 비워 두면 권장판을 바꾸지 않습니다. 서버의 직접 `promote` 명령은 추가 질문 없이 입력한 revision과 현재 revision을 대조합니다.

```bash
{ read -r -p '확인한 릴리스 ID를 승격 뒤에 입력: ' package_confirmation || { UEDT_EXIT_CODE=$?; package_confirmation=; uedt_error promote "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step promote && :
```

보통 수 초 후 `OK stage=promote log=…`가 나오면 로그의 `recommendedRelease`가 대상인지 확인합니다. 확인이 비었거나 revision이 충돌하면 같은 SSH 세션에서 4단계 조회부터 다시 실행합니다. 현재 권장판을 검토하고 승격 대상을 다시 입력하세요.

### 5단계 · 서버와 등록 PC에서 확인

```bash
uedt_package_step verify && :
```

보통 수 초 후 `OK stage=verify log=…`가 나오면 로그의 `recommendedRelease`와 overview 프로젝트 트랙의 권장 버전을 확인합니다. 확인 오류가 나면 요청 트랙과 현재 권장판을 대조합니다.

등록 PC 담당자는 해당 트랙 접근 권한이 있는 1.1.7 런처에서 프로젝트 목록을 새로 읽고 권장 버전이 앱 버전과 일치하는지 확인합니다. 앱을 정상 종료한 상태에서 설치 또는 업데이트하고 실행합니다. 내려받는 시간은 패키지 크기와 전송 속도에 따라 달라집니다. 성공 시 설치·실행 결과와 로그 경로를 기록합니다. 권장판이 보이지 않거나 설치에 실패하면 PC의 프로젝트·환경·채널·플랫폼과 연결 진단의 등록 권한, 설치 결과와 로그 경로를 확인합니다.

### 6단계 · 문제가 있을 때 이전 권장판 복구

운영 책임자가 복구를 승인하면 같은 SSH 세션에서 아래 조회를 실행합니다. 4단계에서 기록한 이전 `recommendedRelease`가 있어야 하고, 서버의 현재 권장판과 revision은 이번 승격 결과와 일치해야 합니다. 이미 다른 승격이 있었거나 이전 권장판이 없으면 작업을 중단하고 운영 책임자에게 인계합니다.

```bash
uedt_package_step rollback-preview && :
```

`OK stage=rollback-preview log=…`에서 현재 권장판과 **복구 대상**을 확인합니다. 확인 입력은 **`복구 이전-릴리스-ID`**로, 로그의 이전 릴리스 ID 전체를 넣습니다. 예를 들어 이전 버전이 2.3.0이면 `복구 demo-city/prod/stable/2.3.0/linux-x64`입니다.

```bash
{ read -r -p '복구 뒤에 이전 릴리스 ID 입력: ' package_rollback_confirmation || { UEDT_EXIT_CODE=$?; package_rollback_confirmation=; uedt_error rollback "$UEDT_EXIT_CODE" - '입력이 끝났습니다.'; uedt_status "$UEDT_EXIT_CODE"; }; } && :
```

```bash
uedt_package_step rollback && :
```

복구는 현재 revision으로 이전 버전을 다시 승격합니다. 보통 수 초 뒤 `OK stage=rollback log=…`에서 `recommendedRelease`가 이전 릴리스인지 확인하세요. 복구 오류가 나면 revision 변경이나 이전 버전의 보관 여부를 확인하고 운영 책임자에게 인계합니다.

```bash
uedt_package_step verify && :
```

`OK stage=verify log=…`의 overview에서 이전 버전이 권장판인지 확인합니다. 등록 PC의 목록을 새로 읽어 같은 이전 버전이 보이는지 확인하세요. 이 작업은 서버 권장판을 바꿉니다. 이미 설치된 PC는 운영 책임자의 안내에 따라 확인합니다.
