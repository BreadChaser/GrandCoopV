# Repository Guide (Grand Coop V)

Quick operational reference for building, testing, and contributing to Grand Coop V. See [docs/architecture.md](docs/architecture.md) for the full module and layer map.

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
- **Real-server multi-peer wire integration suite (wallet race, mismatch isolation, failover) & single-client visual/physics harness (`choreo`, `physics-fight`, `record`, `replay`):**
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

## Non-Negotiable Invariants (Enforced by `scripts/check.sh`)

1. Single version source of truth: [`Version.props`](Version.props) (MSBuild generates `CoopVersion.g.cs`).
2. Server resource DLL MUST match its folder name: `Resources/Server/GrandCoopV/GrandCoopV.dll` (`<AssemblyName>GrandCoopV</AssemblyName>`).
3. Zero save-flagged `STAT_SET_INT` writes, zero `F9`/`F12` hotkey collisions, zero unchecked `Convert.To*(e.Args...)`, zero raw hex `(Hash)0x...` native casts, zero `AppDomain` shared-store keys, and zero empty `catch` blocks across `src/`.
4. `BindingFlags.NonPublic` lives exclusively in `src/GrandCoopV.Client/Platform/RageCoopBridge.cs`; `Hash.SET_PLAYER_MODEL` lives exclusively in `src/GrandCoopV.Client/Platform/PlayerModelService.cs`.
5. Release client DLLs must exclude dev-only hot-reload and bug-report symbols (`OnClientHotReloadChunk`, `BugReportController`); packaged zip must contain exactly 4 DLLs with zero `.pdb`/`.deps.json`.
6. All `src/` files `<= 1,100` lines, all methods `<= 150` lines, unique semantic `Class.Method` log tags, zero silent `catch { return/continue; }` blocks, `StoryCoopSyncClient` partials `<= 10` files / `<= 7,400` total lines, `GrandCoopV.Client` / `GrandCoopV.Server` namespaces.
7. Never credit prior-build test runs to a new version in `docs/verification/`.
