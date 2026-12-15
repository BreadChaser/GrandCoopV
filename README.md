<h1 align="center">Grand Coop V</h1>

<p align="center"><b>Play GTA V Story Mode together over RAGECOOP-V, with any number of players.</b></p>

<p align="center">
  <a href="https://github.com/BreadChaser/GrandCoopV/releases/latest"><img src="https://img.shields.io/github/v/release/BreadChaser/GrandCoopV?include_prereleases&label=release" alt="Latest release"></a>
  <a href="https://github.com/BreadChaser/GrandCoopV/releases"><img src="https://img.shields.io/github/downloads/BreadChaser/GrandCoopV/total" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/platform-GTA%20V%20Legacy%20%7C%20RAGECOOP--V-2ea44f" alt="GTA V Legacy | RAGECOOP-V">
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="docs/getting-started.md">Guide</a> ·
  <a href="#controls">Controls</a> ·
  <a href="#features">Features</a> ·
  <a href="#configuration">Configuration</a> ·
  <a href="#known-issues">Known issues</a> ·
  <a href="#faq">FAQ</a> ·
  <a href="https://github.com/BreadChaser/GrandCoopV/issues/new">Report a problem</a>
</p>

<table>
  <tr>
    <td align="center"><img src="docs/screenshots/menu-f7.png" width="260" alt="Grand Coop V main co-op menu opened with F7"><br><sub>Co-op menu (F7)</sub></td>
    <td align="center"><img src="docs/screenshots/character-studio-f6.png" width="260" alt="Character Studio opened with F6 showing custom GTA Online presets"><br><sub>Character Studio (F6)</sub></td>
    <td align="center"><img src="docs/screenshots/prologue-north-yankton.png" width="260" alt="North Yankton Prologue bank heist running live"><br><sub>North Yankton Prologue</sub></td>
  </tr>
</table>

