#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GTAV_DIR="${GTAV_DIR:-$HOME/.steam/steam/steamapps/common/Grand Theft Auto V}"
SERVER_REFS_DIR="${SERVER_REFS_DIR:-$ROOT_DIR/refs/server}"
LEMONUI_DLL="${LEMONUI_DLL:-$ROOT_DIR/refs/LemonUI.SHVDN3.dll}"

PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
PROPS_SUFFIX="$(sed -n 's:.*<GrandCoopDllSuffix>\(.*\)</GrandCoopDllSuffix>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
CLIENT_VER="${CLIENT_VER:-$PROPS_SUFFIX}"
DEVTOOLS_PROP=""
if [ "${GRANDCOOP_DEVTOOLS:-0}" = "1" ]; then
  DEVTOOLS_PROP="-p:DefineConstants=GRANDCOOP_DEVTOOLS"
fi

OUT_SRV="$ROOT_DIR/dist/Resources/Server/GrandCoopV"
OUT_CLI="$ROOT_DIR/dist/Resources/Client/GrandCoopV"
rm -rf "$ROOT_DIR/dist"
mkdir -p "$OUT_SRV" "$OUT_CLI"

echo "==> Running check gate & unit tests (v${PROPS_VER})..."
bash "$ROOT_DIR/scripts/check.sh"

echo "==> Building GrandCoopV.Server (.NET 6.0)..."
docker run --rm \
  -v "$ROOT_DIR:/repo" \
  -v "$SERVER_REFS_DIR:/refs:ro" \
  -w /repo/src/GrandCoopV.Server \
  mcr.microsoft.com/dotnet/sdk:6.0 \
  dotnet build -c Release -p:RageCoopServerRefsDir=/refs -o /repo/dist/Resources/Server/GrandCoopV

echo "==> Building GrandCoopV.Client (.NET Framework 4.8 via dotnet SDK)..."
LEMON_DIR="$(dirname "$LEMONUI_DLL")"
LEMON_FILE="$(basename "$LEMONUI_DLL")"
docker run --rm \
  -v "$ROOT_DIR:/repo" \
  -v "$GTAV_DIR:/gtav:ro" \
  -v "$LEMON_DIR:/lemon:ro" \
  -w /repo/src/GrandCoopV.Client \
  mcr.microsoft.com/dotnet/sdk:6.0 \
  dotnet build -c Release -p:GtaVDir=/gtav -p:LemonUiDll="/lemon/${LEMON_FILE}" $DEVTOOLS_PROP -o /repo/dist/Resources/Client/GrandCoopV

# Keep only the canonical client DLL in the streamed folder
find "$OUT_CLI" -maxdepth 1 -type f ! -name "GrandCoopV_Client_${CLIENT_VER}.dll" -delete

echo "==> Bundling setup tools and server-template..."
cp -r "$ROOT_DIR/tools" "$ROOT_DIR/dist/tools"
cp -r "$ROOT_DIR/server-template" "$ROOT_DIR/dist/server-template"

echo "==> Packaging dist/GrandCoopV-${CLIENT_VER}.zip..."
(cd "$ROOT_DIR/dist" && python3 -m zipfile -c "GrandCoopV-${CLIENT_VER}.zip" Resources tools server-template)
ls -lh "$OUT_SRV" "$OUT_CLI" "$ROOT_DIR/dist/GrandCoopV-${CLIENT_VER}.zip"
