#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

PROPS_VER="$(sed -n 's:.*<GrandCoopVersion>\(.*\)</GrandCoopVersion>.*:\1:p' Version.props | head -n 1)"

echo "==> Checking safety & architecture invariants..."
if grep -rn "STAT_SET_INT" src/ | grep -q "true"; then
  echo "FAIL: save-flagged STAT_SET_INT found in src/"
  exit 1
fi
if grep -rn "Keys\.F9" src/; then
  echo "FAIL: Keys.F9 collides with RAGECOOP menu"
  exit 1
fi
if grep -rn "Keys\.F12" src/; then
  echo "FAIL: Keys.F12 collides with Steam screenshot hotkey"
  exit 1
fi
if grep -rnE "Convert\.To[A-Za-z0-9_]+\(e\.Args" src/; then
  echo "FAIL: unchecked Convert.To*(e.Args...) found in src/"
  exit 1
fi
if grep -rn "Resources/Server/GrandCoopV/StoryCoopConfig" README.md docs/ tools/; then
  echo "FAIL: stale non-data config path found in docs or setup scripts"
  exit 1
fi
if grep -rn "BindingFlags\.NonPublic" src/ | grep -v "Platform/RageCoopBridge\.cs"; then
  echo "FAIL: BindingFlags.NonPublic must live exclusively in Platform/RageCoopBridge.cs"
  exit 1
fi
if grep -rnE "AppDomain\.CurrentDomain\.(Get|Set)Data" src/; then
  echo "FAIL: AppDomain shared-store keys found in src/ (use CoopSessionBus)"
  exit 1
fi
SET_MODEL_CALLS="$(grep -rn "Hash\.SET_PLAYER_MODEL" src/ | wc -l)"
if [ "$SET_MODEL_CALLS" -ne 1 ]; then
  echo "FAIL: expected exactly 1 Hash.SET_PLAYER_MODEL call site (found $SET_MODEL_CALLS)"
  exit 1
fi

echo "==> Checking empty catch blocks across ALL of src/..."
EMPTY_CATCH="$(grep -rnE 'catch\s*(\([^)]*\))?\s*\{\s*\}' src/ || true)"
if [ -n "$EMPTY_CATCH" ]; then
  echo "FAIL: empty catch block found in src/:"
  echo "$EMPTY_CATCH"
  exit 1
fi

echo "==> Running unit tests (v${PROPS_VER})..."
if command -v dotnet >/dev/null 2>&1; then
  dotnet test tests/GrandCoopV.Tests/GrandCoopV.Tests.csproj -c Release --verbosity minimal
else
  mkdir -p /tmp/grandcoopv-nuget
  docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp -e NUGET_PACKAGES=/nuget-cache \
    -v /tmp/grandcoopv-nuget:/nuget-cache \
    -v "$ROOT_DIR:/repo" -w /repo/tests/GrandCoopV.Tests mcr.microsoft.com/dotnet/sdk:6.0 \
    dotnet test -c Release --verbosity minimal
fi

echo "ALL CHECKS PASSED (v${PROPS_VER})"
