# VisiBiS — Project Handoff

> **Branch notice for agents:** This `HANDOFF.md` and the latest `AGENTS.md` live on the **`testing`** branch (`origin/testing`). Ensure your checkout is on `testing` (`git checkout testing`, then `git pull origin testing`) before picking up work—`main` only receives promoted releases.

## Goal

Maintain and evolve **VisiBiS**, an open-source FFXIV Dalamud plugin (API 15 / .NET 10) for browsing Best-in-Slot gearsets across combat jobs and raid tiers with slot-by-slot melding guides, exportable materia shopping lists (Teamcraft / Allagan Tools / public IPC), read-only inventory & upgrade priority recommendations with vendor map-pin/teleport navigation (standalone + Lifestream), companion **VisiGate** IPC integration, and FFXIV 8.0 (*Evercold*) future-proofing.

---

## Done (Verified Against Codebase)

- **Core BiS Browser & Parsers:**
  - Multi-source catalog & sheet loading in `BisCatalogService.cs`: **The Balance** (`BalanceScraper.cs`), **XIVGear Static BiS CDN & Shortlinks** (`XivGearParser.cs`), **Etro** (`EtroParser.cs`), and user-imported URLs (`BisLinkParser.cs`, `+ Import URL` panel in `MainWindow.cs`).
  - Polite async HTTP (`BisHttpClient.cs`, 3-way concurrency gate, 15s timeout) backed by SHA-256 disk caching with stale-cache offline fallback and 14-day async pruning (`DiskCacheService.cs`).
- **Meld Visualization & Shopping List Exports:**
  - Ordered Guaranteed (`1..N`) vs. Overmeld (`N+1..5`) slot matching in `MeldSlotEvaluator.cs` and dedicated `Step-by-Step Meld Guide` tab in `MainWindow.cs`.
  - Scoped materia aggregation (`ToBuy`, `AllUnmelded`, `FullSet`) and exports (`ShoppingListExporter.cs`: Teamcraft URL, plain text, `Nx Name`, CSV, JSON) + Allagan Tools IPC (`PluginInteropService.cs`).
- **Read-Only Gear Tracking, Upgrade Advisor & Vendor Navigation:**
  - Debounced read-only `IGameInventory` snapshotter (`InventoryTrackerService.cs`) scanning Equipped, Armoury, Bags, Currency (Tomestones/Scrips), and optional Saddlebag.
  - Background Lumina acquisition indexer (`AcquisitionService.cs`) resolving `SpecialShop` costs (including `UseCurrencyType == 16` tomestone indirection), `ENpcBase`/`Level`/`Aetheryte` vendor coordinates, augmentation base costs, crafting jobs, and duty drop hints.
  - Weighted upgrade ranking (`UpgradePriorityCalculator.cs`) with long-term Relic deferral (`IsLongTermRelic`) so newly endgame players see immediate non-relic upgrades first.
  - Click-only `FlagVendorOnMap` and `TeleportAndFlagVendor` (`NavigationService.cs`) preferring Lifestream IPC with standalone `Telepo` fallback.
- **Companion IPC & Evercold 8.0 Future-Proofing:**
  - Public IPC (`VisiBiS.ApiVersion == 2`, 9 channels) + bidirectional **VisiGate** integration (`PluginInteropService.cs`, `MainWindow.DrawVisiGateCompanionStrip`).
  - Dynamic Lumina `ClassJob` discovery + reflection-cached `ClassJobCategory` equip checks (`GameDataService.cs`), level-aware substat floors, general Roman numeral materia formatting, `Evolved`/`Reborn` set detection/filtering, and `customStats`/`editedStats` parsing.
- **Tests, Local Staging, CI/CD & GitHub Release:**
  - `VisiBiS.Tests/ParserTests.cs`: **14/14 unit tests passing** (`dotnet test VisiBiS.Tests/VisiBiS.Tests.csproj -c Release -p:Platform=x64`, 0 warnings, 0 errors).
  - Local staging/promotion scripts (`scripts/stage-testing.ps1`, `scripts/promote-release.ps1`) and GitHub Actions workflows (`.github/workflows/ci.yml`, `.github/workflows/release.yml`).
  - Published `v1.0.0` on `https://github.com/schallblick/VisiBiS` (branches `main` and `testing` synced at `e7b4d4f`, including standardized AI disclosure in `README.md` and MIT `LICENSE`), distributed via `schallblick/DalamudPlugins`.

---

## Open

