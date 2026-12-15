# Troubleshooting

[Install](install.md) · [Host a server](hosting.md) · [Troubleshooting](troubleshooting.md) · [Back to README](../README.md)

If something doesn't load, check these four log files in order:

| File | What it tells you |
|---|---|
| `Grand Theft Auto V/asiloader.log` | Whether `dinput8.dll` and `ScriptHookVDotNet.asi` loaded at all. If this file is missing, BattlEye is still on or (on Linux) `WINEDLLOVERRIDES="dinput8=n,b"` is missing. |
| `Grand Theft Auto V/ScriptHookV.log` | Whether `ScriptHookV.dll` matches your GTA V Legacy game version. |
| `Grand Theft Auto V/ScriptHookVDotNet.log` | Whether `RageCoop.Client.dll` started. Look for `Started script RageCoop.Client.Main`. If it mentions an API version mismatch, update to the `v3.7.0` nightly build. |
| `Grand Theft Auto V/scripts/RageCoop/Data/RageCoop.Client.log` | Whether you connected to the server and loaded `GrandCoopV_Client_v1_0_1.dll`. |

### Common issues

- **"Unrecoverable fault - Please restart the game", even with no server
  running, or `ScriptHookVDotNet.log` shows "Method not found" for
  `PostTicker` or `SHVDN.NativeMemory.FindPattern`:** the problem is inside the
  RAGECOOP-V client, before Grand Coop V loads. Use a client marked "Yes" in [the client table](install.md#step-4--install-ragecoop-v-client).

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
