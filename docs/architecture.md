# Grand Coop V — Architecture & Code Map

Single-page map of where every subsystem lives, how layers depend on each other, and how to build and verify changes.

## Layer Graph

```text
Version.props + build/GenerateCoopVersion.targets (generates CoopVersion.g.cs)
        │
GrandCoopV.Protocol (netstandard2.0)   <-- Event IDs, typed Messages, SafeArgs, CommandPermissions
        ▲
GrandCoopV.Core     (netstandard2.0)   <-- Pure domain logic & ServerSessionRouter (zero GTA/RAGECOOP refs)
        ▲
  ┌─────┴──────────────────────────┐
  │                                │
GrandCoopV.Server (net6.0)   GrandCoopV.Client (net48)
  │   Thin RAGECOOP adapter        ├── Platform/ (RageCoopBridge, PlayerModelService, CoopSessionBus, CoopLog)
  │                                └── Gameplay & UI modules
  ▲
GrandCoopV.Tests (net6.0)          Unit, contract, and 4-client server integration harness
```

Versioning lives in one file: [`Version.props`](../Version.props). MSBuild (`build/GenerateCoopVersion.targets`) generates `CoopVersion.g.cs` at compile time so no version string is duplicated in C#.

## Project & File Ownership

| Path | Owns |
|---|---|
| `Version.props` & `build/GenerateCoopVersion.targets` | Single source of truth for version, DLL suffix, and protocol version |
| `src/GrandCoopV.Protocol/CoopEvents.cs` | Custom event IDs (`0x53430001..0x53430017`) |
| `src/GrandCoopV.Protocol/Messages.cs` | Typed message records with `TryDecode`/`Encode` and authoritative sender stamping (`HostStateMessage`, `RoleAssignMessage`, `ClientHelloMessage`, `OutfitSyncMessage`, `VehDamageMessage`, `FlashlightSyncMessage`, `WorldStateMessage`, `DialogueStartMessage`, `CutsceneStartMessage`, `CutsceneStopMessage`, `MeleeSwingMessage`, `BuddyWantedMessage`, `CharSyncMessage`) |
| `src/GrandCoopV.Protocol/SafeArgs.cs` | Bounds-checked, non-throwing network payload readers |
| `src/GrandCoopV.Protocol/CommandPermissions.cs` | Server-side command authorization matrix and sender-ID stamping rules |
| `src/GrandCoopV.Core/ServerSessionRouter.cs` | Pure, testable server session router (host election, wallet ledger, sender stamping, protocol check, command routing) |
| `src/GrandCoopV.Core/CoopWalletEngine.cs` | Server-authoritative shared Partner wallet anchored to Host's Story Mode cash |
| `src/GrandCoopV.Core/PendingPurchaseTracker.cs` | Client-side server-granted purchase callback tracker with timeout expiry |
| `src/GrandCoopV.Core/PartnerSaveGuardCore.cs` | Partner snapshot/restore state machine, pure `PartnerInventoryDiff`, and atomic disk crash-recovery (`PartnerBaselinePersistence`) |
| `src/GrandCoopV.Core/ServerPaths.cs` | Single authoritative server data-folder resolver (`Resources/Server/data/GrandCoopV/`) and `ServerDataMigration` |
| `src/GrandCoopV.Core/ProfileStorage.cs` | Collision-free `<slug>_<hash>.json` naming, atomic temp+rename writes, appearance-only extraction |
| `src/GrandCoopV.Core/SaveRateLimiter.cs` | Per-client sliding-window profile save rate limiter |
| `src/GrandCoopV.Core/HostElectionEngine.cs` | Host election priority (`HostUsername` -> localhost -> first ready), live swap, and disconnect failover |
| `src/GrandCoopV.Core/ChunkReassembler.cs` | Bounded, full 256-bit SHA-256 verified chunk reassembly |
| `src/GrandCoopV.Core/HashHelper.cs` | Unified SHA-256 hex helper |
| `src/GrandCoopV.Core/DuplicateVehiclePolicy.cs` | Pure duplicate-vehicle and post-cutscene clone purge decisions |
| `src/GrandCoopV.Server/StoryCoopSync.cs` | Thin RAGECOOP server adapter delegating to `ServerSessionRouter` plus config & optional dev hot-reload/snapshots |
| `src/GrandCoopV.Server/CharacterProfileServer.cs` | Authoritative-ID, rate-limited appearance profile persistence and peer sync |
| `src/GrandCoopV.Client/Platform/RageCoopBridge.cs` | Sole holder of `BindingFlags.NonPublic` RAGECOOP interop with startup member self-check |
| `src/GrandCoopV.Client/Platform/PlayerModelService.cs` | Sole `SET_PLAYER_MODEL` call site and cached weapon/component inventory snapshotter |
| `src/GrandCoopV.Client/Platform/CoopSessionBus.cs` | Typed in-process session bus (zero `AppDomain` shared-store keys) |
| `src/GrandCoopV.Client/Platform/CoopLog.cs` | Throttled warning logger eliminating silent empty catches |
| `src/GrandCoopV.Client/PartnerSaveBackend.cs` | GTA V backend for `PartnerSaveGuard` delegating model swaps & snapshots to `PlayerModelService` |
| `src/GrandCoopV.Client/HotReload.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) transactional reload; excluded from release DLLs |
| `src/GrandCoopV.Client/` (gameplay/UI files) | Co-op sync, `F7` menu, `F6` Character Studio + shops, Wingman rides, vehicle/ped stabilization, outfits, doors, IPLs |
| `tests/GrandCoopV.Tests/` | Unit tests, per-role client→server command contract tests, and 4-client server integration harness |

## Check & CI Gate

- Local check gate (~5s): `bash scripts/check.sh` enforces zero save-flagged `STAT_SET_INT`, zero `F9`/`F12` collisions, zero unchecked `Convert.To*(e.Args...)`, zero stale non-data config paths, zero `BindingFlags.NonPublic` outside `Platform/RageCoopBridge.cs`, zero `AppDomain` keys, single `SET_PLAYER_MODEL` site, zero empty `catch` blocks across ALL of `src/`, and runs the xUnit test suite.
- Headless ref fetch: `bash scripts/fetch-ci-refs.sh` downloads SHA-256-verified official RAGECOOP-V, SHVDN3, and LemonUI releases.
- Full local build + package: `./build.sh` compiles Server (.NET 6), Release Client (.NET Framework 4.8), verifies absence of `OnClientHotReloadChunk`, and validates the exact 4-DLL zip manifest.
- CI (`.github/workflows/ci.yml`): fetches SHA-256-verified references and builds Protocol, Core, Server, Release Client, DevTools Client, and Tests on every push and PR to `main`.
