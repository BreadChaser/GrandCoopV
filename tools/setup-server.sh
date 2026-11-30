#!/usr/bin/env bash
# Grand Coop V - Linux Server Setup Script
# Downloads RAGECOOP-V Server (linux-x64), installs the Grand Coop V resource,
# and writes friends-only Settings.xml and StoryCoopConfig.json templates.

set -euo pipefail

RAGECOOP_API_URL="https://api.github.com/repos/RAGECOOP/RAGECOOP-V/releases/latest"
GRANDCOOP_API_URL="https://api.github.com/repos/BreadChaser/GrandCoopV/releases/latest"
USER_AGENT="GrandCoopV-Setup"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

SERVER_DIR=""
ASSUME_YES=0

usage() {
    cat <<'EOF'
Usage: setup-server.sh [--server-dir <path>] [-y|--yes]

Options:
  --server-dir <path>   Target server directory (default: ./grandcoopv-server)
  -y, --yes             Accept defaults and keep existing config files without prompting
  -h, --help            Show this help text
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --server-dir)
            if [[ $# -lt 2 ]]; then
                echo "Error: --server-dir requires a path argument." >&2
                exit 1
            fi
            SERVER_DIR="$2"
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
assets = data.get("assets", [])

for pat in (pattern, "*.zip"):
    for asset in assets:
        name = asset.get("name", "")
        if fnmatch.fnmatch(name.lower(), pat.lower()):
            print(tag)
            print(name)
            print(asset.get("browser_download_url", ""))
            sys.exit(0)
    if pat == pattern and pattern != "grandcoopv*.zip":
        break

sys.exit(1)
PYEOF
}

find_local_resources() {
    local cand
    for cand in \
        "$REPO_ROOT/Resources" \
        "$SCRIPT_DIR/Resources" \
        "$REPO_ROOT/dist/Resources"
    do
        if [[ -f "$cand/Server/GrandCoopV/GrandCoopV.Server.dll" ]]; then
            printf '%s\n' "$cand"
            return 0
        fi
    done
    return 1
}

write_default_settings_xml() {
    cat <<'EOF'
<Settings xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
	<Port>4499</Port>
	<MaxPlayers>8</MaxPlayers>
	<MaxLatency>500</MaxLatency>
	<Name>Grand Coop V Server</Name>
	<Website>https://github.com/BreadChaser/GrandCoopV</Website>
	<Description>Private GTA V Story Mode co-op session</Description>
	<GameMode>Story Co-op</GameMode>
	<Language>English</Language>
	<WelcomeMessage>Welcome to Grand Coop V!</WelcomeMessage>
	<AnnounceSelf>false</AnnounceSelf>
	<MasterServer>https://masterserver.ragecoop.com/</MasterServer>
	<LogLevel>0</LogLevel>
	<NpcStreamingDistance>500</NpcStreamingDistance>
	<PlayerStreamingDistance>-1</PlayerStreamingDistance>
	<WeatherTimeSync>true</WeatherTimeSync>
	<AllowedUsernameChars>ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz1234567890-_</AllowedUsernameChars>
	<UseP2P>false</UseP2P>
	<UseZeroTier>false</UseZeroTier>
	<UseVoice>false</UseVoice>
	<ZeroTierNetworkID>8056c2e21c000001</ZeroTierNetworkID>
	<AutoUpdate>false</AutoUpdate>
	<KickGodMode>false</KickGodMode>
	<KickSpamming>false</KickSpamming>
	<SpamLimit>100</SpamLimit>
</Settings>
EOF
}

write_default_story_config() {
    cat <<'EOF'
{
  "HostUsername": "",
  "PreferLocalhostHost": true,
  "AutoAssignFirstHost": true,
  "AllowLiveHostSwap": true,
  "DebugTelemetry": false
}
EOF
}

install_config_file() {
    local dest="$1"
    local template_file="$2"
    local writer_fn="$3"
    local label="$4"

    local should_write=1
    if [[ -f "$dest" ]]; then
        if [[ "$ASSUME_YES" -eq 1 ]]; then
            echo "  Keeping existing $label ($dest)"
            should_write=0
        else
            read -r -p "$label already exists at '$dest'. Overwrite with template? [y/N]: " ANS
            if [[ ! "$ANS" =~ ^[Yy]$ ]]; then
                echo "  Keeping existing $label."
                should_write=0
            fi
        fi
    fi

    if [[ "$should_write" -eq 1 ]]; then
        mkdir -p "$(dirname "$dest")"
        if [[ -f "$template_file" ]]; then
            cp "$template_file" "$dest"
        else
            "$writer_fn" > "$dest"
        fi
        echo "  Wrote $label -> $dest"
    fi
}

print_header "Grand Coop V - Server Setup (Linux)"
echo "Only ONE player needs to run the server."
echo "Friends joining do NOT need to download Grand Coop V separately."

if [[ -z "$SERVER_DIR" ]]; then
    DEFAULT_DIR="./grandcoopv-server"
    if [[ "$ASSUME_YES" -eq 1 ]]; then
        SERVER_DIR="$DEFAULT_DIR"
    else
        echo ""
        read -r -p "Target server directory [$DEFAULT_DIR]: " INPUT_DIR
        SERVER_DIR="${INPUT_DIR:-$DEFAULT_DIR}"
    fi
fi

# Strip surrounding quotes if pasted
SERVER_DIR="${SERVER_DIR%\"}"
SERVER_DIR="${SERVER_DIR#\"}"
SERVER_DIR="${SERVER_DIR%\'}"
SERVER_DIR="${SERVER_DIR#\'}"

mkdir -p "$SERVER_DIR"
SERVER_DIR="$(cd "$SERVER_DIR" && pwd)"
echo "Using server directory: $SERVER_DIR"

TMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/grandcoopv-server.XXXXXX")"
trap 'rm -rf "$TMP_DIR"' EXIT

# ----------------------------------------------------------------------
# 1. Download RAGECOOP-V Server (linux-x64)
# ----------------------------------------------------------------------
print_step "Downloading latest RAGECOOP-V Server (linux-x64)..."
mapfile -t RC_META < <(fetch_release_asset "$RAGECOOP_API_URL" "*server*linux-x64*.zip" "$TMP_DIR/ragecoop.json")
if [[ "${#RC_META[@]}" -lt 3 ]]; then
    echo "Error: Could not resolve latest RAGECOOP-V linux-x64 Server zip asset." >&2
    exit 1
fi
RC_TAG="${RC_META[0]}"
RC_NAME="${RC_META[1]}"
RC_URL="${RC_META[2]}"

echo "  Release: $RC_TAG ($RC_NAME)"
curl -fsSL -H "User-Agent: ${USER_AGENT}" "$RC_URL" -o "$TMP_DIR/$RC_NAME"

python3 - "$TMP_DIR/$RC_NAME" "$SERVER_DIR" <<'PYEOF'
import os, shutil, sys, zipfile

zip_path, dest_root = sys.argv[1], sys.argv[2]
count = 0
with zipfile.ZipFile(zip_path, "r") as zf:
    for info in zf.infolist():
        if info.is_dir():
            continue
        rel = info.filename.replace("\\", "/").lstrip("/")
        if not rel or ".." in rel.split("/"):
            continue
        target = os.path.join(dest_root, rel)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with zf.open(info, "r") as src, open(target, "wb") as dst:
            shutil.copyfileobj(src, dst)
        count += 1

if count == 0:
    print("Error: No server files were extracted.", file=sys.stderr)
    sys.exit(1)

print(f"  Extracted {count} file(s) into {dest_root}")
PYEOF

if [[ -f "$SERVER_DIR/RageCoop.Server" ]]; then
    chmod +x "$SERVER_DIR/RageCoop.Server"
fi

# ----------------------------------------------------------------------
# 2. Install Grand Coop V Resources/
# ----------------------------------------------------------------------
print_step "Installing Grand Coop V resource..."
mkdir -p "$SERVER_DIR/Resources"

if LOCAL_RES="$(find_local_resources)"; then
    echo "  Using local Resources from: $LOCAL_RES"
    cp -a "$LOCAL_RES/." "$SERVER_DIR/Resources/"
else
    echo "  Fetching latest Grand Coop V release from GitHub..."
    mapfile -t GC_META < <(fetch_release_asset "$GRANDCOOP_API_URL" "grandcoopv*.zip" "$TMP_DIR/grandcoopv.json")
    if [[ "${#GC_META[@]}" -lt 3 ]]; then
        echo "Error: Could not resolve latest GrandCoopV release zip asset." >&2
        exit 1
    fi
    GC_TAG="${GC_META[0]}"
    GC_NAME="${GC_META[1]}"
    GC_URL="${GC_META[2]}"

    echo "  Release: $GC_TAG ($GC_NAME)"
    curl -fsSL -H "User-Agent: ${USER_AGENT}" "$GC_URL" -o "$TMP_DIR/$GC_NAME"

    python3 - "$TMP_DIR/$GC_NAME" "$SERVER_DIR/Resources" <<'PYEOF'
import os, shutil, sys, zipfile

zip_path, dest_res = sys.argv[1], sys.argv[2]
count = 0

with zipfile.ZipFile(zip_path, "r") as zf:
    for info in zf.infolist():
        if info.is_dir():
            continue
        norm = info.filename.replace("\\", "/").lstrip("/")
        parts = norm.split("/")
        lower_parts = [p.lower() for p in parts]
        if "resources" not in lower_parts:
            continue
        idx = lower_parts.index("resources")
        rel_parts = parts[idx + 1:]
        if not rel_parts or ".." in rel_parts:
            continue
        target = os.path.join(dest_res, *rel_parts)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with zf.open(info, "r") as src, open(target, "wb") as dst:
            shutil.copyfileobj(src, dst)
        count += 1

if count == 0:
    print("Error: Could not find Resources/ inside downloaded GrandCoopV archive.", file=sys.stderr)
    sys.exit(1)

print(f"  Installed {count} resource file(s) into {dest_res}")
PYEOF
fi

# ----------------------------------------------------------------------
# 3. Write Friends-Only Config Templates (non-destructive)
# ----------------------------------------------------------------------
print_step "Writing friends-only server configs..."
install_config_file \
    "$SERVER_DIR/Settings.xml" \
    "$REPO_ROOT/server-template/Settings.xml" \
    write_default_settings_xml \
    "Settings.xml"

install_config_file \
    "$SERVER_DIR/Resources/Server/data/GrandCoopV/StoryCoopConfig.json" \
    "$REPO_ROOT/server-template/StoryCoopConfig.json" \
    write_default_story_config \
    "StoryCoopConfig.json"

# ----------------------------------------------------------------------
# 4. Verification Checklist
# ----------------------------------------------------------------------
print_header "Verification Checklist ($SERVER_DIR)"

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

if [[ -x "$SERVER_DIR/RageCoop.Server" ]]; then
    printf '  [OK]      RageCoop.Server (executable)\n'
else
    printf '  [MISSING] RageCoop.Server (executable)\n'
    MISSING=$((MISSING + 1))
fi

check_file "Settings.xml (AnnounceSelf=false, KickGodMode=false)" "$SERVER_DIR/Settings.xml"
check_file "Resources/Server/GrandCoopV/GrandCoopV.Server.dll" "$SERVER_DIR/Resources/Server/GrandCoopV/GrandCoopV.Server.dll"
check_file "Resources/Server/data/GrandCoopV/StoryCoopConfig.json" "$SERVER_DIR/Resources/Server/data/GrandCoopV/StoryCoopConfig.json"

if compgen -G "$SERVER_DIR/Resources/Client/GrandCoopV/GrandCoopV_Client_*.dll" >/dev/null; then
    printf '  [OK]      Resources/Client/GrandCoopV/GrandCoopV_Client_*.dll\n'
else
    printf '  [MISSING] Resources/Client/GrandCoopV/GrandCoopV_Client_*.dll\n'
    MISSING=$((MISSING + 1))
fi

# ----------------------------------------------------------------------
# 5. Next Steps & Friends-Only Reminder
# ----------------------------------------------------------------------
print_step "Next steps"
cat <<EOF
  1. Start the server:
       cd "$SERVER_DIR"
       ./RageCoop.Server
     Look for 'Loaded 2 script(s)' in the console.

  2. Let friends connect (pick one):
     - Port forwarding: forward UDP port 4499 on your router and allow UDP 4499
       through your firewall (e.g. 'sudo ufw allow 4499/udp'), then share
       <your-public-ip>:4499.
     - Mesh VPN (no router config): install Tailscale or ZeroTier on everyone's
       machine and connect via <vpn-ip>:4499.
     - Connecting from the same PC as the server: 127.0.0.1:4499

  [SECURITY REMINDER - FRIENDS ONLY]
  Grand Coop V is built for private co-op sessions with trusted friends.
  There is no authentication, no anti-cheat, and no permission system --
  any connected player can claim Host, trigger sync/teleport events, or
  overwrite profiles by username. Keep <AnnounceSelf>false</AnnounceSelf>
  in Settings.xml and only share your IP/VPN with people you trust.
EOF
