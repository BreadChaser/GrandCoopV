#!/usr/bin/env bash
# Grand Coop V - Linux / SteamOS / Steam Deck Client Setup Script
# Installs ScriptHookVDotNet (v3.7.0 Nightly) and RAGECOOP-V Client into your
# GTA V Legacy folder, then verifies every required file.

set -euo pipefail

SHVDN_API_URL="https://api.github.com/repos/scripthookvdotnet/scripthookvdotnet-nightly/releases/latest"
# Tested client: official 1.5.12.x plus fixes for current game and ScriptHookVDotNet builds.
RAGECOOP_API_URL="https://api.github.com/repos/Draythianna/RAGECOOP-V/releases/tags/Legacy"
SCRIPTHOOKV_URL="http://www.dev-c.com/gtav/scripthookv/"
USER_AGENT="GrandCoopV-Setup"

GAME_DIR=""
ASSUME_YES=0

usage() {
    cat <<'EOF'
Usage: setup-client.sh [--game-dir <path>] [-y|--yes]

Options:
  --game-dir <path>   Path to your GTA V Legacy folder (containing GTA5.exe)
  -y, --yes           Accept detected path / defaults without prompting
  -h, --help          Show this help text
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --game-dir)
            if [[ $# -lt 2 ]]; then
                echo "Error: --game-dir requires a path argument." >&2
                exit 1
            fi
            GAME_DIR="$2"
            shift 2
            ;;
        -y|--yes)
            ASSUME_YES=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Unknown option: $1" >&2
            usage >&2
            exit 1
            ;;
    esac
done

for dep in curl python3; do
    if ! command -v "$dep" >/dev/null 2>&1; then
        echo "Error: '$dep' is required but was not found in PATH." >&2
        exit 1
    fi
done

print_header() {
    printf '\n============================================================\n'
    printf '  %s\n' "$1"
    printf '============================================================\n'
}

print_step() {
    printf '\n==> %s\n' "$1"
}

detect_gtav_dirs() {
    python3 - <<'PYEOF'
import os, re

home = os.path.expanduser("~")
steam_roots = [
    os.path.join(home, ".steam", "steam"),
    os.path.join(home, ".local", "share", "Steam"),
    os.path.join(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
    os.path.join(home, ".var", "app", "com.valvesoftware.Steam", ".steam", "steam"),
]

libraries = []
seen = set()

def add_lib(p):
    if not p:
        return
    rp = os.path.realpath(p)
    if os.path.isdir(p) and rp not in seen:
        seen.add(rp)
        libraries.append(p)

for root in steam_roots:
    add_lib(root)
    vdf = os.path.join(root, "steamapps", "libraryfolders.vdf")
    if os.path.isfile(vdf):
        try:
            with open(vdf, "r", encoding="utf-8", errors="ignore") as f:
                text = f.read()
            for m in re.finditer(r'"path"\s+"([^"]+)"', text):
                add_lib(m.group(1).replace("\\\\", "/"))
        except OSError:
            pass

legacy_found = ""
enhanced_found = ""

for lib in libraries:
    cand = os.path.join(lib, "steamapps", "common", "Grand Theft Auto V")
    if os.path.isfile(os.path.join(cand, "GTA5.exe")) and not legacy_found:
        legacy_found = cand
    enh = os.path.join(lib, "steamapps", "common", "Grand Theft Auto V Enhanced")
    if os.path.isfile(os.path.join(enh, "GTA5_Enhanced.exe")) and not enhanced_found:
        enhanced_found = enh

print(f"LEGACY={legacy_found}")
print(f"ENHANCED={enhanced_found}")
PYEOF
}

fetch_release_asset() {
    local api_url="$1"
    local pattern="$2"
    local json_file="$3"

    curl -fsSL -H "User-Agent: ${USER_AGENT}" -H "Accept: application/vnd.github+json" "$api_url" -o "$json_file"

    python3 - "$json_file" "$pattern" <<'PYEOF'
import fnmatch, json, sys

with open(sys.argv[1], "r", encoding="utf-8") as f:
    data = json.load(f)

pattern = sys.argv[2]
tag = data.get("tag_name", "unknown")
for asset in data.get("assets", []):
    name = asset.get("name", "")
    if fnmatch.fnmatch(name.lower(), pattern.lower()):
        print(tag)
        print(name)
        print(asset.get("browser_download_url", ""))
        sys.exit(0)

sys.exit(1)
PYEOF
}

print_header "Grand Coop V - Client Setup (Linux / SteamOS)"
echo "This sets up ScriptHookVDotNet (v3.7.0 Nightly) and RAGECOOP-V Client."
echo "Friends joining a server do not need Grand Coop V files locally;"
echo "RAGECOOP-V downloads the client script automatically on connect."

if [[ -z "$GAME_DIR" ]]; then
    DETECTED_LEGACY=""
    DETECTED_ENHANCED=""
    while IFS='=' read -r k v; do
        case "$k" in
            LEGACY) DETECTED_LEGACY="$v" ;;
            ENHANCED) DETECTED_ENHANCED="$v" ;;
        esac
    done < <(detect_gtav_dirs)

    if [[ -n "$DETECTED_LEGACY" ]]; then
        echo ""
        echo "Detected GTA V Legacy folder:"
        echo "  $DETECTED_LEGACY"
        if [[ "$ASSUME_YES" -eq 1 ]]; then
            GAME_DIR="$DETECTED_LEGACY"
        else
            read -r -p "Press Enter to use this folder, or enter another GTA V Legacy path: " INPUT_DIR
            GAME_DIR="${INPUT_DIR:-$DETECTED_LEGACY}"
        fi
    else
        if [[ -n "$DETECTED_ENHANCED" ]]; then
            echo ""
            echo "[WARNING] Found GTA V Enhanced at:"
            echo "  $DETECTED_ENHANCED"
            echo "GTA V Enhanced is NOT supported by ScriptHookVDotNet3 or RAGECOOP-V."
            echo "Install 'Grand Theft Auto V Legacy' (the version with GTA5.exe) instead."
            echo ""
        else
            echo ""
            echo "Could not auto-detect your GTA V Legacy folder."
        fi

        if [[ "$ASSUME_YES" -eq 1 ]]; then
            echo "Error: GTA V Legacy folder not found. Re-run with --game-dir '<path>'." >&2
            exit 1
        fi
        read -r -p "Enter the full path to your GTA V Legacy folder (containing GTA5.exe): " GAME_DIR
    fi
