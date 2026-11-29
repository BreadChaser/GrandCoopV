#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GTAV_DIR="${GTAV_DIR:-$HOME/.steam/steam/steamapps/common/Grand Theft Auto V}"
SERVER_REFS_DIR="${SERVER_REFS_DIR:-$ROOT_DIR/refs/server}"
LEMONUI_DLL="${LEMONUI_DLL:-$ROOT_DIR/refs/LemonUI.SHVDN3.dll}"
PROTON_WINE="${PROTON_WINE:-$HOME/.steam/steam/steamapps/common/Proton - Experimental/files/bin/wine}"
PROTON_PREFIX="${PROTON_PREFIX:-$HOME/.steam/steam/steamapps/compatdata/271590/pfx}"
CLIENT_VER="${CLIENT_VER:-v1_0_3}"

OUT_SRV="$ROOT_DIR/dist/Resources/Server/GrandCoopV"
OUT_CLI="$ROOT_DIR/dist/Resources/Client/GrandCoopV"
rm -rf "$ROOT_DIR/dist"
mkdir -p "$OUT_SRV" "$OUT_CLI"

echo "==> Building GrandCoopV.Server (.NET 6.0)..."
docker run --rm \
  -v "$ROOT_DIR:/repo" \
  -v "$SERVER_REFS_DIR:/refs:ro" \
  -w /repo/src/GrandCoopV.Server \
  mcr.microsoft.com/dotnet/sdk:6.0 \
  dotnet build -c Release -p:RageCoopServerRefsDir=/refs -o /repo/dist/Resources/Server/GrandCoopV

echo "==> Building GrandCoopV.Client (.NET Framework 4.8 + LemonUI)..."
WINEPREFIX="$PROTON_PREFIX" "$PROTON_WINE" \
  "C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe" \
  /target:library /optimize+ /nologo \
  /out:"Z:${OUT_CLI//\//\\}\\GrandCoopV_Client_${CLIENT_VER}.dll" \
  /r:"C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\netstandard.dll" \
  /r:"C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\System.Drawing.dll" \
  /r:"C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\System.Windows.Forms.dll" \
  /r:"Z:${GTAV_DIR//\//\\}\\ScriptHookVDotNet3.dll" \
  /r:"Z:${GTAV_DIR//\//\\}\\scripts\\RageCoop\\RageCoop.Client.dll" \
  /r:"Z:${GTAV_DIR//\//\\}\\scripts\\RageCoop\\RageCoop.Core.dll" \
  /r:"Z:${LEMONUI_DLL//\//\\}" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\StoryCoopSyncClient.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\CoopMenu.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\WorldStateSync.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\StoryIplList.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\OutfitSync.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\CutsceneNames.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\DoorSync.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\CoopPartner.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\CharacterCreator.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\SyncStabilizer.cs" \
  "Z:${ROOT_DIR//\//\\}\\src\\GrandCoopV.Client\\HotReload.cs"

echo "==> Bundling setup tools and server-template..."
cp -r "$ROOT_DIR/tools" "$ROOT_DIR/dist/tools"
cp -r "$ROOT_DIR/server-template" "$ROOT_DIR/dist/server-template"

echo "==> Packaging dist/GrandCoopV-${CLIENT_VER}.zip..."
(cd "$ROOT_DIR/dist" && python3 -m zipfile -c "GrandCoopV-${CLIENT_VER}.zip" Resources tools server-template)
ls -lh "$OUT_SRV" "$OUT_CLI" "$ROOT_DIR/dist/GrandCoopV-${CLIENT_VER}.zip"