Grand Coop V turns GTA V's single-player campaign into a shared co-op session on
top of [RAGECOOP-V](https://github.com/RAGECOOP/RAGECOOP-V). One player acts as
the **Mission Host** running the story save, while any number of friends join as
**Co-op Partners** in the same world — with synced cutscenes, native story
dialogue, interiors, locked doors, mission blips, and a built-in GTA Online
Character Studio. Only the server installs the resource; friends receive the
client script automatically when they connect.

> [!WARNING]
> **Private co-op with trusted friends only — not for public servers.**
> Grand Coop V has **no authentication, no anti-cheat, and no permission
> system**. Any connected player can claim Host, trigger teleport, world, or
> cutscene sync events, or overwrite saved character profiles by username.
> Always keep `<AnnounceSelf>false</AnnounceSelf>` in `Settings.xml` and only
> share your server IP or VPN with people you trust.

All screenshots were taken in-game.

> [!NOTE]
> This was built and playtested with a buddy while playing through GTA V Story
> Mode together. It's fairly playable, but expect some jank — GTA V's campaign
> wasn't designed for multiplayer, and some scripted missions and upstream
> RAGECOOP-V quirks still show through. See [Known issues](#known-issues).
>
> I'm not sure how much I'll maintain this going forward, so pull requests and
> forks are more than welcome.

## Features

**Play the story together**
- **One Host, unlimited Partners**: the Host runs GTA V's native mission scripts
  from their own save while every Partner plays alongside them in a Clean World
  with duplicate traffic, cops, and conflicting mission triggers suppressed
- **Live host swap**: any player can claim the Host role (using their own save)
  or pass it to the next connected player right from the `F7` menu, with
  automatic failover if the Host disconnects
- **Mission sync**: active mission blips, waypoints, wanted level, weather,
  clock time, and enemy combat relationships stay aligned across every player
- **Prologue and North Yankton**: streams North Yankton IPLs and interiors so
  the opening heist plays cleanly together

**Cutscenes, dialogue, and interiors**
- **Native cutscenes**: detects active story cutscenes (including multi-branch section playback masks) on the Host and triggers the real in-engine cutscene for every Partner, restoring synced ped visibility automatically afterward
- **Story dialogue, phone calls, and subtitles**: reads active GTA V conversation lines and phone calls on the Host and plays the native voice lines, phone audio, and subtitles on Partners' clients
- **Interiors and IPLs**: tracks 247 curated story IPLs, automatically uncaps and pins mission interiors (such as the Recycling Plant, Foundry, Slaughterhouse, and Morgue) around the Host so Partners never fall through disabled floors, and loads or unloads IPLs as the story progresses
- **Mission props & explosions**: mirrors nearby Host mission props on Partners (relaying Partner hits back to the Host) and replays Host mission explosions and fires visually on Partners
- **Doors and gates**: syncs door lock states and open ratios around the Host so Partners never get stuck behind closed mission doors

**Your own GTA Online character, weapons, and apartments (Co-op Partners)**
- **Host stays Story Protagonist, Partners customize freely**: the Mission Host must play as Michael, Franklin, or Trevor so GTA V's Story Mode mission triggers and cutscenes work properly, while Co-op Partners can build their own custom `mp_m_freemode_01` or `mp_f_freemode_01` character in the **`F6` Character Studio**
- **Separate Partner weapon inventory**: Partners keep their own isolated co-op weapon loadout (with full Ammu-Nation attachments, tints, and automatic persistence) separate from both the Host's guns and their own single-player save
- **Personal Apartments, 2/6/10-Car Garages & Mechanic**: Partners can buy apartments, store custom modded vehicles per username on the server, and call their Mechanic from `F7`
- **Full appearance options**: parent heritage blend, hair, highlights, eyes, beards, eyebrows, makeup, lipstick, clothing layers, accessories, and props
- **Quick presets**: 5 male and 5 female outfits (*Street Boss*, *High Roller Suit*, *Tactical Heist*, *Biker Outlaw*, *Beach Casual*) plus a one-click randomizer
- **Saved per username**: profiles and personal garages save to the server as JSON, load automatically when you join as a Partner, and stay saved if you temporarily claim Host via `F7`
- **Story Protagonist mode**: Partners can switch back to Michael, Franklin, or Trevor at any time if they prefer

**Menus, sync stability, and getting around**
- **Mouse and keyboard UI**: both menus (`F7` Co-op Menu and `F6` Character Studio) are built on LemonUI to match RAGECOOP-V's own interface
- **Built-in sync stabilizer**: smooth on-foot walk/run/sprint locomotion bypass, responsive remote player ragdoll sync, weapon-matched melee animation sync, dynamic remote flashlight beams (`DRAW_SPOT_LIGHT`), orphaned floating-weapon cleanup, full vehicle-to-vehicle collisions, parked-vehicle launch clamps, headlight/brake-light anti-strobe, bicycle/bike seat locks, and distance-aware Clean World (Host-authoritative inside 550m and during missions, living traffic when roaming far away)
- **One-button ride along (`F8`)**: unlocks and hops into an open seat in the Host's vehicle; if the vehicle is full, the Host spawns a stationary, synced Wingman ride with clearance checks that seats you automatically
- **Optional live client hot-reload (dev builds only)**: compiled only with `-p:DefineConstants=GRANDCOOP_DEVTOOLS` and gated behind `AutoHotReloadClient` in `StoryCoopConfig.json` (absent from release client DLLs and off by default)
- **Quick travel**: teleport to your teammate or Host (`F11` or top-level `F7` item), summon all Partners (Host-only), or warp straight to the Host's active objective from `F7`

## Install

> [!NOTE]
> **Latest release:** **`v1.0.0`** (Protocol `56`). Grab the ready-to-extract zip from
> [**Releases**](https://github.com/BreadChaser/GrandCoopV/releases/latest) or run the one-step
> setup script in [`tools/`](tools/).

> [!IMPORTANT]
> **Server-side install only — clients do NOT install Grand Coop V.**
> Only the person running the RAGECOOP-V server downloads and installs Grand
> Coop V. Friends joining only need standard GTA V Legacy + RAGECOOP-V — when
> they connect, the server streams Grand Coop V to their game automatically.

**Server requirements:** [RAGECOOP-V Server Nightly (`1.5.12.x`)](https://github.com/RAGECOOP/RAGECOOP-V/releases/tag/nightly)
(.NET 6) + **Grand Coop V** (`Resources/`).

**Client requirements (base RAGECOOP-V only — no Grand Coop V files):** GTA V
Legacy (PC) with BattlEye disabled (`-nobattleye`),
[ScriptHookV](http://www.dev-c.com/gtav/scripthookv/),
[ScriptHookVDotNet v3.7.0 Nightly](https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases),
and the RAGECOOP-V `1.5.12.x` client from the
[Legacy dev-nightly release](https://github.com/Draythianna/RAGECOOP-V/releases/tag/Legacy)
(RageCoop+ also works; the official nightly and 1.5.4.7 clients do not start on the current game update, see the getting-started table).

For the full walkthrough (Windows & Linux/Proton launch options, exact folder
layout, `Settings.xml` flags, port forwarding, and log troubleshooting), see
the **[Getting started guide](docs/getting-started.md)**.

### Quick setup (automatic)

Interactive setup scripts live in [`tools/`](tools/) and fetch the latest
official GitHub releases directly — no third-party binaries bundled.

- **Server host (only one person installs Grand Coop V):**
  - **Windows:** Double-click `tools/setup-server.bat` (or run `.\tools\setup-server.ps1` in PowerShell).
  - **Linux:** Run `./tools/setup-server.sh`.
  - Downloads the latest RAGECOOP-V Server, installs Grand Coop V's
    `Resources/`, and writes ready-to-use friends-only `Settings.xml` and
    `StoryCoopConfig.json` configs from [`server-template/`](server-template/)
    without overwriting existing configs.
- **Optional base RAGECOOP-V client helper (for friends who don't have RAGECOOP-V yet):**
  - **Windows:** Double-click `tools/setup-client.bat` (or run `.\tools\setup-client.ps1` in PowerShell).
  - **Linux / SteamOS:** Run `./tools/setup-client.sh`.
  - This does **not** install Grand Coop V on the client — it just automates
    installing base ScriptHookVDotNet v3.7.0 Nightly and RAGECOOP-V Client,
    guides dropping `dinput8.dll` + `ScriptHookV.dll` from
    [ScriptHookV](http://www.dev-c.com/gtav/scripthookv/), and runs a file
    checklist. If you already have RAGECOOP-V working, skip this completely.

### Manual install

**Server host (the only place Grand Coop V is installed)**

1. Download the latest release zip from
   [**GrandCoopV Releases**](https://github.com/BreadChaser/GrandCoopV/releases/latest).
2. Extract `Resources/` directly into your RAGECOOP-V server folder so you have:
   - `Resources/Server/GrandCoopV/GrandCoopV.dll` (plus `GrandCoopV.Core.dll` and `GrandCoopV.Protocol.dll`)
   - `Resources/Client/GrandCoopV/GrandCoopV_Client_v1_0_0.dll`
3. Copy [`server-template/Settings.xml`](server-template/Settings.xml) into your
   server folder (or verify `<AnnounceSelf>false</AnnounceSelf>`,
   `<KickGodMode>false</KickGodMode>`, and `<KickSpamming>false</KickSpamming>`
   in your existing `Settings.xml` so Partners aren't kicked during synced
   cutscenes).
4. Start (or restart) `RageCoop.Server`. The console should report
   `Loaded 2 script(s)` (`StoryCoopSyncServer` and `CharacterProfileServer`).
5. On first run, `Resources/Server/data/GrandCoopV/StoryCoopConfig.json` is
   created automatically (or copy
   [`server-template/StoryCoopConfig.json`](server-template/StoryCoopConfig.json)).
   Upgrading from `StoryCoopSync` or `v1.0.3-beta`? See the
   [Upgrade checklist](docs/getting-started.md#upgrading-from-storycoopsync-or-v103-beta).

**Players joining (nothing from Grand Coop V to install)**

Clients do **not** download or install Grand Coop V. As long as you have base
RAGECOOP-V working in GTA V Legacy (see the
[client setup steps](docs/getting-started.md#1-client-setup-base-ragecoop-v-only--no-grand-coop-v-files)
if you need help installing RAGECOOP-V), just launch Story Mode, press `F9` to
connect, and the server sends Grand Coop V automatically.

## Configuration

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

## Controls

| Key | Action |
|---|---|
| `F7` | Open or close the Grand Coop V menu (mouse + keyboard) |
| `F6` | Open or close the GTA Online Character Studio (Co-op Partners only; mouse + keyboard) |
| `F8` | Hop into an open seat in the Host's vehicle, or request a synced Wingman ride |
| `F9` | RAGECOOP-V's built-in connection menu |
| `Shift+F10` | Kill self to trigger Mission Failed / checkpoint retry if soft-locked |
| `F11` | Teleport to the Host / connected buddy |
| `Shift+F11` | Emergency unfreeze / restore player control |
| `Arrow keys` / `Enter` / `Backspace` | Navigate menus, confirm, or go back |
| `Mouse` | Point, scroll, left-click to select, right-click to go back |

## Known issues

- Over high-latency connections (>250 ms), fast bumper-to-bumper collisions
  between two player-driven vehicles can still show slight rubberbanding due to
  RAGECOOP-V's 30 ms client-authoritative vehicle updates.
- Rapid hipfire shooting on remote players can look choppier than aimed
  shooting because upstream RAGECOOP-V interrupts non-aimed shooting animations
  between sync ticks.
- Ambient traffic cars that spawn within 2 meters of another vehicle can still
  be skipped by upstream RAGECOOP-V's overlap check (Wingman rides avoid this).
- Some heavily scripted mission vehicles (forced turret seats, tow chains, or
  single-seat chases) will not accept extra passengers; press `F8` to grab a
  synced Wingman ride instead.
- GTA V Story Mode missions only execute their script logic on the Host's game;
  Partners can fight enemies, drive alongside, and watch cutscenes, while the
  Host triggers yellow mission markers and character-switch prompts.
- Switching the Host mid-mission resets the active mission state for the new
  Host's save; swap hosts in free-roam between missions for the cleanest
  handoff.
- Only GTA V Legacy is supported (RAGECOOP-V and ScriptHookVDotNet3 do not run
  on GTA V Enhanced).

Found something else? [Open an issue](https://github.com/BreadChaser/GrandCoopV/issues/new)
with your `RageCoop.Server` log and `ScriptHookVDotNet.log` if you can.

## FAQ

**How many players can join?**
There is no hardcoded player cap — it is built to scale to whatever your
RAGECOOP-V server `MaxPlayers` is set to, with one active Host and everyone
else playing as Partners. That said, it has only been playtested live with 2
players so far.

**Do clients / friends need to download or install Grand Coop V?**
No — **Grand Coop V is server-only**. Only the person running `RageCoop.Server`
installs Grand Coop V. Players joining only need base GTA V Legacy + RAGECOOP-V,
and the server streams the Grand Coop V client script automatically when they
connect. (The `setup-client` script in `tools/` is just an optional helper for
installing base RAGECOOP-V if your friends don't already have it.)

**Can the Mission Host use a custom GTA Online character?**
No. GTA V's Story Mode mission scripts require the Mission Host to play as
Michael, Franklin, or Trevor so mission triggers, cutscenes, and protagonist
switches work. Custom GTA Online characters (`F6`) are for Co-op Partners — if
you claim Host live via `F7`, Grand Coop V switches you back to a Story
Protagonist automatically and restores your saved Online character whenever you
switch back to Partner.

**Will this overwrite my Story Mode saves?**
Grand Coop V never writes Story Mode cash stats while you play as a Partner. Partners share a single server-tracked co-op wallet anchored to the Host's Story Mode balance, and Partner shop purchases wait for server approval before granting items. Partners also keep a separate co-op weapon loadout (stored in `%LOCALAPPDATA%\GrandCoopV\partner-coop-loadout.dat`) isolated from both the Host and their single-player save. `PartnerSaveGuard` snapshots your starting protagonist model, cash, and every owned weapon (including DLC weapons, tints, and attachments) on join and applies a diff-only restore on disconnect or Host swap. While connected as a Partner, a SHA-256-verified crash-recovery snapshot is kept at `%LOCALAPPDATA%\GrandCoopV\partner-baseline.dat` and refreshed with a 60-second playtime heartbeat. Because GTA V's built-in autosave can still run during a crash, keeping a manual backup save slot is still recommended.

**Can we switch whose save file we're playing on without restarting the server?**
Yes. Open `F7` and pick **Claim Host Role (Use My Save)** as a Partner, or
**Pass Host To Next Player** as the Host.

**Where are my GTA Online character outfits saved?**
On the server in the resource's data folder (`Resources/Server/data/GrandCoopV/profiles/<slug>_<hash>.json`).
Whenever you reconnect with the same RAGECOOP-V username, your character loads
automatically and syncs to everyone else.

## Architecture and verification

- Code map and layer rules: [docs/architecture.md](docs/architecture.md)
- `v1.0.4-beta` verification record (reproducible CI hashes, real-server wire suite, single-PC live GTA V verification; 2-human-PC mission playtest and native Windows `.ps1` runs still pending before stable `v1.0.4`): [docs/verification/v1.0.4.md](docs/verification/v1.0.4.md)
- Prior 2-player live playtest record (`v1.0.3` / `v53`): [docs/verification/v1.0.3-live.md](docs/verification/v1.0.3-live.md)
- Automated test & invariant check script: `bash scripts/check.sh`
- Real-server multi-peer wire integration test: `bash scripts/wire-test-server.sh`

## Building from source

Server and test builds target `.NET 6.0` (Docker or local `dotnet` SDK) against
`RageCoop.Server.dll` and `RageCoop.Core.dll`. Client builds target
`.NET Framework 4.8` against `ScriptHookVDotNet3.dll`, `RageCoop.Client.dll`,
`RageCoop.Core.dll`, and `LemonUI.SHVDN3.dll`.

```bash
git clone https://github.com/BreadChaser/GrandCoopV.git
cd GrandCoopV

GTAV_DIR="/path/to/Grand Theft Auto V" \
SERVER_REFS_DIR="/path/to/ragecoop-server-dlls" \
LEMONUI_DLL="/path/to/LemonUI.SHVDN3.dll" \
./build.sh
```

The packaged resource lands in `dist/GrandCoopV-v1_0_0.zip` (versioned from
`Version.props`). On Windows, you can also open
`src/GrandCoopV.Server/GrandCoopV.Server.csproj`,
`src/GrandCoopV.Client/GrandCoopV.Client.csproj`, and
`tests/GrandCoopV.Tests/GrandCoopV.Tests.csproj` directly with `dotnet build`
or Visual Studio.

## Credits and license

- **BreadChaser**: Grand Coop V
- [RAGECOOP-V](https://github.com/RAGECOOP/RAGECOOP-V): multiplayer framework
  and resource loader
- [ScriptHookV](http://www.dev-c.com/gtav/scripthookv/) and
  [ScriptHookVDotNet](https://github.com/scripthookvdotnet/scripthookvdotnet):
  GTA V native scripting runtime
- [LemonUI](https://github.com/LemonUIbyLemon/LemonUI): native GTA V menu UI
  framework
- [DurtyFree/gta-v-data-dumps](https://github.com/DurtyFree/gta-v-data-dumps):
  IPL and cutscene reference data

Grand Coop V is licensed under the [MIT License](LICENSE). It is not affiliated
with Rockstar Games, Take-Two Interactive, or the RAGECOOP team.
