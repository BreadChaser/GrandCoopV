# Getting started

This guide walks through the entire setup from a clean GTA V Legacy install —
first for every player (client setup), then for whoever runs the server, and
finally how to connect and troubleshoot common issues.

> [!WARNING]
> **Private co-op with trusted friends only — not for public servers.**
> Grand Coop V has **no authentication, no anti-cheat, and no permission
> system**. Any connected player can claim Host, trigger teleport, world, or
> cutscene sync events, or overwrite saved character profiles by username.
> Always keep `<AnnounceSelf>false</AnnounceSelf>` in `Settings.xml` and only
> share your server IP or VPN with people you trust.

> [!IMPORTANT]
> **Grand Coop V is installed on the server ONLY — clients do NOT install it.**
> If a player already has base RAGECOOP-V working in GTA V Legacy, they don't
> need to download anything from this repo at all; the server streams Grand Coop
> V automatically when they connect. Section 1 below is only for getting base
> RAGECOOP-V installed on a fresh GTA V Legacy PC.

## 1. Client setup (base RAGECOOP-V only — no Grand Coop V files)

Every player needs **GTA V Legacy (PC)** — GTA V Enhanced is not supported by
ScriptHookVDotNet3 or RAGECOOP-V. You do **not** install Grand Coop V on
clients; the server sends it automatically on connect.

> [!WARNING]
> **Never launch GTA Online with ScriptHookV or RAGECOOP-V installed.** Only
> play Story Mode while these files are in your GTA V folder.

### Quick setup (optional base RAGECOOP-V helper)

If you don't already have RAGECOOP-V installed, you can run the helper script
from `tools/` to install base ScriptHookVDotNet v3.7.0 Nightly and RAGECOOP-V
Client automatically (it does **not** install Grand Coop V on your client):

- **Windows:** Double-click `tools/setup-client.bat` (or run
  `.\tools\setup-client.ps1` in PowerShell).
- **Linux / SteamOS / Steam Deck:** Run:
  ```bash
  ./tools/setup-client.sh
  ```

