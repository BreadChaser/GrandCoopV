#!/usr/bin/env bash
set -euo pipefail

# Fetches SHA-256-verified upstream release assemblies (RAGECOOP-V, SHVDN3, LemonUI)
# into a local cache directory so CI and headless builds compile Server and Client
# without committing third-party binaries to git.

OUT_DIR="${1:-$(pwd)/.ci-refs}"
mkdir -p "$OUT_DIR/server" "$OUT_DIR/server-bin" "$OUT_DIR/gtav/scripts/RageCoop" "$OUT_DIR/lemon"

python3 - "$OUT_DIR" <<'PYEOF'
import hashlib, os, struct, sys, urllib.request, zipfile, zlib

out_dir = sys.argv[1]
cache_dir = os.path.join(out_dir, "_downloads")
os.makedirs(cache_dir, exist_ok=True)

ASSETS = {
    "rc_server": (
        "https://github.com/RAGECOOP/RAGECOOP-V/releases/download/1.5.4.7/RageCoop.Server-linux-x64.zip",
        "85cb91487993138f30f913ed2fe7bffbcc5c9e2f2c2b59eba91480ce1016fd8d",
    ),
    "rc_client": (
        "https://github.com/RAGECOOP/RAGECOOP-V/releases/download/1.5.4.7/RageCoop.Client.zip",
        "c88aa91a807ed5dcacd6b66786061569b9c521ab126991b184d92034deffd2e2",
    ),
    "shvdn": (
        "https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases/download/v3.7.0-nightly.211/ScriptHookVDotNet-v3.7.0-nightly.211.zip",
        "a084fee07d5a535eef793c24d94373ab3f6bfe3437121f295e36cdadae826d2d",
    ),
    "lemon": (
        "https://github.com/LemonUIbyLemon/LemonUI/releases/download/v2.2/LemonUI.zip",
        "ef95724eaa3389f02d44a4c87bd9b21e4626ebf34201167b0abeba84ef810ed6",
    ),
}

def download_verified(key):
    url, expected_sha = ASSETS[key]
    dest = os.path.join(cache_dir, key + ".zip")
    if os.path.exists(dest):
        actual = hashlib.sha256(open(dest, "rb").read()).hexdigest()
        if actual == expected_sha:
            return dest
    print(f"Downloading {key} from {url}...")
    req = urllib.request.Request(url, headers={"User-Agent": "GrandCoopV-CI"})
    with urllib.request.urlopen(req, timeout=60) as r:
        data = r.read()
    actual = hashlib.sha256(data).hexdigest()
    if actual != expected_sha:
        raise RuntimeError(f"SHA-256 mismatch for {key}: expected {expected_sha}, got {actual}")
    open(dest, "wb").write(data)
    return dest

def extract_dotnet_singlefile(bundle_bytes, targets, dest_dir):
    sig16 = bytes.fromhex("8b1202b96a612038727b930214d7a032")
    pos = bundle_bytes.rfind(sig16)
    if pos <= 8:
        raise RuntimeError("Could not locate .NET single-file bundle header")
    off = struct.unpack_from("<q", bundle_bytes, pos - 8)[0]
    major, minor, file_count = struct.unpack_from("<IIi", bundle_bytes, off)
    off += 12

    def read_str(buf, p):
        length = 0
        shift = 0
        while True:
            b = buf[p]
            p += 1
            length |= (b & 0x7F) << shift
            if not (b & 0x80):
                break
            shift += 7
        return buf[p : p + length].decode("utf-8"), p + length

    _, off = read_str(bundle_bytes, off)
    if major >= 2:
        off += 40
    found = set()
    for _ in range(file_count):
        f_off, f_size = struct.unpack_from("<qq", bundle_bytes, off)
        off += 16
        f_comp = 0
        if major >= 6:
            (f_comp,) = struct.unpack_from("<q", bundle_bytes, off)
            off += 8
        off += 1  # file type
        name, off = read_str(bundle_bytes, off)
        if name in targets:
            blob = zlib.decompress(bundle_bytes[f_off : f_off + f_comp]) if f_comp > 0 else bundle_bytes[f_off : f_off + f_size]
            open(os.path.join(dest_dir, name), "wb").write(blob)
            found.add(name)
    missing = set(targets) - found
    if missing:
        raise RuntimeError(f"Missing assemblies in RageCoop.Server bundle: {missing}")

srv_zip = download_verified("rc_server")
with zipfile.ZipFile(srv_zip) as zf:
    srv_bin_bytes = zf.read("RageCoop.Server")
    extract_dotnet_singlefile(srv_bin_bytes, {"RageCoop.Server.dll", "RageCoop.Core.dll"}, os.path.join(out_dir, "server"))
    srv_bin_path = os.path.join(out_dir, "server-bin", "RageCoop.Server")
    open(srv_bin_path, "wb").write(srv_bin_bytes)
    os.chmod(srv_bin_path, 0o755)

cli_zip = download_verified("rc_client")
with zipfile.ZipFile(cli_zip) as zf:
    for rel, dst in [
        ("RageCoop/RageCoop.Client.dll", os.path.join(out_dir, "gtav", "scripts", "RageCoop", "RageCoop.Client.dll")),
        ("RageCoop/RageCoop.Core.dll", os.path.join(out_dir, "gtav", "scripts", "RageCoop", "RageCoop.Core.dll")),
    ]:
        open(dst, "wb").write(zf.read(rel))

shvdn_zip = download_verified("shvdn")
with zipfile.ZipFile(shvdn_zip) as zf:
    open(os.path.join(out_dir, "gtav", "ScriptHookVDotNet3.dll"), "wb").write(zf.read("ScriptHookVDotNet3.dll"))

lemon_zip = download_verified("lemon")
with zipfile.ZipFile(lemon_zip) as zf:
    open(os.path.join(out_dir, "lemon", "LemonUI.SHVDN3.dll"), "wb").write(zf.read("SHVDN3/LemonUI.SHVDN3.dll"))

print("All pinned reference assemblies verified and extracted to", out_dir)
PYEOF
