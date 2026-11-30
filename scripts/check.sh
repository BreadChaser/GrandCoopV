#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

echo "==> Checking version consistency..."
PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' Version.props | head -n 1)"
PROPS_SUFFIX="$(sed -n 's:.*<GrandCoopDllSuffix>\(.*\)</GrandCoopDllSuffix>.*:\1:p' Version.props | head -n 1)"
PROPS_PROTO="$(sed -n 's:.*<GrandCoopProtocolVersion>\(.*\)</GrandCoopProtocolVersion>.*:\1:p' Version.props | head -n 1)"

grep -q "DisplayVersion = \"${PROPS_VER}\"" src/GrandCoopV.Protocol/CoopEvents.cs || { echo "FAIL: DisplayVersion mismatch"; exit 1; }
grep -q "ClientDllSuffix = \"${PROPS_SUFFIX}\"" src/GrandCoopV.Protocol/CoopEvents.cs || { echo "FAIL: ClientDllSuffix mismatch"; exit 1; }
grep -q "ProtocolVersion = ${PROPS_PROTO}" src/GrandCoopV.Protocol/CoopEvents.cs || { echo "FAIL: ProtocolVersion mismatch"; exit 1; }

echo "==> Checking safety invariants..."
if grep -rn "STAT_SET_INT" src/ | grep -q "true"; then
  echo "FAIL: save-flagged STAT_SET_INT found in src/"
  exit 1
fi
if grep -rn "Keys\.F9" src/; then
  echo "FAIL: Keys.F9 collides with RAGECOOP menu"
  exit 1
fi
if grep -rn '"StoryCoopSync", "profiles"' src/GrandCoopV.Server/; then
  echo "FAIL: legacy relative StoryCoopSync profiles path found in server"
  exit 1
fi
if grep -n "1,700" README.md docs/getting-started.md 2>/dev/null; then
  echo "FAIL: inaccurate 1,700 IPL count in docs"
  exit 1
fi

echo "==> Checking server empty catch blocks..."
SERVER_EMPTY_CATCH="$(grep -rnE 'catch\s*\{\s*\}' src/GrandCoopV.Server/ src/GrandCoopV.Protocol/ src/GrandCoopV.Core/ || true)"
if [ -n "$SERVER_EMPTY_CATCH" ]; then
  echo "FAIL: empty catch block found in server/core/protocol:"
  echo "$SERVER_EMPTY_CATCH"
  exit 1
fi

echo "==> Running unit tests..."
if command -v dotnet >/dev/null 2>&1; then
  dotnet test tests/GrandCoopV.Tests/GrandCoopV.Tests.csproj -c Release --verbosity minimal
else
  docker run --rm -v "$ROOT_DIR:/repo" -w /repo/tests/GrandCoopV.Tests mcr.microsoft.com/dotnet/sdk:6.0 \
    dotnet test -c Release --verbosity minimal
fi

echo "ALL CHECKS PASSED (v${PROPS_VER})"
