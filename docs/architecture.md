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
| `src/GrandCoopV.Protocol/CoopEvents.cs` | Custom event IDs (`0x53430001..0x5343001D`, incl. `MissionPropSync` / `MissionPropHit` / `ExplosionSync`) |
| `src/GrandCoopV.Protocol/Messages.cs` | Typed message records with `TryDecode`/`Encode` and authoritative sender stamping (`HostStateMessage`, `RoleAssignMessage`, `ClientHelloMessage`, `OutfitSyncMessage`, `VehDamageMessage`, `FlashlightSyncMessage`, `WorldStateMessage`, `DialogueStartMessage`, `CutsceneStartMessage`, `CutsceneStopMessage`, `MeleeSwingMessage` (`dict|clip` anim, bare clip = unarmed dict), `BuddyWantedMessage`, `CharSyncMessage`) |
| `src/GrandCoopV.Protocol/MissionPropMessages.cs` | Bounded Mission Prop Sync wire codec (`MissionPropSnapshotCodec`, max 32 props) and `MissionPropHitMessage` |
| `src/GrandCoopV.Protocol/MissionExplosionMessages.cs` | `ExplosionSyncMessage`: compact Host -> Partners mission explosion / fire event (x, y, z, explosion type, fire flag) |
| `src/GrandCoopV.Protocol/SafeArgs.cs` | Bounds-checked, non-throwing network payload readers |
| `src/GrandCoopV.Protocol/CommandPermissions.cs` | Server-side command authorization matrix and sender-ID stamping rules |
| `src/GrandCoopV.Core/ServerSessionRouter.cs` | Pure, testable server session router (HELLO gating, host election, wallet ledger, sender stamping, protocol check, command routing) |
| `src/GrandCoopV.Core/CharacterProfileRouter.cs` | Pure, testable appearance-profile save/load router with authoritative ID binding and rate limiting |
| `src/GrandCoopV.Core/CoopWalletEngine.cs` | Server-authoritative shared Partner wallet anchored to Host's Story Mode cash |
| `src/GrandCoopV.Core/PendingPurchaseTracker.cs` | Client-side server-granted purchase callback tracker with 1-second tick expiry pruning |
| `src/GrandCoopV.Core/PartnerSaveGuardCore.cs` | Partner snapshot/restore state machine, pure `PartnerInventoryDiff`, and v2 SHA-256 + save-identity verified crash recovery (`%LOCALAPPDATA%\GrandCoopV\partner-baseline.dat`) |
| `src/GrandCoopV.Core/ServerPaths.cs` | Single authoritative server data-folder resolver (`Resources/Server/data/GrandCoopV/`) and `ServerDataMigration` |
| `src/GrandCoopV.Core/ProfileStorage.cs` | Collision-free `<slug>_<hash>.json` naming, atomic temp+rename writes, appearance-only extraction |
| `src/GrandCoopV.Core/SaveRateLimiter.cs` | Per-client sliding-window profile save rate limiter |
| `src/GrandCoopV.Core/HostElectionEngine.cs` | Host election priority (`HostUsername` -> localhost -> first ready), live swap, and disconnect failover |
| `src/GrandCoopV.Core/ChunkReassembler.cs` | Bounded, full 256-bit SHA-256 verified chunk reassembly |
| `src/GrandCoopV.Core/HashHelper.cs` | Unified SHA-256 hex helper |
| `src/GrandCoopV.Core/DuplicateVehiclePolicy.cs` | Pure duplicate-vehicle and post-cutscene clone purge decisions, plus `ShouldDisableCollisionThisFrame` (friends' vehicles always collide; only empty overlapping clones are ghosted, per frame) |
| `src/GrandCoopV.Core/VehiclePhysicsPolicy.cs` | Pure remote-vehicle vertical launch / velocity-divergence clamping and remote `VehDamage` ownership guard |
| `src/GrandCoopV.Core/PedLocomotionPolicy.cs` | Pure remote-ped move-blend ratio, linear lag damping, cover-position anchor policy, RAGECOOP `WalkTo()` bypass decision (`CanBypassWalkTo`, `ComputeLastUpdated`, heading lerp, move-task reissue rule), and `EvaluateRagdollSync` |
| `src/GrandCoopV.Core/MissionExplosionSyncCore.cs` | Pure Mission Explosion Sync policy: spatial + time `ExplosionDedupe` (700 ms / 8 m, longer for fires), fire relevance and bounded Partner fire count |
| `src/GrandCoopV.Core/MissionPropSyncCore.cs` | Pure Mission Prop Sync policy: nearest-32 selection, change/heartbeat/clear send rule, Host hit-replay bullet plan |
| `src/GrandCoopV.Core/MeleeSwingPolicy.cs` | Pure melee animation catalog (unarmed / small / large weapon / pistol / rifle bash dicts) and anim-verified swing detection |
| `src/GrandCoopV.Core/DialogueSyncPolicy.cs` | Pure phone-call detection, Host dialogue capture gate (8s per-key dedupe, STOP debounce), and multi-branch `CutsceneSectionPolicy` |
| `src/GrandCoopV.Core/PerSenderRateGate.cs` | Bounded per-sender minimum-interval gate for client-originated server events |
| `src/GrandCoopV.Core/DoorSyncPolicy.cs` | Pure building/garage door ratio release policy and close-range remote melee hit validation |
| `src/GrandCoopV.Core/WeaponAttachmentCatalog.cs` | Pure GTA V Legacy weapon attachment catalog, slot classification, best-bundle selection, world prop interaction classification, throwable/explosive sweeper exclusions, and SHA-256 Partner co-op weapon loadout persistence |
| `src/GrandCoopV.Core/PersonalGarageCore.cs` | Pure distance-aware `CleanWorldPolicy`, `ApartmentCatalog` (6 properties + 2/6/10-car bays), `PlayerGarageState` serializer, and `PersonalGarageRouter` |
| `src/GrandCoopV.Core/SavedOutfitSlotStore.cs` | Pure 8-slot Freemode saved outfit serializer and actual-worn DLC drawable reconciliation policy (`ShouldAdoptActualWornComponent`) |
| `src/GrandCoopV.Core/ScriptedAnimCatalog.cs` | Pure catalog of Story Mode scripted animations, scenarios, and joinable activity mirroring |
| `src/GrandCoopV.Core/ScreenEffectCatalog.cs` | Pure 64-bit `ANIMPOSTFX` screen-effect mask encoding, transitions, looped-effect recovery, and drunk-shake / drug-skyfall classification |
| `src/GrandCoopV.Core/CoopParticipantPolicy.cs` | Pure airborne mission participation policy (drug skyfall & parachute jump classification, snap, and descent velocity matching) plus Partner auto-regroup thresholds |
| `src/GrandCoopV.Core/PartnerMissionCatalog.cs` | Complete catalog of all 69 Story Mode missions mapping script hashes to Partner co-op roles, faction loadouts, aerial escort modes, Prologue hostage rescue assist, and preferred F8 Wingman vehicles |
| `src/GrandCoopV.Core/PartnerMissionDirectorPolicy.cs` | Pure enemy-scaling, aerial-escort pacing, GTA pool safety caps, cleanup rules, Prologue hostage-assist check, and kill-bonus policy |
| `src/GrandCoopV.Core/CompanionProtagonistCore.cs` | Pure codec and sync policy for mirroring Host AI story protagonists (Michael, Franklin, Trevor) to Partners out-of-band |
| `src/GrandCoopV.Core/VehicleCosmeticCodec.cs` | Pure codec for extra vehicle cosmetics (pearlescent, rim color, window tint, wheel type, livery, plate style/text) omitted by upstream RAGECOOP |
| `src/GrandCoopV.Core/VehicleDoorPolicy.cs` | Pure policy for smoothly shutting intact cabin doors left latched wide open by upstream RAGECOOP door sync or mid-enter seat warps |
| `src/GrandCoopV.Core/SeatSwapPolicy.cs` | Pure two-way vehicle seat-swap planner for both 2-seater and multi-seat vehicles (initiated by Driver or Passenger, never displacing NPCs) |
| `src/GrandCoopV.Core/WantedSyncPolicy.cs` | Pure Partner SP script suppression list (including restricted-area wanted scripts) and cutscene-guarded wanted-level escalation rules |
| `src/GrandCoopV.Core/NpcAnimCatalog.cs` | Pure catalog and wire codec for syncing Host NPC scenarios, scripted mission/world animations, vehicle seats, and universal `StoryAnim` phase packets to Partners |
| `src/GrandCoopV.Core/StoryAnimIndex.cs` | Embedded compressed index (`Data/StoryAnimIndex.txt.gz`) of all 4,063 GTA V Story Mode in-world animation dicts (15,638 clips) with mission-first ordering and playback flag/phase helpers |
| `src/GrandCoopV.Core/WorldDiffAnalyzer.cs` | Pure Host-vs-Partner structured telemetry snapshot model and anomaly diff analyzer |
| `src/GrandCoopV.Server/StoryCoopSync.cs` | Thin RAGECOOP server adapter (`GrandCoopV.Server`) delegating to `ServerSessionRouter` plus config & optional dev hot-reload/snapshots |
| `src/GrandCoopV.Server/CharacterProfileServer.cs` | Thin RAGECOOP server adapter (`GrandCoopV.Server`) delegating to `CharacterProfileRouter` |
| `src/GrandCoopV.Client/Platform/RageCoopBridge.cs` | Sole holder of `BindingFlags.NonPublic` RAGECOOP interop with 15-member startup self-check |
| `src/GrandCoopV.Client/Platform/PlayerModelService.cs` | Sole `SET_PLAYER_MODEL` call site and cached weapon/component inventory snapshotter |
| `src/GrandCoopV.Client/Platform/CoopSessionBus.cs` | Typed in-process session bus (zero `AppDomain` shared-store keys) |
| `src/GrandCoopV.Client/Platform/CoopLog.cs` | Throttled warning logger using semantic `Class.Method` tags (zero empty catches) |
| `src/GrandCoopV.Client/PartnerSessionController.cs` | Standalone owner of Partner save guard, isolated Partner co-op weapon loadout persistence (separate from Host & SP save), 60s baseline heartbeats, guarded restore retries, and server-approved shop purchases |
| `src/GrandCoopV.Client/RoleSessionController.cs` | Standalone owner of client role state (Host/Partner), Host ID tracking, and HELLO handshake retry cadence |
| `src/GrandCoopV.Client/PartnerSaveBackend.cs` | GTA V backend for `PartnerSaveGuard` delegating model swaps & snapshots to `PlayerModelService` |
| `src/GrandCoopV.Client/HotReload.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) transactional reload; excluded from release DLLs |
| `src/GrandCoopV.Client/BugReportController.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) F10 user-initiated bug report prompt capturing GTA V frame + sync state at press time before typing; excluded from release DLLs |
| `src/GrandCoopV.Client/WorldTelemetryCollector.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) comprehensive Host/Partner world-state collector; excluded from release DLLs |
| `src/GrandCoopV.Client/` (split modules, all `<=1100` lines, `GrandCoopV.Client`) | `StoryCoopSyncClient`, `ClientTickAndControls`, `CutsceneAndDialogueSync`, `PartnerRespawnAndRegroup`, `HostStateAndBlipSync`, `MissionVehicleGuard`, `RemoteVehicleCollisionShield`, `RemotePedAnimStabilizer`, `RemoteWeaponAttachmentSync`, `CoopMenu`, `CharacterStudio`, `CharacterStudioMenus`, `CharacterPresets`, `CoopShops`, `CoopWorldInteractions`, `PersonalGarageController`, `PersonalVehicleFactory`, `VehicleStabilizer`, `VehicleCosmeticSync`, `VehicleDoorStabilizer`, `VehicleSeatSwapper`, `NpcAnimationSync`, `PedSyncEnhancer`, `WingmanRideManager`, `PartnerRadioAndHud`, `OutfitSync`, `DoorSync`, `WorldStateSync`, `MeleeSwingSync`, `ScreenEffectAndParticipantSync`, `CompanionProtagonistSync`, `PartnerMissionDirector`, `PartnerMiniObjectives`, `PartnerMissionBannerUi`, `PartnerDirectorSpawnHelpers`, `SpScriptRestorer`, `MissionPropSync`, `MissionExplosionSync` |
| `tools/wire-peers/` | Real-protocol RAGECOOP-V test harness (`suite`, `standby-host`, `choreo`, `physics-fight`, `record`, `replay`) |
| `tests/GrandCoopV.Tests/` | Unit tests, per-role client→server command contract tests, `CharacterProfileRouter` tests, and 4-client server integration harness |

## Check & CI Gate

- Local check gate (~5s): `bash scripts/check.sh` enforces zero save-flagged `STAT_SET_INT`, zero `F9`/`F12` collisions, zero unchecked `Convert.To*(e.Args...)`, zero stale non-data config paths, zero `BindingFlags.NonPublic` outside `Platform/RageCoopBridge.cs`, zero `AppDomain` keys, single `SET_PLAYER_MODEL` site, zero empty `catch` blocks across ALL of `src/`, zero legacy `StoryCoopSync` namespaces, zero line-number `WarnThrottled` tags, `<=1100`-line file cap, `<=150`-line method cap, and runs the xUnit test suite.
- Headless ref fetch: `bash scripts/fetch-ci-refs.sh` downloads SHA-256-verified official RAGECOOP-V, SHVDN3, and LemonUI releases (including the `RageCoop.Server` binary for headless smoke testing).
- Full local & CI build + package: `./build.sh` compiles Server (`GrandCoopV.dll`, .NET 6), Release Client (.NET Framework 4.8), verifies absence of `OnClientHotReloadChunk`, and validates the exact 4-DLL zip manifest (using local `dotnet` when present or Docker SDK 6.0 otherwise).
- Headless server smoke & migration test: `bash scripts/smoke-server.sh <RageCoop.Server>` unpacks the built release zip, seeds a synthetic legacy `StoryCoopSync` config and profile, boots `RageCoop.Server`, and verifies `Loaded 2 script(s) in GrandCoopV.dll` plus migration into `Resources/Server/data/GrandCoopV/`.
- CI (`.github/workflows/ci.yml`): caches pinned references keyed by `hashFiles('scripts/fetch-ci-refs.sh')`, runs `./build.sh`, runs `scripts/smoke-server.sh`, builds DevTools Client, and uploads the packaged release zip artifact.
