# Repository Guide (Grand Coop V)

Quick operational reference for building, testing, and contributing to Grand Coop V. See [docs/architecture.md](docs/architecture.md) for the full module and layer map. Player docs: [install](docs/install.md), [hosting](docs/hosting.md), [troubleshooting](docs/troubleshooting.md); README screenshots live in `docs/screenshots/`.

## Commands

- **Fast safety invariants & unit/integration tests (~5s):**
  ```bash
  bash scripts/check.sh
  ```
- **Fetch SHA-256-verified upstream reference assemblies + `RageCoop.Server` binary:**
  ```bash
  bash scripts/fetch-ci-refs.sh "$PWD/.ci-refs"
  ```
- **Deterministic release build, symbol check & zip packaging:**
  ```bash
  GTAV_DIR="$PWD/.ci-refs/gtav" \
  SERVER_REFS_DIR="$PWD/.ci-refs/server" \
  LEMONUI_DLL="$PWD/.ci-refs/lemon/LemonUI.SHVDN3.dll" \
  bash ./build.sh
  ```
- **Real headless `RageCoop.Server` load & legacy-migration smoke test:**
  ```bash
  bash scripts/smoke-server.sh "$PWD/.ci-refs/server-bin/RageCoop.Server"
  ```
- **Real-server multi-peer wire integration suite (wallet race, mismatch isolation, failover) & single-client visual/physics harness (`choreo`, `physics-fight`, `record`, `replay`, `race-sim`):**
  ```bash
  bash scripts/wire-test-server.sh "$PWD/.ci-refs/server-bin/RageCoop.Server" "$PWD/.ci-refs/server"
  ```
- **DevTools client build (includes opt-in hot-reload & debug snapshots):**
  ```bash
  dotnet build src/GrandCoopV.Client/GrandCoopV.Client.csproj -c Release \
    -p:GtaVDir="$PWD/.ci-refs/gtav" \
    -p:LemonUiDll="$PWD/.ci-refs/lemon/LemonUI.SHVDN3.dll" \
    -p:DefineConstants=GRANDCOOP_DEVTOOLS
  ```

## Supported RAGECOOP-V / ScriptHookVDotNet builds

- Client and server must work on RAGECOOP-V **1.5.4.7** (most used), the official **1.5.12.x nightly**, the Draythianna **Legacy** fork (our live-test client) and **RageCoop+**, with ScriptHookVDotNet **3.6.0** and the **3.7 nightlies**.
- `scripts/fetch-ci-refs.sh` pins each of them under `.ci-refs/compat/`. `build.sh` then runs `scripts/compat-check.sh`, which uses `tools/ragecoop-compat` to fail the build when a DLL binds to a type or member one of them lacks (LemonUI is read from inside each RAGECOOP client).
- Game calls that differ between SHVDN 3.6 and 3.7 go through `Platform/GameApi.cs` (feed ticker, entity creation, combat target, ped type, ground height, game build).

## Audio and appearance code map

- **Client** — `NativeAudioState` guards Host ally task clears and vehicle radio writes. `CutsceneAndDialogueSync` captures Host dialogue, and `PartnerDialogueReplay` owns text-bank loading and native replay. `OutfitSync` applies matching Story outfits, `CharacterStudio` maintains Freemode profiles (including locally persisted Character Voice), `RemoteAimSync` broadcasts real camera aim targets and drives smooth on-foot aiming, `RemoteBikeSeatController` handles bike knock-off ejects, `TowRopeSyncController` mirrors Host day-of-week, wind, and tow/Cargobob cables, and `OnlineBackportController` unlocks MP DLC vehicles in SP and provides the F7 Online Dealership & Arsenal.
- **Core** — `AudioFidelityPolicy`, `DialogueSyncPolicy`, `DialogueReplayScope`, `PedOutfit`, `RemoteAimCodec`, `EnvAndTowSyncCodec`, `OnlineContentCatalog`, and `WorldDiffAnalyzer` provide host-testable audio, replay, appearance, aiming, environment/tow, Online backport, and telemetry rules.

## Play Together code map

- **Client** — `CoopSettingsMenu` and `MissionParticipationSettings` own the F7 mode selection. `PlayTogetherController` and `PlayTogetherClientRelay` own negotiation, Classic gating and cleanup. The observer, objective, race, grid, surface and HUD modules handle the GTA boundary.
- **Wingman and combat** — `WingmanRideManager`, `WingmanVehicleRuntime`, `PlayTogetherVehiclePlacement` and `WingmanPartnerTransit` handle regroup, F8 and automatic matching. `PlayTogetherMissionRuntime` owns `PlayTogetherEnemyCloner`, `PlayTogetherCombatStats` and the recap HUD.
- **Protocol and Core** — `PlayTogetherMessages`, `PlayTogetherRaceCodec`, `PlayTogetherRecapCodec` and `WingmanReadyMessage` define the additive v56 payloads. `PlayTogetherSessionRelay` runs under the router lock. Wingman placement, the enemy-clone budget, mission stats, race and objective policies run without GTA.
- **Verification** — `PlayTogetherScenarios` and `PlayTogetherRaceSim` exercise the real UDP server and one-account playback. `PlayTogetherCaptureDevTools` records timestamped GTA observations in a DevTools client. See [architecture](docs/architecture.md#play-together-captures-and-wire-playback) for the capture and fixture formats.

## Non-Negotiable Invariants (Enforced by `scripts/check.sh`)

1. Single version source of truth: [`Version.props`](Version.props) (MSBuild generates `CoopVersion.g.cs`).
2. Server resource DLL MUST match its folder name: `Resources/Server/GrandCoopV/GrandCoopV.dll` (`<AssemblyName>GrandCoopV</AssemblyName>`).
3. Zero save-flagged `STAT_SET_INT` writes, zero `F9`/`F12` hotkey collisions, zero unchecked `Convert.To*(e.Args...)`, zero raw hex `(Hash)0x...` native casts, zero `AppDomain` shared-store keys, and zero empty `catch` blocks across `src/`.
4. `BindingFlags.NonPublic` lives exclusively in `src/GrandCoopV.Client/Platform/RageCoopBridge.cs`; player model swaps go only through `PlayerModelService.SwapPlayerModel` (its single `Hash.CHANGE_PLAYER_PED` call); `SET_PLAYER_MODEL` and `Player.ChangeModel` are banned because they can freeze GTA under ScriptHookVDotNet 3.7.
5. Release client DLLs must exclude dev-only hot-reload and bug-report symbols (`OnClientHotReloadChunk`, `BugReportController`, `WorldTelemetryCollector`, `PlayTogetherCaptureDevTools`); packaged zip must contain exactly 4 DLLs with zero `.pdb`/`.deps.json`.
6. All `src/` files `<= 1,100` lines, all methods `<= 150` lines, unique semantic `Class.Method` log tags, zero silent `catch { return/continue; }` blocks, `StoryCoopSyncClient` partials `<= 10` files / `<= 7,400` total lines, `GrandCoopV.Client` / `GrandCoopV.Server` namespaces.
7. Never credit prior-build test runs to a new version in `docs/verification/`.
