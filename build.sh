#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GTAV_DIR="${GTAV_DIR:-$HOME/.steam/steam/steamapps/common/Grand Theft Auto V}"
SERVER_REFS_DIR="${SERVER_REFS_DIR:-$ROOT_DIR/refs/server}"
LEMONUI_DLL="${LEMONUI_DLL:-$ROOT_DIR/refs/LemonUI.SHVDN3.dll}"

PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
PROPS_SUFFIX="$(sed -n 's:.*<GrandCoopDllSuffix>\(.*\)</GrandCoopDllSuffix>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
CLIENT_VER="${CLIENT_VER:-$PROPS_SUFFIX}"
DEVTOOLS_ARGS=()
DOCKER_NOTE_FLAGS=()
if [ "${GRANDCOOP_DEVTOOLS:-0}" = "1" ]; then
  DEVTOOLS_ARGS+=("-p:DefineConstants=GRANDCOOP_DEVTOOLS")
  if [ -n "${HOTRELOAD_NOTE:-}" ]; then
    DOCKER_NOTE_FLAGS+=(-e "HOTRELOAD_NOTE=${HOTRELOAD_NOTE}")
  fi
fi

mkdir -p /tmp/grandcoopv-nuget
DOCKER_USER_FLAGS=(--user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e NUGET_PACKAGES=/nuget-cache -v /tmp/grandcoopv-nuget:/nuget-cache)

OUT_SRV="$ROOT_DIR/dist/Resources/Server/GrandCoopV"
OUT_CLI="$ROOT_DIR/dist/Resources/Client/GrandCoopV"
rm -rf "$ROOT_DIR/dist"
mkdir -p "$OUT_SRV" "$OUT_CLI"

echo "==> Running check gate & unit tests (v${PROPS_VER})..."
bash "$ROOT_DIR/scripts/check.sh"

echo "==> Building GrandCoopV.Server (.NET 6.0)..."
if command -v dotnet >/dev/null 2>&1; then
  dotnet build "$ROOT_DIR/src/GrandCoopV.Server/GrandCoopV.Server.csproj" -c Release \
    -p:RageCoopServerRefsDir="$SERVER_REFS_DIR" -p:DebugType=none -p:DebugSymbols=false -o "$OUT_SRV"
else
  docker run --rm "${DOCKER_USER_FLAGS[@]}" "${DOCKER_NOTE_FLAGS[@]}" \
    -v "$ROOT_DIR:/repo" \
    -v "$SERVER_REFS_DIR:/refs:ro" \
    -w /repo/src/GrandCoopV.Server \
    mcr.microsoft.com/dotnet/sdk:6.0 \
    dotnet build -c Release -p:RageCoopServerRefsDir=/refs -p:DebugType=none -p:DebugSymbols=false -o /repo/dist/Resources/Server/GrandCoopV
fi

# Keep only the clean runtime assemblies in the server resource folder
find "$OUT_SRV" -maxdepth 1 -type f ! -name "GrandCoopV.dll" ! -name "GrandCoopV.Core.dll" ! -name "GrandCoopV.Protocol.dll" -delete

echo "==> Building GrandCoopV.Client (.NET Framework 4.8 via dotnet SDK)..."
LEMON_DIR="$(dirname "$LEMONUI_DLL")"
LEMON_FILE="$(basename "$LEMONUI_DLL")"
if command -v dotnet >/dev/null 2>&1; then
  dotnet build "$ROOT_DIR/src/GrandCoopV.Client/GrandCoopV.Client.csproj" -c Release \
    -p:GtaVDir="$GTAV_DIR" -p:LemonUiDll="$LEMONUI_DLL" -p:DebugType=none -p:DebugSymbols=false "${DEVTOOLS_ARGS[@]}" -o "$OUT_CLI"
else
  docker run --rm "${DOCKER_USER_FLAGS[@]}" "${DOCKER_NOTE_FLAGS[@]}" \
    -v "$ROOT_DIR:/repo" \
    -v "$GTAV_DIR:/gtav:ro" \
    -v "$LEMON_DIR:/lemon:ro" \
    -w /repo/src/GrandCoopV.Client \
    mcr.microsoft.com/dotnet/sdk:6.0 \
    dotnet build -c Release -p:GtaVDir=/gtav -p:LemonUiDll="/lemon/${LEMON_FILE}" -p:DebugType=none -p:DebugSymbols=false "${DEVTOOLS_ARGS[@]}" -o /repo/dist/Resources/Client/GrandCoopV
fi

