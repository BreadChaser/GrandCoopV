# Host a server

[Install](install.md) · [Host a server](hosting.md) · [Troubleshooting](troubleshooting.md) · [Back to README](../README.md)

Only one person, the Host, installs Grand Coop V on a RAGECOOP-V server.

> [!WARNING]
> **Private co-op with trusted friends only — not for public servers.**
> Grand Coop V has **no authentication, no anti-cheat, and no permission
> system**. Any connected player can claim Host, trigger teleport, world, or
> cutscene sync events, or overwrite saved character profiles by username.
> Always keep `<AnnounceSelf>false</AnnounceSelf>` in `Settings.xml` and only
> share your server IP or VPN with people you trust.

## Set up the server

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
               └── GrandCoopV_Client_v1_0_2.dll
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
[GrandCoopV] Server v1.0.2 (proto 56) active | DataDir='.../Resources/Server/data/GrandCoopV' ...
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

## Server options

`Resources/Server/data/GrandCoopV/StoryCoopConfig.json` is generated on first launch:

| Key | Default | What it does |
|---|---|---|
| `HostUsername` | `""` | Always assign this username as Host when they connect. Leave empty for automatic host selection. |
| `PreferLocalhostHost` | `true` | Prefer a client connecting from `127.0.0.1` when choosing the initial Host. |
| `AutoAssignFirstHost` | `true` | Assign the first player who joins as Host, and promote the next player if the Host leaves. |
| `AllowLiveHostSwap` | `true` | Allow players to claim or pass the Host role live from the `F7` menu. |
| `AutoHotReloadClient` | `false` | Optional developer feature (requires a `GRANDCOOP_DEVTOOLS` client build): watch `Resources/Client/GrandCoopV/` for updates to `ClientDllName` (or `GrandCoopV_Client_v1_0_2.dll`) and push SHA-256-verified live reloads without restarting `RageCoop.Server`. |
| `ClientDllName` | `""` | Explicit client DLL filename for hot-reload. Leave empty to use the canonical versioned client DLL. |
| `EnableDebugSnapshots` | `false` | Optional developer feature (requires a `GRANDCOOP_DEVTOOLS` client build): store bounded side-by-side sync diagnostics under `Resources/Server/data/GrandCoopV/debug-snapshots/` (max 40 files). |
| `DebugTelemetry` | `false` | Print verbose `[TELEM:*]` sync logs to the server console for troubleshooting. |

Saved player character appearance profiles are stored atomically in the resource's data folder
(`Resources/Server/data/GrandCoopV/profiles/<slug>_<hash>.json`), with automatic
one-time migration from legacy `StoryCoopSync/` config and profile folders.
