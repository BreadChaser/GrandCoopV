#!/usr/bin/env bash
set -euo pipefail

# Runs real Lidgren UDP wire-peer integration tests against the packaged Grand Coop V
# zip running inside a real headless RageCoop.Server instance.
# Verifies: 3-player role election, WALLET_SYNC, concurrent 3-player low-balance race,
# wrong-protocol client isolation across BOTH session & character-profile routers
# (including zero profile files written to disk), live Host swaps, and Host disconnect failover.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SERVER_BIN="${1:?Usage: wire-test-server.sh <path-to-RageCoop.Server> [server-refs-dir] [zip-path]}"
SERVER_REFS_DIR="${2:-$ROOT_DIR/.ci-refs/server}"
PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
PROPS_PROTO="$(sed -n 's:.*<GrandCoopProtocolVersion>\(.*\)</GrandCoopProtocolVersion>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
PROPS_SUFFIX="$(sed -n 's:.*<GrandCoopDllSuffix>\(.*\)</GrandCoopDllSuffix>.*:\1:p' "$ROOT_DIR/Version.props" | head -n 1)"
ZIP_PATH="${3:-$ROOT_DIR/dist/GrandCoopV-${PROPS_SUFFIX}.zip}"
PORT="${WIRE_TEST_PORT:-44998}"

if [ ! -x "$SERVER_BIN" ]; then
  echo "FAIL: RageCoop.Server binary not executable: $SERVER_BIN" >&2
  exit 1
fi
if [ ! -f "$ZIP_PATH" ]; then
  echo "FAIL: Packaged zip not found: $ZIP_PATH" >&2
  exit 1
fi

TMP_DIR="$(mktemp -d /tmp/grandcoopv-wire-XXXXXX)"
SRV_PID=""
cleanup() {
  if [ -n "$SRV_PID" ]; then
    kill "$SRV_PID" 2>/dev/null || true
    wait "$SRV_PID" 2>/dev/null || true
  fi
  rm -rf "$TMP_DIR"
}
trap cleanup EXIT

cp "$SERVER_BIN" "$TMP_DIR/RageCoop.Server"
chmod +x "$TMP_DIR/RageCoop.Server"

python3 - "$ZIP_PATH" "$TMP_DIR" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as zf:
    zf.extractall(sys.argv[2])
PY

sed -e "s:<Port>[0-9]*</Port>:<Port>${PORT}</Port>:" \
    -e "s:<LogLevel>[0-9]*</LogLevel>:<LogLevel>2</LogLevel>:" \
    -e "s:<AnnounceSelf>.*</AnnounceSelf>:<AnnounceSelf>false</AnnounceSelf>:" \
    "$TMP_DIR/server-template/Settings.xml" > "$TMP_DIR/Settings.xml"

echo "==> Building GrandCoopV.WireTest..."
if command -v dotnet >/dev/null 2>&1; then
  dotnet build "$ROOT_DIR/tools/wire-peers/GrandCoopV.WireTest.csproj" -c Release -p:ServerRefsDir="$SERVER_REFS_DIR" -v minimal
else
  mkdir -p /tmp/grandcoopv-nuget
  docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e NUGET_PACKAGES=/nuget-cache \
    -v /tmp/grandcoopv-nuget:/nuget-cache \
    -v "$ROOT_DIR:/repo" \
    -v "$SERVER_REFS_DIR:/refs:ro" \
    -w /repo mcr.microsoft.com/dotnet/sdk:6.0 \
    dotnet build tools/wire-peers/GrandCoopV.WireTest.csproj -c Release -p:ServerRefsDir=/refs -v minimal
fi

echo "==> Booting real RageCoop.Server on 127.0.0.1:${PORT}..."
LOG_FILE="$TMP_DIR/server.log"
(
  cd "$TMP_DIR"
  exec ./RageCoop.Server < /dev/null > "$LOG_FILE" 2>&1
) &
SRV_PID=$!

READY=0
for _ in $(seq 1 40); do
  if [ -f "$LOG_FILE" ] && grep -q "Listening for clients" "$LOG_FILE"; then
    READY=1
    break
  fi
  if ! kill -0 "$SRV_PID" 2>/dev/null; then
    break
  fi
  sleep 0.5
done

if [ "$READY" -ne 1 ]; then
  echo "FAIL: RageCoop.Server did not become ready on port ${PORT}:" >&2
  cat "$LOG_FILE" >&2 || true
  exit 1
fi

echo "==> Running multi-peer wire suite..."
WIRE_STATUS=0
if command -v dotnet >/dev/null 2>&1; then
  dotnet "$ROOT_DIR/tools/wire-peers/bin/Release/net6.0/GrandCoopV.WireTest.dll" suite 127.0.0.1 "$PORT" || WIRE_STATUS=$?
else
  docker run --rm --network host --user "$(id -u):$(id -g)" \
    -v "$ROOT_DIR/tools/wire-peers/bin/Release/net6.0:/app:ro" \
    -w /app mcr.microsoft.com/dotnet/runtime:6.0 \
    dotnet GrandCoopV.WireTest.dll suite 127.0.0.1 "$PORT" || WIRE_STATUS=$?
fi

kill "$SRV_PID" 2>/dev/null || true
wait "$SRV_PID" 2>/dev/null || true
SRV_PID=""

if [ "$WIRE_STATUS" -ne 0 ]; then
  echo "FAIL: Wire suite failed with exit code $WIRE_STATUS. Server log:" >&2
  cat "$LOG_FILE" >&2
  exit "$WIRE_STATUS"
fi

# Assert on-disk profile isolation: WirePartnerA saved a profile, WireOldProto did NOT!
PROFILES_DIR="$TMP_DIR/Resources/Server/data/GrandCoopV/profiles"
if ls "$PROFILES_DIR"/wireoldproto_*.json >/dev/null 2>&1; then
  echo "FAIL: Rejected wrong-protocol peer wrote a profile file to disk!" >&2
  ls -la "$PROFILES_DIR" >&2
  exit 1
fi
if ! ls "$PROFILES_DIR"/wirepartnera_*.json >/dev/null 2>&1; then
  echo "FAIL: Accepted peer profile was not saved to $PROFILES_DIR!" >&2
  ls -la "$PROFILES_DIR" >&2
  exit 1
fi

# Assert real server logged rejection and real Host disconnect failover
grep -q "Rejected mismatched client 'WireOldProto'" "$LOG_FILE"
grep -q "Ignored profile save from unaccepted peer 'WireOldProto'" "$LOG_FILE"
grep -q "disconnected." "$LOG_FILE"
grep -q "Host changed ->" "$LOG_FILE"

echo "REAL-SERVER MULTI-PEER WIRE INTEGRATION TEST PASSED (v${PROPS_VER}, proto ${PROPS_PROTO})!"
