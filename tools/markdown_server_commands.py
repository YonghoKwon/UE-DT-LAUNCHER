"""Check documented uedt-server invocations without dispatching operations."""

from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
from pathlib import PurePosixPath
import re
import runpy
import sys
from types import ModuleType, SimpleNamespace
from unittest.mock import patch

from markdown_shell_blocks import (
    BASH_LIST_OPERATOR, FENCE, bash_command_lines, bash_first_command, bash_tokens,
)


INLINE_CODE = re.compile(r"(?<!`)(`+)(?!`)([^\n]+?)\1(?!`)")
PLACEHOLDER = re.compile(r"(?:(--[\w-]+)([ =]))?<[^<>\n]+>")
OPTION_EXAMPLES = {"--code": "0123456789abcdef", "--sha256": "0123456789abcdef",
                   "--version": "1.2.3", "--keep": "20"}


def _shell_lines(lines):
    """Join continued lines after omitting here-document data."""
    pending = ""
    for number, line in bash_command_lines(lines):
        if not pending:
            first_line = number
        if line.endswith("\\"):
            pending += line[:-1]
        else:
            yield first_line, pending + line
            pending = ""
    if pending:
        yield first_line, pending


def _commands(line):
    def example(match):
        option, separator = match.group(1, 2)
        return (option or "") + (separator or "") + OPTION_EXAMPLES.get(option, "example")

    segment = []
    for token in [*bash_tokens(PLACEHOLDER.sub(example, line)), None]:
        if token is None or (token.lastgroup == "operator" and token[0] in BASH_LIST_OPERATOR):
            words, _ = bash_first_command(segment)
            if words and PurePosixPath(words[0]).name == "uedt-server":
                yield words[1:]
            segment = []
        else:
            segment.append(token)


def server_command_examples(body):
    fence = language = None
    lines = []
    for number, line in enumerate(body.splitlines(), 1):
        marker = FENCE.match(line)
        if fence:
            if marker and not marker["info"] and marker["mark"].startswith(fence):
                if language in {"bash", "sh", "shell", "zsh", "text", ""}:
                    for start, command in _shell_lines(lines):
                        for args in _commands(command):
                            yield start, args
                fence = None
                lines.clear()
            else:
                lines.append((number, line))
        elif marker:
            fence, language = marker["mark"], marker["info"].lower()
        else:
            for snippet in INLINE_CODE.finditer(line):
                for args in _commands(snippet[2]):
                    if args:  # A bare inline executable name is a reference, not an invocation.
                        yield number, args


def load_server_parser(script):
    # These POSIX modules are only used by handlers. Stubs let Windows CI load
    # the same parser. The test never calls any operator handler.
    posix_modules = {} if sys.platform != "win32" else {name: ModuleType(name) for name in ("fcntl", "pwd")}
    with patch.dict(sys.modules, posix_modules):
        entry = runpy.run_path(str(script))["main"]
    namespace = entry.__globals__
    namespace["COMMANDS"] = {
        key: command._replace(handler=lambda _args: 0) for key, command in namespace["COMMANDS"].items()
    }
    namespace["os"] = SimpleNamespace(umask=lambda _mode: None)

    def check(args):
        stderr = StringIO()
        with redirect_stdout(StringIO()), redirect_stderr(stderr):
            status = entry(args)
        return status, stderr.getvalue().strip()

    return check
