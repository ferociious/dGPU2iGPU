#!/usr/bin/env bash
# Builds the self-contained single-file Windows exe and zips it into publish/.
# Usage: packaging/build-release.sh [version]   (default version: from the csproj)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

if [[ -x "$HOME/.dotnet/dotnet" ]]; then
    DOTNET="$HOME/.dotnet/dotnet"
elif command -v dotnet >/dev/null 2>&1; then
    DOTNET="$(command -v dotnet)"
else
    echo "error: dotnet SDK not found (looked in ~/.dotnet/dotnet and PATH)" >&2
    exit 1
fi

VERSION="${1:-}"
if [[ -z "$VERSION" ]]; then
    VERSION="$(grep -o '<Version>[^<]*</Version>' src/dGPU2iGPU.App/dGPU2iGPU.App.csproj | head -1 | sed 's/<[^>]*>//g')"
    VERSION="${VERSION:-0.1.0}"
fi

OUT_DIR="publish/win-x64"
ZIP_FILE="publish/dgpu2igpu-${VERSION}-win-x64.zip"

echo "Publishing win-x64 (version ${VERSION}) with ${DOTNET}..."
"$DOTNET" publish src/dGPU2iGPU.App/dGPU2iGPU.App.csproj \
    -c Release -r win-x64 --self-contained true \
    --p:PublishSingleFile=true -o "$OUT_DIR"

echo "Creating ${ZIP_FILE}..."
if command -v zip >/dev/null 2>&1; then
    (cd "$OUT_DIR" && rm -f "../dgpu2igpu-${VERSION}-win-x64.zip" && zip -q "../dgpu2igpu-${VERSION}-win-x64.zip" dGPU2iGPU.exe)
elif command -v python3 >/dev/null 2>&1; then
    python3 -c "import zipfile,sys; z=zipfile.ZipFile(sys.argv[1],'w',zipfile.ZIP_DEFLATED); z.write(sys.argv[2],'dGPU2iGPU.exe'); z.close()" "$ZIP_FILE" "$OUT_DIR/dGPU2iGPU.exe"
else
    echo "warning: neither zip nor python3 found; exe is ready in ${OUT_DIR}/" >&2
    exit 0
fi

echo "Done: ${ZIP_FILE}"