fi

# Strip surrounding quotes if pasted
GAME_DIR="${GAME_DIR%\"}"
GAME_DIR="${GAME_DIR#\"}"
GAME_DIR="${GAME_DIR%\'}"
GAME_DIR="${GAME_DIR#\'}"

if [[ -z "$GAME_DIR" || ! -d "$GAME_DIR" ]]; then
    echo "Error: Directory does not exist: $GAME_DIR" >&2
    exit 1
fi

if [[ -f "$GAME_DIR/GTA5_Enhanced.exe" && ! -f "$GAME_DIR/GTA5.exe" ]]; then
    echo ""
    echo "[ERROR] Detected GTA5_Enhanced.exe instead of GTA5.exe!" >&2
    echo "GTA V Enhanced is NOT supported by ScriptHookVDotNet3 or RAGECOOP-V." >&2
    echo "Please select your 'Grand Theft Auto V' (Legacy) folder instead." >&2
    exit 1
fi

if [[ ! -f "$GAME_DIR/GTA5.exe" ]]; then
    echo ""
    echo "[WARNING] GTA5.exe was not found in: $GAME_DIR"
    if [[ "$ASSUME_YES" -eq 0 ]]; then
        read -r -p "Continue anyway? [y/N]: " CONFIRM
        if [[ ! "$CONFIRM" =~ ^[Yy]$ ]]; then
            echo "Cancelled."
            exit 1
        fi
    fi
fi

TMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/grandcoopv-client.XXXXXX")"
trap 'rm -rf "$TMP_DIR"' EXIT

# ----------------------------------------------------------------------
# 1. ScriptHookVDotNet v3.7.0 Nightly
# ----------------------------------------------------------------------
print_step "Downloading latest ScriptHookVDotNet v3.7.0 Nightly..."
mapfile -t SHVDN_META < <(fetch_release_asset "$SHVDN_API_URL" "*.zip" "$TMP_DIR/shvdn.json")
if [[ "${#SHVDN_META[@]}" -lt 3 ]]; then
    echo "Error: Could not resolve latest ScriptHookVDotNet nightly zip asset." >&2
    exit 1
