<h1 align="center">Grand Coop V</h1>

<p align="center"><b>Play GTA V Story Mode with your friends.</b></p>

<p align="center">
  <a href="https://github.com/BreadChaser/GrandCoopV/releases/latest"><img src="https://img.shields.io/github/v/release/BreadChaser/GrandCoopV?include_prereleases&label=release" alt="Latest release"></a>
  <a href="https://github.com/BreadChaser/GrandCoopV/releases"><img src="https://img.shields.io/github/downloads/BreadChaser/GrandCoopV/total" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/platform-GTA%20V%20Legacy-2ea44f" alt="GTA V Legacy">
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="docs/install.md">Guide</a> ·
  <a href="#controls">Controls</a> ·
  <a href="#faq">FAQ</a> ·
  <a href="https://github.com/BreadChaser/GrandCoopV/issues/new">Report a problem</a>
</p>

<table>
  <tr>
    <td align="center"><img src="docs/screenshots/coop-menu.jpg" width="200" alt="The co-op menu, opened with F7, at Vespucci Beach"><br><sub>Co-op menu</sub></td>
    <td align="center"><img src="docs/screenshots/character-studio.jpg" width="200" alt="Character Studio, opened with F6, with a teammate driving by"><br><sub>Character Studio</sub></td>
    <td align="center"><img src="docs/screenshots/online-character.jpg" width="200" alt="A GTA Online character in a suit, with the co-op status bar"><br><sub>Your own character</sub></td>
    <td align="center"><img src="docs/screenshots/prologue-north-yankton.png" width="200" alt="The North Yankton prologue played together"><br><sub>The prologue, together</sub></td>
  </tr>
</table>

One player hosts the story from their own save. Everyone else joins their world
and plays the missions alongside them, with the same cutscenes, dialogue and
mission markers. It runs on top of [RAGECOOP-V](https://github.com/RAGECOOP/RAGECOOP-V),
and only the server installs it: friends get it automatically when they join.

> [!WARNING]
> Play with friends you trust. There is no login or anti-cheat, so anyone who
> joins can take over the session.

## Features

- **Play the story together.** The Host's missions, cutscenes, dialogue, phone calls, doors and interiors show up for everyone.
- **Your own character.** Friends can play as Michael, Franklin or Trevor, or make a GTA Online character with `F6`, with their own guns, apartments and garages.
- **Switch hosts any time.** Pass the Host role from the `F7` menu; if the Host drops, the next player takes over.
- **Get around fast.** `F8` hops you into the Host's car, `F11` teleports you to them.

## Install

**The Host** (the one running the server) installs Grand Coop V:

1. Download the [latest release](https://github.com/BreadChaser/GrandCoopV/releases/latest).
2. Run `tools/setup-server.bat` (Windows) or `tools/setup-server.sh` (Linux).
   It sets up the RAGECOOP-V server with Grand Coop V.
3. Start `RageCoop.Server` and share your IP with your friends.

**Everyone who plays** needs GTA V Legacy with RAGECOOP-V:

1. Run `tools/setup-client.bat` (Windows) or `tools/setup-client.sh` (Linux / Steam Deck).
2. Start GTA V Story Mode, press `F9`, and connect to the Host.

Step-by-step guides: [Install](docs/install.md) (every player, including the
RAGECOOP-V versions that work) · [Host a server](docs/hosting.md) ·
[Troubleshooting](docs/troubleshooting.md)

## Controls

| Key | What it does |
|---|---|
| `F7` | Co-op menu |
| `F6` | Character Studio |
| `F8` | Ride with the Host |
| `F9` | Connect (RAGECOOP-V menu) |
| `F11` | Teleport to the Host |
| `Shift+F11` | Unstuck: give back control |
| `Shift+F10` | Fail the mission to retry from a checkpoint |

## Known issues

- Only the Host triggers missions; friends fight, drive and watch cutscenes along with them.
- Swap hosts between missions, not during one.
- Some scripted mission cars have no room for passengers: press `F8` for a ride alongside instead.
- GTA V Enhanced is not supported.

## FAQ

**How many people can play?**
As many as your server allows. It has been played with two.

**Is my Story Mode save safe?**
Yes. Friends' money and guns are kept separately and put back when they leave.
Keep a backup save anyway.

**Where is my character saved?**
On the server, under your RAGECOOP-V username. It loads when you join.

**Something broke?**
[Open an issue](https://github.com/BreadChaser/GrandCoopV/issues/new) and attach
`ScriptHookVDotNet.log` and `scripts/RageCoop/Data/RageCoop.Client.log`.

## More

- [Install](docs/install.md): set up GTA V and RAGECOOP-V, then join
- [Host a server](docs/hosting.md): server setup and options
- [Troubleshooting](docs/troubleshooting.md): logs to check and common fixes
- [Architecture](docs/architecture.md): code map and building from source

Grand Coop V is MIT licensed and not affiliated with Rockstar Games, Take-Two
or the RAGECOOP team. Built on [RAGECOOP-V](https://github.com/RAGECOOP/RAGECOOP-V),
[ScriptHookV](http://www.dev-c.com/gtav/scripthookv/),
[ScriptHookVDotNet](https://github.com/scripthookvdotnet/scripthookvdotnet),
[LemonUI](https://github.com/LemonUIbyLemon/LemonUI) and
[gta-v-data-dumps](https://github.com/DurtyFree/gta-v-data-dumps).
