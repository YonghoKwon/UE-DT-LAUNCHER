#!/bin/sh
set -eu

if [ "$#" -eq 0 ]; then
    printf '사용법: sh %s <런처 경로> [런처 인수...]\n' "$0" >&2
    exit 2
fi

launcher=$1
shift
# The .NET host can create its diagnostic FIFO before the launcher starts.
# Use the system temporary directory outside launcher-versions.
export TMPDIR=/tmp
exec "$launcher" "$@"
