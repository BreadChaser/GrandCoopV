# Grand Coop V — Architecture & Code Map

Single-page map of where every subsystem lives, how layers depend on each other, and how to build and verify changes.

## Layer Graph

```
GrandCoopV.Protocol (netstandard2.0)   <-- Event IDs, version constants, SafeArgs, CommandPermissions
        ▲
GrandCoopV.Core     (netstandard2.0)   <-- Pure domain logic (zero GTA/RAGECOOP refs)
        ▲
  ┌─────┴──────────────────────┐
  │                            │
GrandCoopV.Server (net6.0)   GrandCoopV.Client (net48)
  ▲                            ▲
GrandCoopV.Tests (net6.0)      SHVDN3 + RAGECOOP-V + LemonUI
```

Versioning lives in one file: [`Version.props`](../Version.props) (verified against `CoopVersion` by `scripts/check.sh`).

## Project & File Ownership

| Path | Owns |
|---|---|
| `Version.props` | Canonical display version, DLL suffix, and protocol version |
| `src/GrandCoopV.Protocol/CoopEvents.cs` | All custom event hashes (`0x53430001..0x53430017`) and `CoopVersion` |
| `src/GrandCoopV.Protocol/SafeArgs.cs` | Bounds-checked, non-throwing network payload readers |
| `src/GrandCoopV.Protocol/CommandPermissions.cs` | Server-side command authorization table and sender-ID stamping rules |
| `src/GrandCoopV.Core/ServerPaths.cs` | Single authoritative server path resolver rooted at `DataFolder` |
| `src/GrandCoopV.Core/ProfileStorage.cs` | Collision-free profile filenames (`<slug>_<hash>.json`), atomic temp+rename writes, appearance-only hashing |
| `src/GrandCoopV.Core/HostElectionEngine.cs` | Host election priority (`HostUsername` -> localhost -> first ready), live swap, and disconnect failover |
| `src/GrandCoopV.Core/ChunkReassembler.cs` | Bounded, SHA-256 verified chunk assembly |
| `src/GrandCoopV.Core/DuplicateVehiclePolicy.cs` | Pure duplicate-vehicle and post-cutscene clone purge decisions |
| `src/GrandCoopV.Core/PartnerSaveGuardCore.cs` | Partner snapshot/restore state machine and in-memory co-op wallet |
| `src/GrandCoopV.Server/StoryCoopSync.cs` | Server script: role assignment, state/cutscene/dialogue relay, authorized command router, optional hot-reload |
| `src/GrandCoopV.Server/CharacterProfileServer.cs` | Server script: authoritative-ID character profile persistence and peer sync |
| `src/GrandCoopV.Client/StoryCoopSyncClient.cs` | Client entry point, Host/Partner role lifecycle, cutscene/dialogue/blip/wanted sync, AI relationships, duplicate-vehicle guard |
| `src/GrandCoopV.Client/PartnerSaveBackend.cs` | GTA V native backend for `PartnerSaveGuard` (captures/restores Partner model, money, and weapons) |
| `src/GrandCoopV.Client/SyncStabilizer.cs` | Vehicle/ped stabilization, weapon attachment & flashlight sync, cover stance sync, bike seat sync, dev-only snapshots (`GRANDCOOP_DEVTOOLS`) |
| `src/GrandCoopV.Client/CoopPartner.cs` | Ride-along (`F8`), Wingman vehicle spawning, seat swap, synchronized vehicle radio |
| `src/GrandCoopV.Client/CoopMenu.cs` | LemonUI `F7` Co-op Menu and incoming `EVT_COOP_CMD` dispatch |
| `src/GrandCoopV.Client/CharacterCreator.cs` | `F6` GTA Online Character Studio, remote profile application, and native `E`-to-interact co-op shops |
| `src/GrandCoopV.Client/OutfitSync.cs` | Story protagonist cutscene stand-in outfit sync and live outfit mirroring |
| `src/GrandCoopV.Client/DoorSync.cs` | Mission/interior/shop door lock-state and open-ratio synchronization |
| `src/GrandCoopV.Client/WorldStateSync.cs` | Time-sliced story IPL/interior prop sync and vehicle damage sync |
| `src/GrandCoopV.Client/HotReload.cs` | Validated in-memory client reload (verifies replacement assembly before stopping active scripts) |
| `src/GrandCoopV.Client/CutsceneNames.cs` | 772 story cutscene names |
| `src/GrandCoopV.Client/StoryIplList.cs` | 233 curated story IPL names |
| `tests/GrandCoopV.Tests/` | xUnit test suite covering Protocol and Core invariants |

## Fast Check & Build Gate

- Local check gate (~5s): `bash scripts/check.sh` (version parity, safety invariants, zero empty catches in Server/Core/Protocol, xUnit test suite).
- Full build + package: `./build.sh` (runs unit tests, builds Server in .NET 6, builds Client in .NET Framework 4.8, packages `dist/GrandCoopV-<suffix>.zip`).
- CI: `.github/workflows/ci.yml` runs Protocol/Core builds + `scripts/check.sh` on every push and PR to `main`.