- **Documentation accuracy:** `README.md` line 27 still claims `AllowUnsafeBlocks=false`, whereas `VisiBiS/VisiBiS.csproj` line 13 sets `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` for `NavigationService.TeleportAndFlagVendor`.
- **Dynamic job count in UI copy:** `ConfigWindow.cs:54` (`"The Balance (All 21 Jobs)"`) and `MainWindow.cs:210` (`"covers all 21 jobs"`) still hardcode `"21"` instead of `JobInfo.AllCombatJobs.Count`, which will look stale once Evercold 8.0 adds new combat jobs.
- **Etro combat mode detection:** `EtroParser.ParseGearsetJson` does not call `XivGearParser.DetectCombatMode(name, desc)`, so imported Etro sets always have `CombatModeKind.Unspecified`.
- **Automated test coverage boundaries:** Only pure models/parsers/calculators are covered by `VisiBiS.Tests` (14 tests). Runtime services (`DiskCacheService`, `BisCatalogService`, `AcquisitionService.WorldToMapCoordinates`, `GameDataService.ToRoman`/`AbbreviateStat`) have pure helper methods or mockable seams that are not yet unit-tested.
- **No `v1.0.1` / `testing` release cycle started yet:** `main` and `testing` are currently at the same commit (`e7b4d4f`).

---

## Known Bugs

1. **Off-framework-thread `IPlayerState` access on sheet load (`VisiBiS/Windows/MainWindow.cs:2410` → `2197–2235` → `InventoryTrackerService.cs:148–149`):**
   - `SelectCatalogEntry` invokes `SyncActiveSetToIpc()` from inside `Task.Run(...)` after `LoadSheetAsync` completes. `SyncActiveSetToIpc()` calls `inventoryTracker.BuildUpgradeRecommendations(...)`, which reads `playerState.IsLoaded` and `playerState.ClassJob.RowId`. Reading `IPlayerState` off the framework thread risks stale reads or thread-affinity issues in Dalamud; `SyncActiveSetToIpc()` should be marshaled to `IFramework.RunOnFrameworkThread` or driven from a dirty flag during `Draw()`/`OnFrameworkUpdate`.
2. **Stale `VisiBiS.GetUpgradeSimulationJson` IPC right after first open (`VisiBiS/Services/AcquisitionService.cs:74–105`, `MainWindow.cs:2197`):**
   - `AcquisitionService.EnsureIndexedAsync()` finishes asynchronously on a background thread, and `MainWindow.GetOrBuildActiveSetViewModel` invalidates the UI cache via `AcquisitionReady`, **but** nothing re-invokes `SyncActiveSetToIpc()` when indexing completes. If a BiS sheet loads before indexing finishes, companion **VisiGate** receives `"Indexing FFXIV vendor & duty data..."` and `CanAffordNow = false` until the next inventory event or tab switch.
3. **Duplicate ring item ID collision in `VisiBiS.GetActiveSetMelds` IPC (`VisiBiS/Windows/MainWindow.cs:2223–2228`):**
   - `orderedMelds[item.ItemId] = item.MateriaItemIds.ToArray()` keys by gear `ItemId`. When a set uses two identical non-unique rings (e.g., crafted pentamelded rings) with different melds in Ring L vs. Ring R, the second ring overwrites the first in the published IPC dictionary. (Preserving the existing channel for backwards compatibility means any fix must stay additive or keep a non-breaking format.)

---

## Decisions + Why

- **Direct `<Compile Include>` in `VisiBiS.Tests.csproj` instead of `<ProjectReference>`:**
  - *Why:* `VisiBiS.csproj` uses `Dalamud.NET.Sdk/15.0.0`, which requires Dalamud assemblies (`DalamudLibPath`). Compiling pure models/parsers directly lets `dotnet test` run anywhere (including clean CI runners) in ~1–4 seconds without game files.
- **Keep `AllowUnsafeBlocks=true` strictly scoped to `NavigationService.TeleportAndFlagVendor`:**
  - *Why:* Dalamud API 15 does not expose a managed teleport method; standalone teleport (when Lifestream is not installed) requires calling `FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance()->Teleport(aetheryteId, subIndex)`. All inventory/gear reads remain 100% managed via `IGameInventory`.
- **Prefer Lifestream IPC before native `Telepo` (`NavigationService.cs:160–170`):**
  - *Why:* Respects user Aetheryte ticket settings and cross-zone/plugin workflows when Lifestream is installed while still working standalone out of the box.
