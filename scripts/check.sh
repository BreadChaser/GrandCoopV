#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' Version.props | head -n 1)"

echo "==> Checking safety invariants..."
if grep -rn "STAT_SET_INT" src/ | grep -q "true"; then
  echo "FAIL: save-flagged STAT_SET_INT found in src/"
  exit 1
fi
if grep -rn "Keys\.F9" src/; then
  echo "FAIL: Keys.F9 collides with RAGECOOP menu"
  exit 1
fi

echo "==> Checking server/core/protocol empty catch blocks..."
SERVER_EMPTY_CATCH="$(grep -rnE 'catch\s*\{\s*\}' src/GrandCoopV.Server/ src/GrandCoopV.Protocol/ src/GrandCoopV.Core/ || true)"
if [ -n "$SERVER_EMPTY_CATCH" ]; then
  echo "FAIL: empty catch block found in server/core/protocol:"
  echo "$SERVER_EMPTY_CATCH"
  exit 1
fi

echo "==> Running unit tests (v${PROPS_VER})..."
if command -v dotnet >/dev/null 2>&1; then
  dotnet test tests/GrandCoopV.Tests/GrandCoopV.Tests.csproj -c Release --verbosity minimal
else
  mkdir -p /tmp/grandcoopv-nuget
  docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e NUGET_PACKAGES=/tmp/.nuget/packages \
    -v /tmp/grandcoopv-nuget:/tmp/.nuget/packages \
    -v "$ROOT_DIR:/repo" -w /repo/tests/GrandCoopV.Tests mcr.microsoft.com/dotnet/sdk:6.0 \
    dotnet test -c Release --verbosity minimal
fi

echo "ALL CHECKS PASSED (v${PROPS_VER})"
