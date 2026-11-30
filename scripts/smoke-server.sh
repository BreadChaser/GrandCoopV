#!/usr/bin/env bash
set -euo pipefail

# Headless smoke & legacy-migration test using the real RageCoop.Server binary
# against the packaged release zip in dist/.
#
# Usage:
#   bash scripts/smoke-server.sh /path/to/RageCoop.Server [path/to/GrandCoopV-*.zip]

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SERVER_BIN="${1:?Usage: smoke-server.sh <path-to-RageCoop.Server> [zip-path]}"
PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
PROPS_PROTO="$(sed -n 's:.*<GrandCoopProtocolVersion>\(.*\)</GrandCoopProtocolVersion>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
PROPS_SUFFIX="$(sed -n 's:.*<GrandCoopDllSuffix>\(.*\)</GrandCoopDllSuffix>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
ZIP_PATH="${2:-$ROOT_DIR/dist/GrandCoopV-${PROPS_SUFFIX}.zip}"

if [ ! -x "$SERVER_BIN" ]; then
  echo "FAIL: RageCoop.Server binary not executable: $SERVER_BIN"
  exit 1
fi
if [ ! -f "$ZIP_PATH" ]; then
  echo "FAIL: packaged release zip not found: $ZIP_PATH"
  exit 1
fi

SMOKE_DIR="$(mktemp -d /tmp/grandcoopv-smoke-XXXXXX)"
cleanup() {
  rm -rf "$SMOKE_DIR"
}
trap cleanup EXIT

cp "$SERVER_BIN" "$SMOKE_DIR/RageCoop.Server"
chmod +x "$SMOKE_DIR/RageCoop.Server"

# Extract the actual packaged release zip cleanly
python3 -m zipfile -e "$ZIP_PATH" "$SMOKE_DIR"
sed 's/<Port>4499<\/Port>/<Port>44999<\/Port>/' "$SMOKE_DIR/server-template/Settings.xml" > "$SMOKE_DIR/Settings.xml"

# Seed a synthetic legacy StoryCoopSync folder (config + BOM-prefixed profile with legacy ;wp= suffix)
mkdir -p "$SMOKE_DIR/Resources/Server/StoryCoopSync/profiles"
cat > "$SMOKE_DIR/Resources/Server/StoryCoopSync/StoryCoopConfig.json" <<'EOF'
{
  "HostUsername": "SyntheticHost",
  "PreferLocalhostHost": true,
  "AutoAssignFirstHost": true,
  "AllowLiveHostSwap": true,
  "AutoHotReloadClient": false,
  "EnableDebugSnapshots": false,
  "DebugTelemetry": false
}
EOF
printf '\xef\xbb\xbf{"Username":"Player_Alpha","Profile":"v=1;en=1;g=0;fa=4;wp=WEAPON_PISTOL:100"}\n' \
  > "$SMOKE_DIR/Resources/Server/StoryCoopSync/profiles/player_alpha.json"

echo "==> Booting real RageCoop.Server headless against $(basename "$ZIP_PATH")..."
(
  cd "$SMOKE_DIR"
  ./RageCoop.Server </dev/null > "$SMOKE_DIR/server.log" 2>&1 &
  SRV_PID=$!
  for _ in $(seq 1 30); do
    if grep -q "Listening for clients" "$SMOKE_DIR/server.log" 2>/dev/null; then
      break
    fi
    if ! kill -0 "$SRV_PID" 2>/dev/null; then
      break
    fi
    sleep 0.5
  done
  kill "$SRV_PID" 2>/dev/null || true
  wait "$SRV_PID" 2>/dev/null || true
)

cat "$SMOKE_DIR/server.log"

grep -q "Packing client-side resource: Resources/Client/GrandCoopV" "$SMOKE_DIR/server.log"
grep -q "Loaded 2 script(s) in GrandCoopV.dll" "$SMOKE_DIR/server.log"
grep -q "Migrated legacy config" "$SMOKE_DIR/server.log"
grep -q "Migrated 1 legacy profile(s)" "$SMOKE_DIR/server.log"
grep -q "Server v${PROPS_VER} (proto ${PROPS_PROTO}) active" "$SMOKE_DIR/server.log"
grep -q "Resources/Server/data/GrandCoopV" "$SMOKE_DIR/server.log"
test -f "$SMOKE_DIR/Resources/Server/data/GrandCoopV/StoryCoopConfig.json"
grep -q '"HostUsername": "SyntheticHost"' "$SMOKE_DIR/Resources/Server/data/GrandCoopV/StoryCoopConfig.json"
MIGRATED_PROFILE="$(find "$SMOKE_DIR/Resources/Server/data/GrandCoopV/profiles" -maxdepth 1 -name 'player_alpha_*.json' | head -n 1)"
test -n "$MIGRATED_PROFILE"
grep -q '"Username":"Player_Alpha"' "$MIGRATED_PROFILE"

echo "HEADLESS RAGECOOP.SERVER SMOKE & MIGRATION TEST PASSED (v${PROPS_VER}, proto ${PROPS_PROTO})!"