The script auto-detects your GTA V Legacy folder (and warns if only GTA V
Enhanced is installed), downloads the latest official GitHub releases, tells you
which 2 files from [ScriptHookV](http://www.dev-c.com/gtav/scripthookv/)
(`dinput8.dll` and `ScriptHookV.dll`) to drop into your GTA V folder, prints the
BattlEye / Proton launch options, and runs a final `[OK]` / `[MISSING]` file
checklist.

Once all checks are `[OK]` and BattlEye is disabled (see Step 1 below), jump to
[Step 5 — Quick sanity check](#step-5--quick-sanity-check).

### Manual client setup

#### Step 1 — Disable BattlEye

Rockstar added BattlEye anti-cheat to GTA V Legacy, which blocks ScriptHookV
from loading.

- **Rockstar Games Launcher:** Open **Settings → General** and uncheck
  **BattlEye**.
- **Steam (Windows):** Right-click *Grand Theft Auto V Legacy* → **Properties →
  Launch Options** and add:
  ```text
  -nobattleye
  ```
- **Steam (Linux / SteamOS / Proton):** Use this launch option so Wine loads
  ScriptHookV's `dinput8.dll`:
  ```text
  WINEDLLOVERRIDES="dinput8=n,b" %command% -nobattleye
  ```

#### Step 2 — Install ScriptHookV

1. Download [ScriptHookV](http://www.dev-c.com/gtav/scripthookv/).
2. Open the zip, go into the `bin/` folder, and copy **only these two files**
   into your main `Grand Theft Auto V/` folder (next to `GTA5.exe`):
   - `dinput8.dll`
   - `ScriptHookV.dll`
   *(Skip `NativeTrainer.asi`.)*

#### Step 3 — Install ScriptHookVDotNet (v3.7.0 Nightly)

> [!IMPORTANT]
> Use the latest **v3.7.0 Nightly** release from
> [scripthookvdotnet/scripthookvdotnet-nightly](https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases).
> Older stable releases (like `v3.6.0`) will fail to load RAGECOOP-V on current
> GTA V Legacy builds.

1. Download `ScriptHookVDotNet-v3.7.0-nightly.*.zip`.
2. Extract all root `.asi`, `.dll`, and `.ini` files into your main
   `Grand Theft Auto V/` folder (next to `GTA5.exe`):
   - `ScriptHookVDotNet-Loader.asi` *(or `ScriptHookVDotNet.asi` on older builds)*
   - `ScriptHookVDotNet.dll` *(paired with `ScriptHookVDotNet-Loader.asi`)*
   - `ScriptHookVDotNet2.dll`
   - `ScriptHookVDotNet3.dll`
   - `ScriptHookVDotNet.ini`

#### Step 4 — Install RAGECOOP-V Client

1. Download the **Legacy dev-nightly** client
   (`Legacy_RageCOOP-V-dev-nightly-*.zip`) from the
   [Draythianna/RAGECOOP-V Legacy release](https://github.com/Draythianna/RAGECOOP-V/releases/tag/Legacy).
   This is the client Grand Coop V is played and tested with. It is the
   official `1.5.12.x` client plus fixes for current ScriptHookVDotNet builds
   and game updates.

   RAGECOOP-V clients on GTA V Legacy `1.0.3889` (tested 2026-12-15):

   | Client | Works | Notes |
   |---|---|---|
   | Legacy dev-nightly (above) | Yes | ScriptHookVDotNet nightly `.188` and `.219`. Use the official nightly server. |
   | [RageCoop+](https://www.gta5-mods.com/scripts/ragecoop) 1.1 | Yes | ScriptHookVDotNet nightly `.219`. Use the RageCoop+ server. Its installer adds the menu text files. |
   | Official [nightly](https://github.com/RAGECOOP/RAGECOOP-V/releases/tag/nightly) `1.5.12.15` | No | Built for an older ScriptHookVDotNet nightly: its main script does not start (`PostTicker` "Method not found" in `ScriptHookVDotNet.log`). |
   | Official `1.5.4.7` | No | Needs ScriptHookVDotNet `3.6.0`, which does not start on game `1.0.3889`. |

   Grand Coop V itself loads on all four, so the last two work again once they
   are updated for the current game.
2. Create a `scripts/` folder inside `Grand Theft Auto V/` if it doesn't exist
   yet, and extract the `RageCoop/` folder inside it (in the Legacy zip it is
   under `Client/Scripts/RageCoop/`).

Your folder layout should look like this:

```text
Grand Theft Auto V/
├── GTA5.exe
├── dinput8.dll
├── ScriptHookV.dll
├── ScriptHookVDotNet-Loader.asi
├── ScriptHookVDotNet.dll
├── ScriptHookVDotNet2.dll
├── ScriptHookVDotNet3.dll
├── ScriptHookVDotNet.ini
└── scripts/
    └── RageCoop/
        ├── RageCoop.Client.dll
        ├── RageCoop.Core.dll
        └── (bundled dependency DLLs from the zip)
```

*(You do **not** need to install LemonUI separately — it is already bundled
inside `RageCoop.Client.dll`.)*

#### Step 5 — Quick sanity check

Launch GTA V into **Story Mode** and press **`F9`**. If the RAGECOOP-V menu
opens in the top-left corner, your client install is ready.

---

## 2. Server setup (only one person)

Only the person hosting the server needs to download **Grand Coop V**.

### Quick setup (automatic)

Run the server setup script from `tools/` to build a ready-to-run friends-only
server folder:

- **Windows:** Double-click `tools/setup-server.bat` (or run
  `.\tools\setup-server.ps1` in PowerShell).
- **Linux:** Run:
  ```bash
  ./tools/setup-server.sh
  ```

The script asks where to place the server (default `./grandcoopv-server`),
downloads the latest RAGECOOP-V Server for your OS, installs Grand Coop V's
`Resources/` (using the local release folder if present, or downloading the
latest GitHub release), and writes friends-only `Settings.xml` and
`StoryCoopConfig.json` templates without overwriting existing configs.

After the script finishes, skip to
[Step 4 — Networking](#step-4--networking-so-friends-can-connect) and
[Step 5 — Start the server](#step-5--start-the-server).

### Manual server setup

#### Step 1 — Set up RAGECOOP-V Server

1. Download the **Nightly (`1.5.12.x`) Server** zip from
   [RAGECOOP/RAGECOOP-V Nightly](https://github.com/RAGECOOP/RAGECOOP-V/releases/tag/nightly)
   for your OS (`RageCoop.Server-win-x64.zip` or `RageCoop.Server-linux-x64.zip`).
   If your group plays on RageCoop+, use the server from the RageCoop+ download
   instead: client and server must come from the same RAGECOOP-V family.
2. Extract it into its own folder (for example `C:\grandcoopv-server` or
   `~/grandcoopv-server`). On Linux, run `chmod +x RageCoop.Server`.
3. Copy [`server-template/Settings.xml`](../server-template/Settings.xml) into
   that folder (or run `RageCoop.Server` once and edit the generated
   `Settings.xml`).

#### Step 2 — Install Grand Coop V

1. Download the latest release zip from
   [**GrandCoopV Releases**](https://github.com/BreadChaser/GrandCoopV/releases/latest).
2. Extract it directly into your RAGECOOP-V server folder so `Resources/`
   merges in place:
   ```text
   grandcoopv-server/
   ├── RageCoop.Server
   ├── Settings.xml
   └── Resources/
       ├── Server/
       │   ├── GrandCoopV/
       │   │   ├── GrandCoopV.dll
       │   │   ├── GrandCoopV.Core.dll
       │   │   └── GrandCoopV.Protocol.dll
       │   └── data/
       │       └── GrandCoopV/
       │           ├── StoryCoopConfig.json   (from server-template/ or created on first run)
       │           └── profiles/              (saved Partner appearance profiles)
       └── Client/
           └── GrandCoopV/
               └── GrandCoopV_Client_v1_0_0.dll
   ```

#### Step 3 — Recommended `Settings.xml` values

Ready-to-use templates live in
[`server-template/Settings.xml`](../server-template/Settings.xml) and
[`server-template/StoryCoopConfig.json`](../server-template/StoryCoopConfig.json).
If you edited your own `Settings.xml`, check these values — **`AnnounceSelf`
must stay `false`** (private friends-only server), and **`KickGodMode` and
`KickSpamming` should be `false`** so Partners aren't kicked during synced
cutscenes or IPL/door state bursts:

```xml
<Port>4499</Port>
<MaxPlayers>8</MaxPlayers>
<Name>Grand Coop V Server</Name>
<AnnounceSelf>false</AnnounceSelf>
<NpcStreamingDistance>500</NpcStreamingDistance>
<PlayerStreamingDistance>-1</PlayerStreamingDistance>
<WeatherTimeSync>true</WeatherTimeSync>
<UseP2P>false</UseP2P>
<AutoUpdate>false</AutoUpdate>
<KickGodMode>false</KickGodMode>
<KickSpamming>false</KickSpamming>
```

#### Step 4 — Networking (so friends can connect)

Pick whichever is easiest for your group:

- **Port forwarding:** Forward **UDP port `4499`** on your router to the server
  PC's local IP, allow UDP `4499` through Windows Firewall / `ufw`, and give
  friends your public IP (`your-ip:4499`).
- **Mesh VPN (no router config):** Install [Tailscale](https://tailscale.com/),
  [ZeroTier](https://www.zerotier.com/), or Radmin VPN on everyone's PC and
  connect using the server's VPN IP (`100.x.x.x:4499`).

#### Step 5 — Start the server

Start `RageCoop.Server`. In the console output you should see:

```text
Loaded 2 script(s)
[GrandCoopV] Server v1.0.0 (proto 56) active | DataDir='.../Resources/Server/data/GrandCoopV' ...
```

### Upgrading from `StoryCoopSync` or `v1.0.3-beta`

If your server previously ran the legacy `StoryCoopSync` resource or `v1.0.3-beta`, follow this exact order so your existing config and profiles migrate before you remove the old resource:

1. Stop `RageCoop.Server`.
2. Extract the new `GrandCoopV` release `Resources/` into the server folder (leaving `Resources/Server/StoryCoopSync/` temporarily in place so the migration can read it).
3. Start `RageCoop.Server` once (**do not let any players connect during this one-time migration boot**) and confirm the console logs:
   - `Migrated legacy config from '.../StoryCoopSync/StoryCoopConfig.json' -> '.../Resources/Server/data/GrandCoopV/StoryCoopConfig.json'`
   - `Migrated N legacy profile(s) into '.../Resources/Server/data/GrandCoopV/profiles'`
4. Stop `RageCoop.Server`, then remove the old resource directories and leftovers so two co-op mods do not run side by side:
   - Delete `Resources/Server/StoryCoopSync/`
   - Delete `Resources/Client/StoryCoopSync/` and any cached `Resources/Temp/Client/StoryCoopSync.res`
   - Delete any legacy `snapshots/` directory in the server root left over from `v1.0.3-beta` default-on captures.
5. Start `RageCoop.Server` again — only `GrandCoopV` will load and stream to players.

---

## 3. Joining and playing together

1. Load into **Story Mode** on your save file.
   - Whoever is playing as **Mission Host** should load the story save you want
     to play through (Prologue, Los Santos, or any mission checkpoint).
   - Partners can load any Story Mode save — Grand Coop V will not overwrite it.
2. Press **`F9`** to open RAGECOOP-V:
   - Set a **Username** (keep the same username every session so your custom
     `F6` GTA Online character reloads automatically).
   - Enter the server address:
     - On the same PC as the server: `127.0.0.1:4499`
     - Friends joining remotely: `<server-ip>:4499`
   - Click **Connect**.
3. Wait a second for RAGECOOP-V to download and start the client script. You'll
   see a notification showing your role (`HOST` or `PARTNER`).
4. Press **`F6`** (Co-op Partners only) to customize your GTA Online character
   — the Mission Host stays as Michael, Franklin, or Trevor so Story Mode
   missions trigger properly. Press **`F7`** for the co-op menu (teleport, live
   host swap, sync controls), and **`F8`** to hop into the Host's car or request
   a synced Wingman ride.

---

## 4. Troubleshooting

If something doesn't load, check these four log files in order:

| File | What it tells you |
|---|---|
| `Grand Theft Auto V/asiloader.log` | Whether `dinput8.dll` and `ScriptHookVDotNet.asi` loaded at all. If this file is missing, BattlEye is still on or (on Linux) `WINEDLLOVERRIDES="dinput8=n,b"` is missing. |
| `Grand Theft Auto V/ScriptHookV.log` | Whether `ScriptHookV.dll` matches your GTA V Legacy game version. |
| `Grand Theft Auto V/ScriptHookVDotNet.log` | Whether `RageCoop.Client.dll` started. Look for `Started script RageCoop.Client.Main`. If it mentions an API version mismatch, update to the `v3.7.0` nightly build. |
| `Grand Theft Auto V/scripts/RageCoop/Data/RageCoop.Client.log` | Whether you connected to the server and loaded `GrandCoopV_Client_v1_0_0.dll`. |

### Common issues

- **"Unrecoverable fault - Please restart the game", even with no server
  running, or `ScriptHookVDotNet.log` shows "Method not found" for
  `PostTicker` or `SHVDN.NativeMemory.FindPattern`:** the problem is inside the
  RAGECOOP-V client, before Grand Coop V loads. Use a client marked "Yes" in
  Step 4.

- **`F9` does nothing in-game:** Check `asiloader.log` first. On Windows, make
  sure BattlEye is disabled in Rockstar Games Launcher and `-nobattleye` is set.
  On Linux/Proton, make sure `WINEDLLOVERRIDES="dinput8=n,b" %command% -nobattleye`
  is in Steam Launch Options. Also verify `dinput8.dll` is in the main GTA V
  folder, not `scripts/`.
- **`RageCoop.Client.dll` failed to load in `ScriptHookVDotNet.log`:** You
  likely installed ScriptHookVDotNet `v3.6.0` instead of the `v3.7.0` nightly,
  or `RageCoop.Client.dll` wasn't placed inside `scripts/RageCoop/`.
- **Can connect locally (`127.0.0.1:4499`), but friends time out:** Make sure
  you forwarded **UDP** (not just TCP) port `4499`, allowed `RageCoop.Server`
  through your OS firewall, and set `<UseP2P>false</UseP2P>` in `Settings.xml`.
- **Friends get kicked during cutscenes:** Set `<KickGodMode>false</KickGodMode>`
  and `<KickSpamming>false</KickSpamming>` in the server's `Settings.xml` and
  restart the server.
- **Wrong player got assigned Host:** Either open **`F7`** and click **Claim
  Host Role (Use My Save)** / **Pass Host To Next Player**, or set
  `HostUsername` in `Resources/Server/data/GrandCoopV/StoryCoopConfig.json`.
- **Partner crash-recovery file (`partner-baseline.dat`):** While connected as a
  Partner, Grand Coop V writes a SHA-256-verified snapshot of your starting
  protagonist and weapons to `%LOCALAPPDATA%\GrandCoopV\partner-baseline.dat`
  (tagged with your active Story save fingerprint and UTC timestamp). It is
  deleted automatically when you disconnect cleanly or swap to Host, and
  automatically discarded if stale (>4 hours) or if you loaded a different Story
  save. It is always safe to delete manually while disconnected.

## 5. Server options

`Resources/Server/data/GrandCoopV/StoryCoopConfig.json` is generated on first launch:

| Key | Default | What it does |
|---|---|---|
| `HostUsername` | `""` | Always assign this username as Host when they connect. Leave empty for automatic host selection. |
| `PreferLocalhostHost` | `true` | Prefer a client connecting from `127.0.0.1` when choosing the initial Host. |
| `AutoAssignFirstHost` | `true` | Assign the first player who joins as Host, and promote the next player if the Host leaves. |
| `AllowLiveHostSwap` | `true` | Allow players to claim or pass the Host role live from the `F7` menu. |
| `AutoHotReloadClient` | `false` | Optional developer feature (requires a `GRANDCOOP_DEVTOOLS` client build): watch `Resources/Client/GrandCoopV/` for updates to `ClientDllName` (or `GrandCoopV_Client_v1_0_0.dll`) and push SHA-256-verified live reloads without restarting `RageCoop.Server`. |
| `ClientDllName` | `""` | Explicit client DLL filename for hot-reload. Leave empty to use the canonical versioned client DLL. |
| `EnableDebugSnapshots` | `false` | Optional developer feature (requires a `GRANDCOOP_DEVTOOLS` client build): store bounded side-by-side sync diagnostics under `Resources/Server/data/GrandCoopV/debug-snapshots/` (max 40 files). |
| `DebugTelemetry` | `false` | Print verbose `[TELEM:*]` sync logs to the server console for troubleshooting. |

Saved player character appearance profiles are stored atomically in the resource's data folder
(`Resources/Server/data/GrandCoopV/profiles/<slug>_<hash>.json`), with automatic
one-time migration from legacy `StoryCoopSync/` config and profile folders.
