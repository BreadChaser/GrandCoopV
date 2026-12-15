# Install (every player)

[Install](install.md) · [Host a server](hosting.md) · [Troubleshooting](troubleshooting.md) · [Back to README](../README.md)

Every player needs GTA V Legacy with RAGECOOP-V. You never install Grand Coop V
yourself: the server sends it when you join. Only the Host also sets up a
[server](hosting.md).

## Set up GTA V and RAGECOOP-V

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

## Joining and playing together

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
