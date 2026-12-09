"""Embed verified operator error helpers where a sibling file is unavailable."""

from pathlib import Path


SCRIPTS = Path(__file__).resolve().parents[1] / "scripts"
BASH_SOURCE_LINE = 'source "$(dirname -- "${BASH_SOURCE[0]}")/../../../../scripts/operator-error.sh"'


def bash_helpers():
    python = (SCRIPTS / "operator_error.py").read_text(encoding="utf-8").rstrip()
    shell = (SCRIPTS / "operator-error.sh").read_text(encoding="utf-8").rstrip()
    invoke = '    PYTHONIOENCODING=utf-8 python3 -I -B '
    return shell.replace(invoke + '"$_uedt_error_python" "$@" 3<&0',
                         invoke + '- "$@" 3<&0 <<\'UEDT_OPERATOR_ERROR\'\n' +
                         python + "\nUEDT_OPERATOR_ERROR")


def python_helper_library():
    return (SCRIPTS / "operator_error.py").read_text(encoding="utf-8").split('\nif __name__ == "__main__":', 1)[0]


def powershell_helper():
    return "$writeUedtError = {\n" + (SCRIPTS / "operator-error.ps1").read_text(encoding="utf-8") + "}"


def guarded_bash(block):
    # Parse the whole paste before any command can read from the terminal.
    return "\n".join(("{", bash_helpers(), "UEDT_EXIT_CODE=0", block + " || UEDT_EXIT_CODE=$?",
                      'uedt_status "$UEDT_EXIT_CODE"', "} && :"))
