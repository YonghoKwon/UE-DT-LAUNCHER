"""Bounded, redacted diagnostics for interactive operators (Python 3.6+)."""

import argparse
import codecs
from collections import deque
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import traceback
import unicodedata


# Match the sensitive fields in DiagnosticRedactor and the backup tools'
# passphrase/signing-key vocabulary. Drop the rest of an assignment line:
# child processes may print malformed JSON or unquoted values containing spaces.
SENSITIVE = re.compile(
    r"""(?i)\b(?:[\w.-]*(?:password|passwd|passphrase|passcode|token|private[-_ ]?key|signing[-_ ]?key)(?:[-_]?pem)?"""
    r"""|authorization|signature(?:-input)?|(?:x-ue-dt-)?challenge|암호|비밀번호)\b["']?[ \t]*[:=]"""
)
SECRET_OPTION = re.compile(
    r"(?i)--[\w-]*(?:password|passwd|passphrase|passcode|token|authorization|private-key|signing-key)\b"
    r"|(?<!\S)-pass(?:in|out)\b"
)
PEM_START = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----", re.I)
PEM_END = re.compile(r"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----", re.I)
PRIVATE_JSON = re.compile(r"""(?i)["'](?:private[-_]?key(?:pem)?|signing[-_]?key)["']\s*:""")
ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
JSON_KEY_ESCAPE = re.compile(r"\\u00([2-7][a-fA-F0-9])")
UNKNOWN = "표시할 세부 원인이 없습니다."


def readable(line):
    return "".join(" " if char == "\t" else char if not unicodedata.category(char).startswith("C")
                   else "\\u{:04x}".format(ord(char)) for char in line)


class OutputRedactor:
    def __init__(self):
        self.private = False
        self.continuation = False
        self.opaque = False

    def line(self, raw):
        line = ANSI.sub("", raw.rstrip("\r\n"))
        # Malformed/partially written JSON logs can still escape field names.
        line = JSON_KEY_ESCAPE.sub(lambda match: chr(int(match[1], 16)), line)
        if self.opaque:
            return None
        if self.private:
            if PEM_END.search(line):
                self.private = False
            return None
        if PEM_START.search(line):
            self.private = not PEM_END.search(line)
            return "<redacted-private-key>"
        if self.continuation == "next" or (self.continuation and line[:1].isspace()):
            self.continuation = True
            return None
        self.continuation = False
        # Structured private-key values can span multiple lines. Suppress the
        # remaining details instead of guessing where an incomplete value ends.
        if PRIVATE_JSON.search(line):
            self.opaque = True
            return "<redacted-private-key>"
        match = SENSITIVE.search(line) or SECRET_OPTION.search(line)
        if match:
            self.continuation = True if line[match.end():].strip() else "next"
            line = line[:match.start()] + "<redacted>"
        line = re.sub(r"(?i)\bbearer[ \t]+\S+", "Bearer <redacted>", line)
        line = re.sub(r"(?i)((?:https?|wss?|ftp)://)[^/@\s]+@", r"\1<redacted>@", line)
        return line


def redacted(lines):
    output = OutputRedactor()
    in_traceback = False
    frame = None
    for raw in lines:
        line = output.line(raw)
        if line is None:
            continue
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


def masked_text(text):
    output = OutputRedactor()
    pieces = []
    for raw in text.splitlines(keepends=True):
        line = output.line(raw)
        if line is not None:
            pieces.append(line + raw[len(raw.rstrip("\r\n")):])
    return "".join(pieces)


def filter_output(source, log, visible=None, prompt_only=False):
    """Keep ordinary line endings and the launcher's non-newline confirmation prompt."""
    output = OutputRedactor()
    decode = codecs.getincrementaldecoder("utf-8")(errors="replace")
    pending = ""
    context = deque(maxlen=15)
    prompt = "계속 설치하려면 y를 입력하세요 [y/N] "
    while True:
        chunk = source.read1(8192)
        pending += decode.decode(chunk, final=not chunk)
        while "\n" in pending:
            raw, pending = pending.split("\n", 1)
            line = output.line(raw)
            if line is not None:
                encoded = (line + ("\r\n" if raw.endswith("\r") else "\n")).encode("utf-8")
                log.write(encoded)
                if visible is not None:
                    if prompt_only:
                        context.append(encoded)
                    else:
                        visible.write(encoded)
                        visible.flush()
        if pending == prompt and visible is not None and not (output.private or output.opaque or output.continuation):
            encoded = pending.encode("utf-8")
            log.write(encoded)
            for previous in context:
                visible.write(previous)
            context.clear()
            visible.write(encoded)
            visible.flush()
            pending = ""
        if not chunk:
            if pending:
                line = output.line(pending)
                if line is not None:
                    encoded = line.encode("utf-8")
                    log.write(encoded)
                    if visible is not None and not prompt_only:
                        visible.write(encoded)
                        visible.flush()
            return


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
    text = "\n".join(lines) + "\n"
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


def report(stage, rc, log=None, reason=None, error=None, detail_log=None, offset=0):
    evidence = []
    if error is not None:
        evidence = list(redacted(exception_lines(error)))
    details = deque(maxlen=10)
    source = detail_log or log
    if source and source != "-":
        try:
            with open(source, encoding="utf-8", errors="replace") as stream:
                stream.seek(offset)
                for line in redacted(stream):
                    if not re.fullmatch(r"(?:[\w-]+ rc=|exit )-?\d+", line) and not line.startswith(
                            ("===== ", "단계: ", "로그: ")):
                        details.append(short(line))
        except OSError:
            pass
    if evidence:
        details.extend(map(short, evidence))
    if reason:
        cause = next(redacted(reason.splitlines()), UNKNOWN)
    else:
        cause = evidence[0] if evidence else (details[-1] if details else UNKNOWN)
    if not log or log == "-" or not os.path.isfile(log):
        log = failure_log([stage, cause, *details])
    write_utf8([
        "===== 오류 (이 부분을 복사해서 전달) =====",
        "단계: {}   종료 코드: {}".format(stage, rc),
        "원인: " + short(cause),
        *(line for line in details if line != short(cause)),
        "로그: " + (readable(os.path.abspath(log)) if log else "기록할 수 없습니다."),
        "===== 끝 =====",
    ])
    return rc


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(report("arguments", 2, reason=message))


if __name__ == "__main__":
    if sys.argv[1] == "--filter":
        with os.fdopen(3, "rb") as source, open(sys.argv[2], "ab", buffering=0) as log:
            filter_output(source, log, sys.stdout.buffer if sys.argv[3] == "live" else None)
    else:
        sys.stderr = sys.stdout
        report(sys.argv[1], int(sys.argv[2]), *sys.argv[3:])
