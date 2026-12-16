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
  │   Thin RAGECOOP adapter        ├── Platform/ (RageCoopBridge, GameApi, PlayerModelService, CoopSessionBus, CoopLog)
  │                                └── Gameplay & UI modules
  ▲
GrandCoopV.Tests (net6.0)          Unit, contract, and 4-client server integration harness
```

Versioning lives in one file: [`Version.props`](../Version.props). MSBuild (`build/GenerateCoopVersion.targets`) generates `CoopVersion.g.cs` at compile time so no version string is duplicated in C#.

## Project & File Ownership

| Path | Owns |
|---|---|
| `Version.props` & `build/GenerateCoopVersion.targets` | Single source of truth for version, DLL suffix, and protocol version |
| `src/GrandCoopV.Protocol/CoopEvents.cs` | Custom event IDs (`0x53430001..0x5343001E`, incl. `MissionPropSync` / `MissionPropHit` / `ExplosionSync` / `PlayTogether`) |
| `src/GrandCoopV.Protocol/Messages.cs` | Typed message records with `TryDecode`/`Encode` and authoritative sender stamping (`HostStateMessage`, `RoleAssignMessage`, `ClientHelloMessage`, `OutfitSyncMessage`, `VehDamageMessage`, `FlashlightSyncMessage`, `WorldStateMessage`, `DialogueStartMessage`, `CutsceneStartMessage`, `CutsceneStopMessage`, `MeleeSwingMessage` (`dict|clip` anim, bare clip = unarmed dict), `BuddyWantedMessage`, `CharSyncMessage`) |
| `src/GrandCoopV.Protocol/MissionPropMessages.cs` | Bounded Mission Prop Sync wire codec (`MissionPropSnapshotCodec`, max 32 props) and `MissionPropHitMessage` |
| `src/GrandCoopV.Protocol/MissionExplosionMessages.cs` | `ExplosionSyncMessage`: compact Host -> Partners mission explosion / fire event (x, y, z, explosion type, fire flag) |
| `src/GrandCoopV.Protocol/PlayTogetherMessages.cs`, `PlayTogetherRaceCodec.cs` | Strict v1 envelope and payload validation for all 11 operations. The optional boxed Int32 HELLO capability leaves protocol 56 in place. |
| `src/GrandCoopV.Protocol/SafeArgs.cs` | Bounds-checked, non-throwing network payload readers |
| `src/GrandCoopV.Protocol/CommandPermissions.cs` | Server-side command authorization matrix and sender-ID stamping rules |
| `src/GrandCoopV.Core/ServerSessionRouter.cs` | Pure, testable server session router (HELLO gating, host election, wallet ledger, sender stamping, protocol check, command routing) |
| `src/GrandCoopV.Core/PlayTogetherSessionPolicy.cs`, `PlayTogetherSessionRelay.cs` | Epoch, mode and attempt transitions, attempt leases, capability filtering, targeted Grid and Recover, and one wallet receipt per attempt. The relay shares the router's wallet and membership lock. |
| `src/GrandCoopV.Core/PlayTogetherProfileCatalog.cs`, `PlayTogetherRaceRoutes.cs` | Phase and media contracts, captured course validation and bounded gate recovery. |
| `src/GrandCoopV.Core/RaceGridPlanner.cs`, `RaceCourseProgress.cs`, `RaceStandings.cs` | Oriented footprints and surface constraints, independent swept crossings, deterministic ranks and finish eligibility. |
| `src/GrandCoopV.Core/MissionParticipationObjectivePolicy.cs` | Expiry, authored target binding, cover envelope, contact validation and deduplication. |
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
| `src/GrandCoopV.Client/Platform/GameApi.cs` | Game calls that work on both ScriptHookVDotNet 3.6.0 and the 3.7 nightlies |
| `src/GrandCoopV.Client/Platform/PlayerModelService.cs` | Sole player model swap (`CHANGE_PLAYER_PED`; `SET_PLAYER_MODEL` is banned) and cached weapon/component inventory snapshotter |
| `src/GrandCoopV.Client/Platform/CoopSessionBus.cs` | Typed in-process session bus (zero `AppDomain` shared-store keys) |
| `src/GrandCoopV.Client/Platform/CoopLog.cs` | Throttled warning logger using semantic `Class.Method` tags (zero empty catches) |
| `src/GrandCoopV.Client/PartnerSessionController.cs` | Standalone owner of Partner save guard, isolated Partner co-op weapon loadout persistence (separate from Host & SP save), 60s baseline heartbeats, guarded restore retries, and server-approved shop purchases |
| `src/GrandCoopV.Client/CoopSettingsMenu.cs`, `MissionParticipationSettings.cs` | F7 settings controls and atomic Host preference storage. |
| `src/GrandCoopV.Client/PlayTogetherController.cs`, `PlayTogetherClientRelay.cs` | Game-thread lifecycle, bounded event queue, legacy fallback and Classic mode gating. |
| `src/GrandCoopV.Client/PlayTogetherMissionObserver.cs`, `PlayTogetherObjectives.cs` | Read-only Story mission observations, shared markers and cover confirmation. |
| `src/GrandCoopV.Client/PlayTogetherRaceRuntime.cs`, `PlayTogetherGridVehicles.cs`, `RaceGridSurfaceProbe.cs`, `PlayTogetherHud.cs` | Native race sampling, matched ride and exact sync identity, surface preflight, collision pairs and gameplay overlay. |
| `src/GrandCoopV.Client/RoleSessionController.cs` | Standalone owner of client role state (Host/Partner), Host ID tracking, and HELLO handshake retry cadence |
| `src/GrandCoopV.Client/PartnerSaveBackend.cs` | GTA V backend for `PartnerSaveGuard` delegating model swaps & snapshots to `PlayerModelService` |
| `src/GrandCoopV.Client/HotReload.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) transactional reload; excluded from release DLLs |
| `src/GrandCoopV.Client/BugReportController.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) F10 user-initiated bug report prompt capturing GTA V frame + sync state at press time before typing; excluded from release DLLs |
| `src/GrandCoopV.Client/PlayTogetherCaptureDevTools.cs` | Local opt-in GTA phase, blip, actor and wire trace recorder compiled only with `GRANDCOOP_DEVTOOLS`. |
| `src/GrandCoopV.Client/WorldTelemetryCollector.cs` | Dev-only (`#if GRANDCOOP_DEVTOOLS`) comprehensive Host/Partner world-state collector; excluded from release DLLs |
| `src/GrandCoopV.Client/` (split modules, all `<=1100` lines, `GrandCoopV.Client`) | `StoryCoopSyncClient`, `ClientTickAndControls`, `CutsceneAndDialogueSync`, `PartnerRespawnAndRegroup`, `HostStateAndBlipSync`, `MissionVehicleGuard`, `RemoteVehicleCollisionShield`, `RemotePedAnimStabilizer`, `RemoteWeaponAttachmentSync`, `CoopMenu`, `CharacterStudio`, `CharacterStudioMenus`, `CharacterPresets`, `CoopShops`, `CoopWorldInteractions`, `PersonalGarageController`, `PersonalVehicleFactory`, `VehicleStabilizer`, `VehicleCosmeticSync`, `VehicleDoorStabilizer`, `VehicleSeatSwapper`, `NpcAnimationSync`, `PedSyncEnhancer`, `WingmanRideManager`, `PartnerRadioAndHud`, `OutfitSync`, `DoorSync`, `WorldStateSync`, `MeleeSwingSync`, `ScreenEffectAndParticipantSync`, `CompanionProtagonistSync`, `PartnerMissionDirector`, `PartnerMiniObjectives`, `PartnerMissionBannerUi`, `PartnerDirectorSpawnHelpers`, `SpScriptRestorer`, `MissionPropSync`, `MissionExplosionSync` |
| `tools/wire-peers/` | Real-protocol RAGECOOP-V test harness (`suite`, `standby-host`, `choreo`, `physics-fight`, `record`, `replay`, `race-sim`) |
| `tests/GrandCoopV.Tests/` | Unit tests, per-role client→server command contract tests, `CharacterProfileRouter` tests, and 4-client server integration harness |