fi
SHVDN_TAG="${SHVDN_META[0]}"
SHVDN_NAME="${SHVDN_META[1]}"
SHVDN_URL="${SHVDN_META[2]}"

echo "  Release: $SHVDN_TAG ($SHVDN_NAME)"
curl -fsSL -H "User-Agent: ${USER_AGENT}" "$SHVDN_URL" -o "$TMP_DIR/$SHVDN_NAME"

python3 - "$TMP_DIR/$SHVDN_NAME" "$GAME_DIR" <<'PYEOF'
import os, shutil, sys, zipfile

zip_path, game_dir = sys.argv[1], sys.argv[2]
installed = []

with zipfile.ZipFile(zip_path, "r") as zf:
    for info in zf.infolist():
        if info.is_dir():
            continue
        # Only root-level .asi, .dll, .ini files (skip Docs/, Licenses/, README.txt, .pdb)
        norm = info.filename.replace("\\", "/")
        if "/" in norm:
            continue
        ext = os.path.splitext(norm)[1].lower()
        if ext not in (".asi", ".dll", ".ini"):
            continue
        dest = os.path.join(game_dir, os.path.basename(norm))
        with zf.open(info, "r") as src, open(dest, "wb") as dst:
            shutil.copyfileobj(src, dst)
        installed.append(os.path.basename(norm))

if not installed:
    print("Error: Unexpected ScriptHookVDotNet archive layout.", file=sys.stderr)
    sys.exit(1)

for name in sorted(installed):
    print(f"  Installed {name}")

if "ScriptHookVDotNet-Loader.asi" in installed:
    old_asi = os.path.join(game_dir, "ScriptHookVDotNet.asi")
    if os.path.isfile(old_asi):
        os.remove(old_asi)
        print("  Removed stale ScriptHookVDotNet.asi (replaced by ScriptHookVDotNet-Loader.asi)")
PYEOF

# ----------------------------------------------------------------------
# 2. RAGECOOP-V Client
# ----------------------------------------------------------------------
print_step "Downloading latest RAGECOOP-V Client..."
mapfile -t RC_META < <(fetch_release_asset "$RAGECOOP_API_URL" "legacy_ragecoop-v-dev-nightly-*.zip" "$TMP_DIR/ragecoop.json")
if [[ "${#RC_META[@]}" -lt 3 ]]; then
    echo "Error: Could not resolve latest RAGECOOP-V Client zip asset." >&2
    exit 1
fi
RC_TAG="${RC_META[0]}"
RC_NAME="${RC_META[1]}"
RC_URL="${RC_META[2]}"

echo "  Release: $RC_TAG ($RC_NAME)"
curl -fsSL -H "User-Agent: ${USER_AGENT}" "$RC_URL" -o "$TMP_DIR/$RC_NAME"

python3 - "$TMP_DIR/$RC_NAME" "$GAME_DIR/scripts/RageCoop" <<'PYEOF'
import os, shutil, sys, zipfile

zip_path, dest_root = sys.argv[1], sys.argv[2]
os.makedirs(dest_root, exist_ok=True)
count = 0

with zipfile.ZipFile(zip_path, "r") as zf:
    # Bundles that also ship an installer keep the client under Client/Scripts/RageCoop/.
    bundled = any(i.filename.replace("\\", "/").lower().startswith("client/scripts/ragecoop/") for i in zf.infolist())
    for info in zf.infolist():
        if info.is_dir():
            continue
        rel = info.filename.replace("\\", "/").lstrip("/")
        # Strip leading scripts/RageCoop/ or RageCoop/ so we never nest RageCoop/RageCoop/
        lower = rel.lower()
        if bundled:
            if not lower.startswith("client/scripts/ragecoop/"):
                continue
            rel = rel[len("client/scripts/ragecoop/"):]
        elif lower.startswith("scripts/ragecoop/"):
            rel = rel[len("scripts/ragecoop/"):]
        elif lower.startswith("ragecoop/"):
            rel = rel[len("ragecoop/"):]

        if not rel or ".." in rel.split("/"):
            continue
        base = os.path.basename(rel)
        if base.lower().startswith("ragecoop.client.installer"):
            continue

        target = os.path.join(dest_root, rel)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with zf.open(info, "r") as src, open(target, "wb") as dst:
            shutil.copyfileobj(src, dst)
        count += 1

