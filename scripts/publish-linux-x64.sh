#!/usr/bin/env bash
set -euo pipefail

CONFIGURATION="${1:-Release}"
OUTPUT_DIR="${2:-publish/linux-x64}"
PACKAGE="${3:-}"
if [[ $# -gt 3 || -n "$PACKAGE" && "$PACKAGE" != --portable-archive ]]; then
  printf 'Usage: %s [configuration] [output-directory] [--portable-archive]\n' "$0" >&2
  exit 2
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
cd "$REPO_ROOT"
PROJECT="$REPO_ROOT/src/UeDtLauncher/UeDtLauncher.csproj"
OUTPUT="$REPO_ROOT/$OUTPUT_DIR"

echo "Publishing UE-DT-LAUNCHER for Linux x64..."
echo "Project: $PROJECT"
echo "Output : $OUTPUT"

dotnet publish "$PROJECT" \
  -c "$CONFIGURATION" \
  -r linux-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -o "$OUTPUT"

chmod +x "$OUTPUT/UeDtLauncher"

if [[ "$PACKAGE" == --portable-archive ]]; then
  ARCHIVE="${OUTPUT%/}.tar.gz"
  TEMP="$(mktemp "$(dirname "$ARCHIVE")/.uedt-portable-XXXXXX")"
  trap 'rm -f -- "$TEMP" "$TEMP.sha256"' EXIT
  tar --format=ustar -C "$OUTPUT" -czf "$TEMP" UeDtLauncher
  HASH="$(sha256sum "$TEMP" | cut -d' ' -f1)"
  printf '%s  %s\n' "$HASH" "$(basename "$ARCHIVE")" > "$TEMP.sha256"
  mv -fT -- "$TEMP" "$ARCHIVE"
  mv -fT -- "$TEMP.sha256" "$ARCHIVE.sha256"
  printf 'Portable archive: %s\nSHA-256: %s\n' "$ARCHIVE" "$ARCHIVE.sha256"
fi

echo ""
echo "Done. Run:"
printf '  sh %q %q\n' "$SCRIPT_DIR/run-linux-portable.sh" "$OUTPUT/UeDtLauncher"