# Keep only the canonical client DLL in the streamed folder
find "$OUT_CLI" -maxdepth 1 -type f ! -name "GrandCoopV_Client_${CLIENT_VER}.dll" -delete

if [ "${GRANDCOOP_DEVTOOLS:-0}" != "1" ]; then
  if strings "$OUT_CLI/GrandCoopV_Client_${CLIENT_VER}.dll" | grep -E "OnClientHotReloadChunk|BugReportController|WorldTelemetryCollector|PlayTogetherCaptureDevTools" >/dev/null; then
    echo "FAIL: Release client DLL contains dev-only symbol!"
    exit 1
  fi
fi

COMPAT_REFS_DIR="${COMPAT_REFS_DIR:-$ROOT_DIR/.ci-refs}"
if [ -d "$COMPAT_REFS_DIR/compat" ]; then
  bash "$ROOT_DIR/scripts/compat-check.sh" "$OUT_CLI/GrandCoopV_Client_${CLIENT_VER}.dll" "$OUT_SRV/GrandCoopV.dll" "$COMPAT_REFS_DIR"
else
  echo "NOTE: skipping RAGECOOP/SHVDN compatibility check ($COMPAT_REFS_DIR/compat missing; run scripts/fetch-ci-refs.sh)"
fi

echo "==> Bundling setup tools and server-template..."
mkdir -p "$ROOT_DIR/dist/tools"
cp "$ROOT_DIR"/tools/setup-*.sh "$ROOT_DIR"/tools/setup-*.ps1 "$ROOT_DIR"/tools/setup-*.bat "$ROOT_DIR/dist/tools/"
cp -r "$ROOT_DIR/server-template" "$ROOT_DIR/dist/server-template"

echo "==> Packaging deterministic dist/GrandCoopV-${CLIENT_VER}.zip..."
python3 - "$ROOT_DIR/dist" "GrandCoopV-${CLIENT_VER}.zip" <<'PYZIP'
import os, sys, zipfile
dist_dir, zip_name = sys.argv[1], sys.argv[2]
zip_path = os.path.join(dist_dir, zip_name)
entries = []
for top in ("Resources", "tools", "server-template"):
    base = os.path.join(dist_dir, top)
    for root, dirs, files in os.walk(base):
        dirs.sort()
        for fn in sorted(files):
            full = os.path.join(root, fn)
            rel = os.path.relpath(full, dist_dir).replace(os.sep, "/")
            entries.append((rel, full))
entries.sort(key=lambda x: x[0])
with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for rel, full in entries:
        zi = zipfile.ZipInfo(rel, date_time=(2026, 1, 1, 0, 0, 0))
        zi.compress_type = zipfile.ZIP_DEFLATED
        mode = 0o755 if rel.endswith(".sh") else 0o644
        zi.external_attr = (mode & 0xFFFF) << 16
        with open(full, "rb") as fh:
            zf.writestr(zi, fh.read())
PYZIP

echo "==> Verifying zip manifest..."
python3 - "$ROOT_DIR/dist/GrandCoopV-${CLIENT_VER}.zip" "$CLIENT_VER" <<'PYEOF'
import sys, zipfile
zip_path, suffix = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(zip_path, "r") as zf:
    names = sorted(n for n in zf.namelist() if not n.endswith("/"))
bad = [n for n in names if n.endswith(".pdb") or n.endswith(".deps.json")]
if bad:
    print("FAIL: unexpected debug/deps files in zip:", bad)
    sys.exit(1)
expected_dlls = {
    "Resources/Server/GrandCoopV/GrandCoopV.dll",
    "Resources/Server/GrandCoopV/GrandCoopV.Core.dll",
    "Resources/Server/GrandCoopV/GrandCoopV.Protocol.dll",
    f"Resources/Client/GrandCoopV/GrandCoopV_Client_{suffix}.dll",
}
actual_dlls = {n for n in names if n.endswith(".dll")}
if actual_dlls != expected_dlls:
    print("FAIL: zip DLL manifest mismatch.\nExpected:", sorted(expected_dlls), "\nActual:", sorted(actual_dlls))
    sys.exit(1)
if len(names) != 12:
    print(f"FAIL: expected exactly 12 files in release zip, found {len(names)}:", names)
    sys.exit(1)
print(f"Manifest OK ({len(names)} files, 4 DLLs).")
PYEOF

ls -lh "$OUT_SRV" "$OUT_CLI" "$ROOT_DIR/dist/GrandCoopV-${CLIENT_VER}.zip"
