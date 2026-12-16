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
if grep -rnE "\(Hash\)\s*0x" src/; then
  echo "FAIL: raw hex (Hash)0x... native cast found in src/ (use verified GTA.Native.Hash enum values)"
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
# GET_PED_HEAD_BLEND_DATA writes ten 8-byte slots; a smaller buffer corrupts the heap (issue #128).
if ! grep -q "HeadBlendDataSize = 80;" src/GrandCoopV.Client/CharacterStudio.cs ||
   ! grep -q "FieldOffset(72)\] public int IsParent;" src/GrandCoopV.Client/CharacterStudio.cs; then
  echo "FAIL: HeadBlendData must be 80 bytes with IsParent at offset 72 (GET_PED_HEAD_BLEND_DATA buffer)"
  exit 1
fi
# SET_PLAYER_MODEL (also behind Player.ChangeModel) can freeze GTA under ScriptHookVDotNet 3.7; model swaps
# go through PlayerModelService's single CHANGE_PLAYER_PED call.
if grep -rnE "Hash\.SET_PLAYER_MODEL|\.ChangeModel\(" src/; then
  echo "FAIL: use PlayerModelService.SwapPlayerModel, never SET_PLAYER_MODEL / Player.ChangeModel"
  exit 1
fi
CHANGE_PED_SITES="$(grep -rln "Hash\.CHANGE_PLAYER_PED" src/)"
if [ "$CHANGE_PED_SITES" != "src/GrandCoopV.Client/Platform/PlayerModelService.cs" ] ||
   [ "$(grep -c "Hash\.CHANGE_PLAYER_PED" "$CHANGE_PED_SITES")" -ne 1 ]; then
  echo "FAIL: expected exactly 1 Hash.CHANGE_PLAYER_PED call, in Platform/PlayerModelService.cs"
  exit 1
fi

echo "==> Checking empty and silent catch blocks across ALL of src/..."
EMPTY_CATCH="$(grep -rnE 'catch\s*(\([^)]*\))?\s*\{\s*(return|continue)?\s*;?\s*\}' src/ || true)"
if [ -n "$EMPTY_CATCH" ]; then
  echo "FAIL: empty or silent catch block found in src/:"
  echo "$EMPTY_CATCH"
  exit 1
fi

echo "==> Checking namespaces, unique semantic log tags, and class/file/method size limits..."
if grep -rn "namespace StoryCoopSync" src/; then
  echo "FAIL: legacy namespace StoryCoopSync found in src/ (use GrandCoopV.Client / GrandCoopV.Server)"
  exit 1
fi
if grep -rnE 'WarnThrottled\("[^"]*\.L[0-9]+"' src/; then
  echo "FAIL: line-number WarnThrottled tag found in src/ (use semantic Class.Method tags)"
  exit 1
fi
python3 - <<'PY'
import collections, glob, os, re, sys

root = "src"
max_file_lines = 1100
max_method_lines = 150
max_sync_client_partials = 10
max_sync_client_total_lines = 7400
nested_type_re = re.compile(r'\b(class|struct|enum|interface)\s+[A-Za-z_]')
warn_tag_re = re.compile(r'WarnThrottled\s*\(\s*"([^"]+)"')
errors = []
warn_tags = collections.defaultdict(list)
sync_client_partials = 0
sync_client_lines = 0

for path in sorted(glob.glob(f"{root}/**/*.cs", recursive=True)):
    if "/obj/" in path or "/bin/" in path:
        continue
    with open(path, encoding="utf-8") as f:
        lines = f.readlines()
    text = "".join(lines)
    if "partial class StoryCoopSyncClient" in text:
        sync_client_partials += 1
        sync_client_lines += len(lines)
    for idx_w, l in enumerate(lines, 1):
        for m in warn_tag_re.finditer(l):
            warn_tags[m.group(1)].append(f"{path}:{idx_w}")
    if len(lines) > max_file_lines:
        errors.append(f"file too large ({len(lines)} > {max_file_lines}): {path}")

    depth = 0
    in_block_comment = False
    block_stack = []
    prev_sig = ""
    for idx, line in enumerate(lines, 1):
        cleaned = []
        i = 0
        n = len(line)
        in_str = None
        while i < n:
            if in_block_comment:
                if line[i:i+2] == "*/":
                    in_block_comment = False
                    i += 2
                else:
                    i += 1
            elif in_str:
                if line[i] == "\\" and in_str != '@"':
                    i += 2
                elif line[i] == '"' and in_str == '@"' and i+1 < n and line[i+1] == '"':
                    i += 2
                elif line[i] == in_str[-1]:
                    in_str = None
                    i += 1
                else:
                    i += 1
            else:
                if line[i:i+2] == "//":
                    break
                elif line[i:i+2] == "/*":
                    in_block_comment = True
                    i += 2
                elif line[i:i+2] == '@"':
                    in_str = '@"'
                    i += 2
                elif line[i] == '"':
                    in_str = '"'
                    i += 1
                elif line[i] == "'":
                    in_str = "'"
                    i += 1
                else:
                    cleaned.append(line[i])
                    i += 1
        c = "".join(cleaned)
        s = c.strip()
        if s and not s.startswith("{") and not s.startswith("}") and not s.startswith("["):
            if depth in (2, 3):
                prev_sig = s
        for ch in c:
            if ch == "{":
                depth += 1
                is_type = bool(nested_type_re.search(prev_sig))
                block_stack.append((depth, idx, prev_sig, is_type))
            elif ch == "}":
                if block_stack:
                    d, start_line, sig, is_type = block_stack.pop()
                    parent_is_type = (len(block_stack) >= 1 and block_stack[-1][3])
                    if not is_type and parent_is_type and "(" in sig:
                        length = idx - start_line + 1
                        if length > max_method_lines:
                            errors.append(f"method too long ({length} > {max_method_lines}): {path}:{start_line}-{idx} {sig[:80]}")
                depth = max(0, depth - 1)

if sync_client_partials > max_sync_client_partials:
    errors.append(f"StoryCoopSyncClient partial file count too large ({sync_client_partials} > {max_sync_client_partials})")
if sync_client_lines > max_sync_client_total_lines:
    errors.append(f"StoryCoopSyncClient total lines too large ({sync_client_lines} > {max_sync_client_total_lines})")
for tag, locs in sorted(warn_tags.items()):
    if len(locs) > 1:
        errors.append(f"duplicate WarnThrottled tag '{tag}' ({len(locs)}x): {', '.join(locs)}")

if errors:
    for err in errors:
        print("FAIL:", err)
    sys.exit(1)
PY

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