if count == 0:
    print("Error: No RAGECOOP-V client files were extracted.", file=sys.stderr)
    sys.exit(1)

print(f"  Installed {count} file(s) into scripts/RageCoop/")
PYEOF

# ----------------------------------------------------------------------
# 3. Check ScriptHookV (manual download required by license)
# ----------------------------------------------------------------------
print_step "Checking ScriptHookV..."
if [[ -f "$GAME_DIR/dinput8.dll" && -f "$GAME_DIR/ScriptHookV.dll" ]]; then
    echo "  dinput8.dll and ScriptHookV.dll are already present."
else
    echo ""
    echo "ScriptHookV cannot be bundled directly and must be downloaded from its official site:"
    echo "  $SCRIPTHOOKV_URL"
    echo ""
    echo "Download the zip, open its bin/ folder, and copy ONLY these 2 files into:"
    echo "  $GAME_DIR"
    echo "    - dinput8.dll"
    echo "    - ScriptHookV.dll"
    echo "  (Skip NativeTrainer.asi.)"
fi

# ----------------------------------------------------------------------
# 4. Steam / Proton Launch Options Reminder
# ----------------------------------------------------------------------
print_step "Important Steam / Proton settings"
echo "  1. Rockstar Games Launcher -> Settings -> General -> uncheck BattlEye."
echo "  2. Steam -> Grand Theft Auto V Legacy -> Properties -> Launch Options:"
echo '       WINEDLLOVERRIDES="dinput8=n,b" %command% -nobattleye'
echo "  3. NEVER launch GTA Online with ScriptHookV or RAGECOOP-V installed."
echo "     Always boot into Story Mode only."

# ----------------------------------------------------------------------
# 5. Final Verification Checklist
# ----------------------------------------------------------------------
print_header "Verification Checklist ($GAME_DIR)"

MISSING=0
check_file() {
    local label="$1"
    local path="$2"
    if [[ -f "$path" ]]; then
        printf '  [OK]      %s\n' "$label"
    else
        printf '  [MISSING] %s\n' "$label"
        MISSING=$((MISSING + 1))
    fi
}

check_file "GTA5.exe (GTA V Legacy)" "$GAME_DIR/GTA5.exe"
check_file "dinput8.dll (from ScriptHookV bin/)" "$GAME_DIR/dinput8.dll"
check_file "ScriptHookV.dll (from ScriptHookV bin/)" "$GAME_DIR/ScriptHookV.dll"

if [[ ( -f "$GAME_DIR/ScriptHookVDotNet-Loader.asi" && -f "$GAME_DIR/ScriptHookVDotNet.dll" ) || -f "$GAME_DIR/ScriptHookVDotNet.asi" ]]; then
    printf '  [OK]      ScriptHookVDotNet Loader (.asi + core .dll)\n'
else
    printf '  [MISSING] ScriptHookVDotNet Loader (.asi + core .dll)\n'
    MISSING=$((MISSING + 1))
fi

check_file "ScriptHookVDotNet2.dll" "$GAME_DIR/ScriptHookVDotNet2.dll"
check_file "ScriptHookVDotNet3.dll" "$GAME_DIR/ScriptHookVDotNet3.dll"
check_file "ScriptHookVDotNet.ini" "$GAME_DIR/ScriptHookVDotNet.ini"
check_file "scripts/RageCoop/RageCoop.Client.dll" "$GAME_DIR/scripts/RageCoop/RageCoop.Client.dll"
check_file "scripts/RageCoop/RageCoop.Core.dll" "$GAME_DIR/scripts/RageCoop/RageCoop.Core.dll"

echo ""
if [[ "$MISSING" -eq 0 ]]; then
    echo "All client files are in place! Launch GTA V Legacy into Story Mode and press F9 to connect."
else
    echo "$MISSING required item(s) still missing (see [MISSING] lines above)."
    echo "Once added, launch GTA V Legacy into Story Mode and press F9 to verify RAGECOOP-V loads."
fi