## Play Together mission participation

`WingmanVehicleRuntime` handles exact vehicle ownership, model requests and handoff. F7 regroup, respawn and F8 use the same Host request. Play Together automatically assigns a match when the Host has a full mission vehicle and a Partner needs a ride or falls far behind. `WingmanVelocityMatchPolicy` sets the formation offset and speed cap. `PlayTogetherVehiclePlacement` checks the surface, copies performance mods and starts the ride with the Host's heading and motion. The Host publishes its exact sync ID and launch state in `WingmanReadyMessage`. `HostStateMessage` carries an optional full-seat hint for regroup before the Host's vehicle streams. `WingmanPartnerTransit` brings a distant Partner within RageCoop's vehicle streaming radius under a local fade and returns them to their previous position if the ride times out. The two clients apply the three-second collision shield against the Host's vehicle and nearby mission vehicles. Ranked race grids continue to manage their own assigned vehicles.

`PlayTogetherMissionRuntime` tracks the Story mission independently of the authored race and objective profiles. `PlayTogetherEnemyCloner` uses active Host-owned mission enemies as sources. The Core budget caps an encounter at eight extra peds and two vehicles and checks GTA pool headroom before spawning. At least one source must be in combat with the squad. Mounted clones use the source model and hostile seat assignments that fit the remaining ped budget. `PlayTogetherCombatStats` records observed kills and vehicle destructions in `PlayTogetherMissionStats`. Ambiguous or environmental kills contribute to the squad total.

