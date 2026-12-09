#!/bin/sh
set -eu

script=$(readlink -f -- "$0")
# Set up TMPDIR before the .NET host can create a diagnostic FIFO.
exec bash -c '
    here=$1
    shift
    _uedt_error_python=$here/operator_error.py
    source "$here/operator-error.sh"
    if [[ $# == 0 ]]; then
        uedt_error run 2 - "사용법: sh run-linux-portable.sh <런처 경로> [런처 인수...]"
        exit 2
    fi
    uedt_run run python3 -B "$here/install-linux-portable.py" --run "$@"
' uedt-run "$(dirname -- "$script")" "$@"