- **Separate companion plugin **VisiGate** over Dalamud IPC (`PluginInteropService.cs`) instead of bundling duty checklists into VisiBiS:**
  - *Why:* Clean separation of concerns (BiS/melding/upgrades vs. endgame duty unlocks/readiness), with 3-second throttled IPC probes to avoid per-frame `IpcNotReadyError` churn.
- **Defer `Rarity == 4` / `RelicQuest` weapons behind non-relic upgrades (`UpgradePriorityCalculator.cs:96–103`, `InventoryTrackerService.cs:212–214`):**
  - *Why:* Relics are only BiS at their final multi-step stage; newly endgame players get faster iLvl/stat gains from tomestone/crafted/raid pieces while chipping away at the relic. Checking `Rarity == 4` (rather than `RelicStats.Count > 0`) avoids misclassifying Evercold 8.0 customizable raid gear as a relic grind.
- **Shared `schallblick/DalamudPlugins` repository for `pluginmaster.json`:**
  - *Why:* Users add a single Custom Plugin Repository URL in Dalamud to install and update both **VisiBiS** and **VisiGate** across Stable and Testing channels.

---

## Failed Approaches

- **Direct HTTP scraping of Icy Veins:** Blocked by Cloudflare anti-bot verification. Rather than violating Dalamud/community rules by bypassing anti-bot gates, VisiBiS provides the `+ Import URL` panel accepting embedded XIVGear/Etro links copied from Icy Veins or Discord.
- **Pointing Dalamud Dev Plugin Locations at `./visibis.testing/` folder:** Dalamud API 15 requires selecting the explicit `.dll` file (`./visibis.testing/VisiBiS.dll`) alongside `VisiBiS.json`; `scripts/stage-testing.ps1` copies all `.dll`/`.json`/`.pdb` outputs and prints the exact `.dll` path.
- **Using SVG (`assets/icon.svg`) for Dalamud `IconUrl`:** Dalamud's Plugin Installer renders PNG icons, not SVG. Generated a 256×256 `assets/icon.png` for `VisiBiS.json`'s `IconUrl` while keeping `assets/icon.svg` for `README.md`.
- **Running `dotnet build VisiBiS.csproj` in GitHub Actions without `DalamudLibPath`:** Fails on `windows-latest` because XIVLauncher/Dalamud isn't installed on the runner. Both `ci.yml` and `release.yml` fetch the live Dalamud release zip from `https://kamori.goats.dev/Dalamud/Release/VersionInfo?track=release` and pass `-p:DalamudLibPath=...`.
- **Claiming `AllowUnsafeBlocks=false` while supporting standalone teleport:** Adding the standalone `Telepo.Instance()->Teleport(...)` fallback required enabling `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in `VisiBiS.csproj` (the `README.md` compliance bullet was left behind and needs updating).

---

## Next 3 Steps

1. **Fix the two IPC/threading bugs (`MainWindow.cs` + `AcquisitionService.cs`):**
   - Marshal `SyncActiveSetToIpc()` onto the framework thread (inject `IFramework` or set a `pendingIpcSync` flag flushed in `Draw()`), so `IPlayerState` is never accessed from `Task.Run`.
   - Add an `IndexReady` event (or callback) on `AcquisitionService`—or trigger `SyncActiveSetToIpc()` in `MainWindow.GetOrBuildActiveSetViewModel` when `AcquisitionReady` transitions `false → true`—so **VisiGate** immediately receives resolved vendor/affordability data after startup indexing finishes.
2. **Clean up minor docs & Evercold 8.0 polish:**
   - Update `README.md:27` to accurately document `AllowUnsafeBlocks=true` (scoped strictly to standalone `Telepo` fallback) instead of `AllowUnsafeBlocks=false`.
   - Replace hardcoded `"21"` job counts in `ConfigWindow.cs:54` and `MainWindow.cs:210` with dynamic `JobInfo.AllCombatJobs.Count`, and wire `XivGearParser.DetectCombatMode` into `EtroParser.ParseGearsetJson`.
3. **Expand unit tests & verify via `.\scripts\stage-testing.ps1`:**
   - Add unit tests in `VisiBiS.Tests` covering `DiskCacheService` (read/write/TTL/prune), `AcquisitionService.WorldToMapCoordinates`, `GameDataService.ToRoman`/`AbbreviateStat`, and Etro combat mode detection, then run `.\scripts\stage-testing.ps1` and smoke-test in-game before cutting `v1.0.1-testing.1` / `v1.0.1`.
