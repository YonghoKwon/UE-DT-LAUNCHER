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
