# Getting started

This guide walks through the entire setup from a clean GTA V Legacy install —
first for every player (client setup), then for whoever runs the server, and
finally how to connect and troubleshoot common issues.

> [!WARNING]
> **Never launch GTA Online with ScriptHookV or RAGECOOP-V installed.** Only
> play Story Mode while these files are in your GTA V folder.

## 1. Client setup (everyone — Host and Partners)

Every player needs **GTA V Legacy (PC)** — GTA V Enhanced is not supported by
ScriptHookVDotNet3 or RAGECOOP-V. Friends joining do **not** need to download
Grand Coop V; the server streams it automatically on connect.

### Step 1 — Disable BattlEye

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

### Step 2 — Install ScriptHookV

1. Download [ScriptHookV](http://www.dev-c.com/gtav/scripthookv/).
2. Open the zip, go into the `bin/` folder, and copy **only these two files**
   into your main `Grand Theft Auto V/` folder (next to `GTA5.exe`):
   - `dinput8.dll`
   - `ScriptHookV.dll`
   *(Skip `NativeTrainer.asi`.)*

### Step 3 — Install ScriptHookVDotNet (v3.7.0 Nightly)

> [!IMPORTANT]
> Use the latest **v3.7.0 Nightly** release from
> [scripthookvdotnet/scripthookvdotnet-nightly](https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases).
> Older stable releases (like `v3.6.0`) will fail to load RAGECOOP-V on current
> GTA V Legacy builds.

1. Download `ScriptHookVDotNet-v3.7.0-nightly.*.zip`.
2. Extract these files into your main `Grand Theft Auto V/` folder (next to
   `GTA5.exe`):
   - `ScriptHookVDotNet.asi`
   - `ScriptHookVDotNet2.dll`
   - `ScriptHookVDotNet3.dll`
   - `ScriptHookVDotNet.ini`

### Step 4 — Install RAGECOOP-V Client

1. Download the latest **Client** zip from
   [RAGECOOP/RAGECOOP-V Releases](https://github.com/RAGECOOP/RAGECOOP-V/releases).
2. Create a `scripts/` folder inside `Grand Theft Auto V/` if it doesn't exist
   yet, and extract the `RageCoop/` folder inside it.

Your folder layout should look like this:

```text
Grand Theft Auto V/
├── GTA5.exe
├── dinput8.dll
├── ScriptHookV.dll
├── ScriptHookVDotNet.asi
├── ScriptHookVDotNet2.dll
├── ScriptHookVDotNet3.dll
├── ScriptHookVDotNet.ini
└── scripts/
    └── RageCoop/
        ├── Lidgren.Network.dll
        ├── RageCoop.Client.dll
        └── RageCoop.Core.dll
```

*(You do **not** need to install LemonUI separately — it is already bundled
inside `RageCoop.Client.dll`.)*

### Step 5 — Quick sanity check

Launch GTA V into **Story Mode** and press **`F9`**. If the RAGECOOP-V menu
opens in the top-left corner, your client install is ready.

---

## 2. Server setup (only one person)

Only the person hosting the server needs to download **Grand Coop V**.

### Step 1 — Set up RAGECOOP-V Server

1. Download the **Server** release from
   [RAGECOOP/RAGECOOP-V Releases](https://github.com/RAGECOOP/RAGECOOP-V/releases)
   for your OS (Windows or Linux, requires .NET 6 runtime).
2. Extract it into its own folder (for example `C:\ragecoop-server` or
   `~/ragecoop-server`).
3. Run `RageCoop.Server` once and close it so it generates `Settings.xml` and
   the `Resources/` folder.

### Step 2 — Install Grand Coop V

1. Download [**GrandCoopV-v1_0_1.zip**](https://github.com/BreadChaser/GrandCoopV/releases/latest).
2. Extract it directly into your RAGECOOP-V server folder so `Resources/`
   merges in place:
   ```text
   ragecoop-server/
   ├── RageCoop.Server
   ├── Settings.xml
   └── Resources/
       ├── Server/
       │   └── GrandCoopV/
       │       ├── GrandCoopV.Server.dll
       │       └── StoryCoopConfig.json   (created on first run)
       └── Client/
           └── GrandCoopV/
               └── GrandCoopV_Client_v1_0_1.dll
   ```

### Step 3 — Recommended `Settings.xml` values

Open the server's `Settings.xml` and check these settings. **`KickGodMode` and
`KickSpamming` should be `false`** — Grand Coop V protects Partners during
synced cutscenes and sends bursts of IPL/door state updates, which will trigger
false kicks if left enabled.

```xml
<Port>4499</Port>
<MaxPlayers>8</MaxPlayers>
<AnnounceSelf>false</AnnounceSelf>
<NpcStreamingDistance>500</NpcStreamingDistance>
<PlayerStreamingDistance>-1</PlayerStreamingDistance>
<WeatherTimeSync>true</WeatherTimeSync>
<UseP2P>false</UseP2P>
<KickGodMode>false</KickGodMode>
<KickSpamming>false</KickSpamming>
```

### Step 4 — Networking (so friends can connect)

Pick whichever is easiest for your group:

- **Port forwarding:** Forward **UDP port `4499`** on your router to the server
  PC's local IP, allow UDP `4499` through Windows Firewall / `ufw`, and give
  friends your public IP (`your-ip:4499`).
- **Mesh VPN (no router config):** Install [Tailscale](https://tailscale.com/),
  [ZeroTier](https://www.zerotier.com/), or Radmin VPN on everyone's PC and
  connect using the server's VPN IP (`100.x.x.x:4499`).

### Step 5 — Start the server

Start `RageCoop.Server`. In the console output you should see:

```text
Loaded 2 script(s)
[StoryCoopSync] ... Server active
```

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
4. Press **`F6`** to customize your GTA Online character, **`F7`** for the
   co-op menu (teleport, live host swap, sync controls), and **`F8`** to hop
   into the Host's car or request a synced Wingman ride.

---

## 4. Troubleshooting

If something doesn't load, check these four log files in order:

| File | What it tells you |
|---|---|
| `Grand Theft Auto V/asiloader.log` | Whether `dinput8.dll` and `ScriptHookVDotNet.asi` loaded at all. If this file is missing, BattlEye is still on or (on Linux) `WINEDLLOVERRIDES="dinput8=n,b"` is missing. |
| `Grand Theft Auto V/ScriptHookV.log` | Whether `ScriptHookV.dll` matches your GTA V Legacy game version. |
| `Grand Theft Auto V/ScriptHookVDotNet.log` | Whether `RageCoop.Client.dll` started. Look for `Started script RageCoop.Client.Main`. If it mentions an API version mismatch, update to the `v3.7.0` nightly build. |
| `Grand Theft Auto V/scripts/RageCoop/Data/RageCoop.Client.log` | Whether you connected to the server and loaded `GrandCoopV_Client_v1_0_1.dll`. |

### Common issues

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
  `HostUsername` in `Resources/Server/GrandCoopV/StoryCoopConfig.json`.
