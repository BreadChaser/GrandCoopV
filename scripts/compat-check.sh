#!/usr/bin/env bash
set -euo pipefail

# Checks that the built Grand Coop V DLLs only bind to types and members that exist in every
# RAGECOOP-V, ScriptHookVDotNet and LemonUI build we support (see scripts/fetch-ci-refs.sh).
# A missing member would throw MissingMethodException in game on that build.
#
# Usage: scripts/compat-check.sh <client.dll> <server.dll> [refs-dir]   (refs-dir default: .ci-refs)

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CLIENT_DLL="$(realpath "$1")"
SERVER_DLL="$(realpath "$2")"
REFS="$(realpath "${3:-$ROOT_DIR/.ci-refs}")"

if [ ! -d "$REFS/compat" ]; then
  echo "FAIL: $REFS/compat missing; run scripts/fetch-ci-refs.sh first"
  exit 1
fi

# The newest build of each family is the one we compile against.
CLIENTS=("nightly-1.5.12:$REFS/gtav/scripts/RageCoop")
for d in "$REFS"/compat/client/*/; do CLIENTS+=("$(basename "$d"):$d"); done
SERVERS=("nightly-1.5.12:$REFS/server")
for d in "$REFS"/compat/server/*/; do SERVERS+=("$(basename "$d"):$d"); done
SHVDNS=("nightly.211:$REFS/gtav")
for d in "$REFS"/compat/shvdn/*/; do SHVDNS+=("$(basename "$d"):$d"); done

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
cp "$CLIENT_DLL" "$STAGE/client.dll"
cp "$SERVER_DLL" "$STAGE/server.dll"
mkdir -p "$STAGE/src"
cp "$ROOT_DIR"/tools/ragecoop-compat/*.cs "$ROOT_DIR"/tools/ragecoop-compat/*.csproj "$STAGE/src/"

# Each check line: <label>|<prefix>|<our dll>|<reference dir>
CHECKS=()
for c in "${CLIENTS[@]}"; do
  CHECKS+=("client vs RAGECOOP ${c%%:*}|RageCoop.|/stage/client.dll|${c#*:}")
  CHECKS+=("client vs LemonUI in RAGECOOP ${c%%:*}|LemonUI|/stage/client.dll|${c#*:}")
done
for s in "${SERVERS[@]}"; do CHECKS+=("server vs RAGECOOP ${s%%:*}|RageCoop.|/stage/server.dll|${s#*:}"); done
for s in "${SHVDNS[@]}"; do CHECKS+=("client vs ScriptHookVDotNet ${s%%:*}|ScriptHookVDotNet|/stage/client.dll|${s#*:}"); done
printf '%s\n' "${CHECKS[@]}" | sed "s|$REFS|/refs|g" > "$STAGE/checks.txt"

RUNNER='
set -e
dotnet build /stage/src/RageCoopCompat.csproj -c Release -o /stage/tool -v q -nologo >/stage/tool-build.log 2>&1 || { cat /stage/tool-build.log; exit 1; }
fail=0
while IFS="|" read -r label prefix dll dir; do
  if out=$(dotnet /stage/tool/ragecoop-compat.dll --asm "$prefix" "$dll" "$dir"); then
    echo "  OK   $label"
  else
    echo "  FAIL $label"; echo "$out" | sed "s/^/       /"; fail=1
  fi
done < /stage/checks.txt
exit $fail
'

echo "==> Checking API compatibility with supported RAGECOOP-V / ScriptHookVDotNet / LemonUI builds..."
if command -v dotnet >/dev/null 2>&1; then
  # Map the container paths onto the host when dotnet is installed locally.
  sed -i "s|/refs|$REFS|g; s|/stage|$STAGE|g" "$STAGE/checks.txt"
  RUNNER="${RUNNER//\/stage/$STAGE}"
  bash -c "$RUNNER"
else
  docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp \
    -v "$REFS:/refs:ro" -v "$STAGE:/stage" \
    mcr.microsoft.com/dotnet/sdk:6.0 bash -c "$RUNNER"
fi