`PlayTogetherRecapCodec` carries the Host's mission tally across the existing Play Together event, including missions with no authored profile. The server stamps recaps and Partner downed events and rejects duplicate sequences. Race placement and cash in a recap must match the verified server result. `PlayTogetherRecapHud` renders the tally to both roles when gameplay is visible.

## Play Together captures and wire playback

The Host selects Mission Participation in F7 Settings. Classic is the default. Off releases Classic and Play Together resources, and a capable Partner displays the negotiated choice as read-only. On a legacy server, the Host can use Classic or switch Classic Off locally.

Production race and combat-cover adapters require live evidence. The candidate entries for `armenian1`, `hao1` and `armenian2` currently share corroborated mission locations where available. The production route registry and calibrated cover sites are empty. Enable a course after two agreeing Story captures including a retry, and record the game build, start and finish cues, exact rival identity, safe grid bounds and ordered gates. Enable contact for a combat phase after verifying the authored target and approach point in-game.

To capture observations, run the DevTools client in a private session and create an empty `%LOCALAPPDATA%/GrandCoopV/capture-play-together` file. The client samples Host movement and blips at 10 Hz and nearby actors at 4 Hz. It flushes a bounded timestamped CSV to the same directory. Remove the opt-in file to stop sampling.

Build the wire peer with the same pinned refs used by the server suite. Run these roles sequentially against an isolated test server:

```text
race-sim <host> <port> partner <fixture.json> [password]
race-sim <host> <port> host <fixture.json> [password]
```

Connect GTA first for the wire Partner pass. The wire Partner waits for its assigned ID and expected model to stream, then uses that ID for both driver and vehicle packets. For the wire Host pass, start the wire Host first and join GTA as a Partner. Approach the fixture's grid point and enter the assigned car. The simulator waits for ownership of that exact ID before starting the race.

The `synthetic` fixture argument runs an unranked road course for local playback. A JSON fixture supplies `Host`, `Rival` and `Grid` positions as three numbers in meters, `VehicleModel` and `RivalPedModel` as signed hashes, `Heading` in degrees, and `Gates` as ordered ten-int rows of ordinal, XYZ decimeters, heading and pitch tenths, width and height decimeters, medium and flags. Optional `Target` and `Cover` points enable a contact check. `Ranked` enables test-wallet settlement for a captured fixture, and `ReverseChunks` exercises out-of-order gate delivery. Wire playback results and the UDP suite establish transport behavior. Record native driveability, exact ownership transfer, authored actor behavior and HUD placement during the GTA passes.

## Check & CI Gate

- Local check gate (~5s): `bash scripts/check.sh` enforces zero save-flagged `STAT_SET_INT`, zero `F9`/`F12` collisions, zero unchecked `Convert.To*(e.Args...)`, zero stale non-data config paths, zero `BindingFlags.NonPublic` outside `Platform/RageCoopBridge.cs`, zero `AppDomain` keys, no `SET_PLAYER_MODEL`/`ChangeModel` and a single `CHANGE_PLAYER_PED` site, zero empty `catch` blocks across ALL of `src/`, zero legacy `StoryCoopSync` namespaces, zero line-number `WarnThrottled` tags, `<=1100`-line file cap, `<=150`-line method cap, and runs the xUnit test suite.
- Headless ref fetch: `bash scripts/fetch-ci-refs.sh` downloads SHA-256-verified official RAGECOOP-V, SHVDN3, and LemonUI releases (including the `RageCoop.Server` binary for headless smoke testing).
- Full local & CI build + package: `./build.sh` compiles Server (`GrandCoopV.dll`, .NET 6), Release Client (.NET Framework 4.8), verifies absence of DevTools hot-reload, snapshot and Play Together capture symbols, and validates the exact 4-DLL zip manifest (using local `dotnet` when present or Docker SDK 6.0 otherwise).
- Headless server smoke & migration test: `bash scripts/smoke-server.sh <RageCoop.Server>` unpacks the built release zip, seeds a synthetic legacy `StoryCoopSync` config and profile, boots `RageCoop.Server`, and verifies `Loaded 2 script(s) in GrandCoopV.dll` plus migration into `Resources/Server/data/GrandCoopV/`.
- CI (`.github/workflows/ci.yml`): caches pinned references keyed by `hashFiles('scripts/fetch-ci-refs.sh')`, runs `./build.sh`, runs `scripts/smoke-server.sh`, builds DevTools Client, and uploads the packaged release zip artifact.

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

The packaged resource lands in `dist/GrandCoopV-v1_0_2.zip` (versioned from
`Version.props`). On Windows, you can also open
`src/GrandCoopV.Server/GrandCoopV.Server.csproj`,
`src/GrandCoopV.Client/GrandCoopV.Client.csproj`, and
`tests/GrandCoopV.Tests/GrandCoopV.Tests.csproj` directly with `dotnet build`
or Visual Studio.
