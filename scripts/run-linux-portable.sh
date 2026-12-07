#!/bin/sh
set -eu

if [ "$#" -eq 0 ]; then
    printf '사용법: sh %s <런처 경로> [런처 인수...]\n' "$0" >&2
    exit 2
fi

script=$(readlink -f -- "$0")
# Set up TMPDIR before the .NET host can create a diagnostic FIFO.
exec python3 "$(dirname -- "$script")/install-linux-portable.py" --run "$@"
