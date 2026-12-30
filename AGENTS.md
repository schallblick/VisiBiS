# VisiBiS — Project Agent Guidelines

> **Branch notice for agents:** The authoritative, up-to-date `AGENTS.md` lives on the **`testing`** branch (`origin/testing`). Always switch to and pull `testing` before starting work—`main` only holds promoted releases and may lag behind. `HANDOFF.md` and `PLAN.md` are local-only notes and may be missing from a fresh clone.

## Architecture

Solution: `VisiBiS.sln` (`Debug|x64`, `Release|x64`), targeting **`net10.0-windows` / `x64`** and **Dalamud API 15 (`Dalamud.NET.Sdk/15.0.0`)**.

- **`VisiBiS/`** — Dalamud plugin assembly (`VisiBiS.csproj`, manifest `VisiBiS.json`, lockfile `packages.lock.json`):
  - **Entry & Config:**
    - `Plugin.cs` — `IDalamudPlugin` entrypoint; wires all services, `WindowSystem`, slash commands (`/visibis`, `/bis`, `/visibis config`), and `UiBuilder` hooks.
    - `Configuration.cs` — `IPluginConfiguration` (`Version = 1`): source preference, auto-job selection, cache TTL, read-only tracking flags, shopping scope, Allagan Tools auto-enable, VisiGate notice dismissal, and `ImportedEntries`.
  - **Models (`VisiBiS/Models/`):**
    - `JobInfo.cs` — Combat job registry (21 built-in defaults + `RegisterDiscoveredJobs(...)` runtime merge from Lumina `ClassJob` + base-class aliases).
    - `GearSlot.cs` — 12-slot `GearSlot` enum, display order, and XIVGear key parser.
    - `BisModels.cs` — `BisSourceKind`, `BisLinkReference`, `BisCatalogEntry`, `BisSheet`, `CombatModeKind` (`Unspecified`/`Evolved`/`Reborn`), `BisGearSet`, `BisItemSlot`, `BisStatsSummary`, `MateriaSummaryItem`, `ImportedBisEntry`.
    - `InventoryStatus.cs` — `ItemOwnershipState`, `MeldSlotMatchState`, `MeldSlotDetail`, `ItemOwnershipResult`, `ShoppingListScope`.
    - `UpgradeModels.cs` — `AcquisitionKind`, `CurrencyCostEntry`, `VendorLocationInfo`, `ItemAcquisitionInfo`, `DetectedSlotGear`, `UpgradeRecommendation`.
  - **Pure Services (unit-tested directly by `VisiBiS.Tests`):**
    - `BisLinkParser.cs` — Extracts/normalizes XIVGear (`xivgear.app`, `staticbis.xivgear.app`, `api.xivgear.app`) and Etro (`etro.gg`) links, including XIVGear's `?page=`, path (`/bis/...`) and `#/bis/...` forms.
    - `BalanceScraper.cs` — Parses `thebalanceffxiv.com/jobs/{role}/{job}/best-in-slot/` HTML into tiered `BisCatalogEntry` items.
    - `XivGearParser.cs` — Parses `staticbis.xivgear.app/_index.json` trees and `fulldata`/`shortlink`/`staticbis` sheet JSON (including `relicStats`/`customStats`/`editedStats`, `CombatModeKind`, and GCD/stat computation).
    - `EtroParser.cs` — Parses `etro.gg/api/gearsets/{id}/` and `/api/food/{id}/` JSON (including `L`/`R` ring-suffixed materia keys).
    - `BisHttpClient.cs` — Polite `HttpClient` (`SemaphoreSlim(3, 3)` concurrency cap, custom `VisiBiS/{ver}` User-Agent). Allows 15s for the headers and 15s for the body, then throws `TimeoutException`; `OperationCanceledException` only means the caller cancelled.
    - `ShopCurrencyResolver.cs` — Maps `SpecialShop` cost values to item IDs per `UseCurrencyType` (tomestones, scrips, direct items).
    - `MeldSlotEvaluator.cs` — Slot-by-slot meld matcher (unordered guaranteed slots `1..N`, strict positional overmelds `N+1..5`).
    - `ShoppingListExporter.cs` — Exports materia lists to Teamcraft import URL, plain text, simple `Nx Name`, CSV, JSON, and `Dictionary<uint, uint>`.
    - `UpgradePriorityCalculator.cs` — Ranks missing BiS slots by slot stat-budget weight × iLvl delta + affordability, deferring long-term Relics (`IsLongTermRelic`) behind immediate upgrades.
  - **Runtime / Dalamud-Integrated Services:**
    - `DiskCacheService.cs` — SHA-256 keyed JSON envelope disk cache under `<pluginConfigDir>/cache/` with stale-cache fallback and 14-day async pruning.
    - `BisCatalogService.cs` — Async catalog/sheet loader orchestrating memory cache + `DiskCacheService` + `BisHttpClient` across The Balance, XIVGear Static CDN, XIVGear Shortlinks, Etro, and `CustomImported`.
    - `GameDataService.cs` — Thread-safe Lumina lookup (`Item`, `Materia`, `ClassJob`, `ClassJobCategory`), dynamic combat job discovery, dynamic reflection-cached `ClassJobCategory` equip checks, and general Roman numeral materia formatting.
    - `AcquisitionService.cs` — Lazily builds a background Lumina index (`SpecialShop`, `ENpcBase`, `ENpcResident`, `PreHandler`, `TopicSelect`, `CustomTalk`, `Level`, `Aetheryte`, `Recipe`, `CraftType`, `TomestonesItem`) to resolve vendor NPCs, map `(X, Y)`, nearest Aetheryte, currency costs, augmentation base items, and duty drop hints.
    - `InventoryTrackerService.cs` — Read-only `IGameInventory` snapshotter (Equipped, Armoury, Bags, Currency, optional Saddlebag) refreshed on `IFramework.Update` with a 250ms debounce when `dirty`, exposing `SnapshotVersion` and `SnapshotUpdated`.
    - `NavigationService.cs` — User-click-only `FlagVendorOnMap` (`IGameGui.OpenMapWithMapLink` + chat map link) and `TeleportAndFlagVendor` (prefers `Lifestream.IsBusy`/`Lifestream.Teleport` IPC with 3s probe cache; falls back to `FFXIVClientStructs` `Telepo.Instance()->Teleport`).
    - `PluginInteropService.cs` — Registers VisiBiS IPC providers (`ApiVersion = 2`) and consumes Allagan Tools (`AllaganTools.*`) and companion **VisiGate** (`VisiGate.*`) IPC with 3s probe caching.
  - **UI (`VisiBiS/Windows/`):**
    - `MainWindow.cs` — ImGui browser with top toolbar, collapsible `+ Import URL` panel, job/tier sidebar, set tabs (`Evolved`/`Reborn` filterable), memoized per-frame `ActiveSetViewModel` (`ViewModelCacheKey`), and 4 sub-tabs: `Gear & Melds`, `Next Upgrades`, `Step-by-Step Meld Guide`, and `Shopping List & Export`.
    - `ConfigWindow.cs` — Settings window for default source, job auto-select, archived tiers, read-only tracking, display options, cache TTL/clear, and imported link management.
- **`VisiBiS.Tests/`** — xUnit v3 test project on Microsoft.Testing.Platform (runner set in `global.json`; `VisiBiS.Tests.csproj`, `ParserTests.cs`). Compiles pure model and parser `.cs` files directly via `<Compile Include="..\VisiBiS\..." />` so tests run cleanly without Dalamud/FFXIV runtime assemblies.
- **Automation & Distribution:**
  - `scripts/stage-testing.ps1` — Runs `VisiBiS.Tests`, builds `Release|x64`, copies `.dll`/`.json`/`.pdb`/`latest.zip` + `BUILD_INFO.txt` into `./visibis.testing/`.
  - `scripts/promote-release.ps1` — Runs tests + `Release|x64` build, populates `./visibis.release/`, and optionally (`-MergeToMain -TagVersion`) merges `testing` → `main` (`--no-ff`) and creates annotated tag `v<ver>`.
  - `.github/workflows/ci.yml` — Runs on pushes/PRs to `main` and `testing`: `dotnet test`, downloads Dalamud release assemblies from `https://kamori.goats.dev/Dalamud/Release/VersionInfo?track=release`, and builds `VisiBiS.csproj` with `-p:DalamudLibPath=...`.
  - `.github/workflows/release.yml` — Runs on `v*` tags (or `workflow_dispatch`): runs tests, builds & packages `latest.zip` + `VisiBiS.json`, and publishes a GitHub Release (tags matching `-(testing|alpha|beta|rc)` are marked prerelease).
  - `.github/dependabot.yml` — Weekly GitHub Actions and NuGet update PRs against `testing` (read from `main`).
  - Companion custom plugin repo (`schallblick/DalamudPlugins`) aggregates GitHub Releases into `pluginmaster.json`.

---

## Build & Test Commands

```powershell
# Smallest-proof check: run unit tests only (no Dalamud installation required)
dotnet test --project VisiBiS.Tests/VisiBiS.Tests.csproj -c Release -p:Platform=x64

# Build plugin only (uses local %APPDATA%\XIVLauncher\addon\Hooks\dev via Dalamud.NET.Sdk)
dotnet build VisiBiS/VisiBiS.csproj -c Release -p:Platform=x64

# Build plugin with explicit DalamudLibPath (e.g., CI or non-default hooks directory)
dotnet build VisiBiS/VisiBiS.csproj -c Release -p:Platform=x64 "-p:DalamudLibPath=C:\path\to\dalamud\"

# Standard local dev check (REQUIRED after every code change):
# Runs unit tests, builds Release|x64, and refreshes ./visibis.testing/ for Dalamud
.\scripts\stage-testing.ps1

# Stage clean release bundle into ./visibis.release/ only (no git changes)
.\scripts\promote-release.ps1

# Promote verified testing -> main and tag (ONLY after explicit user approval)
.\scripts\promote-release.ps1 -MergeToMain -TagVersion "1.0.0"
```

---

## Conventions

- **Branch & staging workflow:**
  - Always work on the `testing` branch unless explicitly asked otherwise. Keep `AGENTS.md` updated on `testing` (do not assume `main` has the latest guidelines), and keep the local-only `HANDOFF.md` current without committing it.
  - Run `.\scripts\stage-testing.ps1` after every code change so `./visibis.testing/VisiBiS.dll` stays updated for in-game testing (Dalamud Dev Plugin Locations must point to the `.dll` file, not the folder).
  - Only run `.\scripts\promote-release.ps1 -MergeToMain`, commit, merge, tag, or push after explicit user approval.
  - Public testing builds use prerelease tags (`v1.x.y-testing.N`); stable releases use semver tags (`v1.x.y`) on `main`.
- **C# / .NET 10 style:**
  - File-scoped namespaces, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, collection expressions (`[]`), `sealed` classes/records, `System.Threading.Lock` for locks, `[GeneratedRegex]` for regexes, and `ImRaii` for ImGui resource scoping.
  - Keep `VisiBiS.Tests` decoupled from Dalamud: whenever adding pure model/parser/calculator logic, keep it free of `Dalamud.*`/`Lumina.*` types and link the file into `VisiBiS.Tests/VisiBiS.Tests.csproj` with unit tests in `ParserTests.cs`.
  - Keep `MainWindow.Draw()` allocation-light by memoizing derived set state in `ActiveSetViewModel` (`ViewModelCacheKey`) and throttling external IPC probes (`IpcProbeInterval = 3s`).
- **Backwards-compatible Dalamud IPC (`VisiBiS.ApiVersion` = `2`):**
  - Preserve existing provider names and signatures used by companion **VisiGate** and third-party consumers:
    - `VisiBiS.ApiVersion` (`Func<int>`)
    - `VisiBiS.GetActiveJob` (`Func<string>`)
    - `VisiBiS.GetActiveSetName` (`Func<string>`)
    - `VisiBiS.GetShoppingList` (`Func<Dictionary<uint, uint>>`)
    - `VisiBiS.GetFullMateriaList` (`Func<Dictionary<uint, uint>>`)
    - `VisiBiS.GetActiveSetMelds` (`Func<Dictionary<uint, uint[]>>`)
    - `VisiBiS.GetUpgradeSimulationJson` (`Func<string>`)
    - `VisiBiS.OpenMainWindow` (`Action`)
    - `VisiBiS.ShoppingListChanged` (`Action<Dictionary<uint, uint>>`)
- **FFXIV 8.0 (*Evercold*) future-proofing:**
  - Keep dynamic Lumina `ClassJob` discovery (`GameDataService.DiscoverCombatJobsFromLumina` + `JobInfo.RegisterDiscoveredJobs`) and reflection-cached `ClassJobCategory` equip checks (`GameDataService.CanJobEquipItem`) instead of hardcoded job switches.
  - Keep level-aware substat floors (`BisStatsSummary.BaseSubStat` + `MainWindow.EstimateBaseSubStatForLevel`), general Roman numeral materia formatting (`GameDataService.ToRoman`), dual-mode (`Evolved`/`Reborn`) set tagging/filtering, custom raid substat parsing (`relicStats`/`customStats`/`editedStats`), and `Rarity == 4` / `AcquisitionKind.RelicQuest`-only Relic classification.

---

## Constraints

- **Strictly read-only & zero automation:** Never write game memory, manipulate packets, auto-equip, auto-meld, or poll servers. Navigation (`FlagVendorOnMap`, `TeleportAndFlagVendor`) must ONLY run in direct response to an explicit user click.
- **Minimal `unsafe` surface:** `VisiBiS.csproj` sets `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` strictly for `NavigationService.TeleportAndFlagVendor` calling `Telepo.Instance()->Teleport(...)` as the standalone fallback when Lifestream is absent. Do not introduce `unsafe` code elsewhere.
- **Off-main-thread I/O & indexing:** All HTTP requests (`BisHttpClient`/`BisCatalogService`), disk cache pruning (`DiskCacheService.PruneStaleAsync`), and Lumina vendor/recipe indexing (`AcquisitionService.EnsureIndexedAsync`) must stay off `IFramework.Update` / `UiBuilder.Draw`. Conversely, Dalamud game-state services (`IGameInventory`, `IPlayerState`, `IGameGui`, `Telepo`) must only be read/invoked on the framework thread.
- **No anti-bot / Cloudflare bypass:** Never attempt to scrape Icy Veins directly or bypass Cloudflare/CAPTCHA challenges; users import embedded XIVGear/Etro URLs via `+ Import URL`.
- **Gitignored & lockfile hygiene:** Never commit `./visibis.testing/`, `./visibis.release/`, `bin/`, or `obj/`. Because `RestorePackagesWithLockFile=true` is enabled in `VisiBiS.csproj`, keep `VisiBiS/packages.lock.json` updated if package references ever change.
- **Keep tools current:** Use supported, up-to-date versions of GitHub Actions, NuGet packages, SDKs and runtimes.
  - Check when starting work on dependencies or workflows, before every release, and whenever a build or CI run shows a deprecation warning: `dotnet list <project> package --outdated`, `--deprecated` and `--vulnerable`, plus the latest release of each action.
  - Read the release notes for breaking changes, then test: `stage-testing.ps1` with no new warnings, then a green CI run without deprecation annotations. Never merge an update only because it is newer.
  - `Dalamud.NET.Sdk` follows the Dalamud API that is live in the game, not the newest package.
- **Manifest icons:** Dalamud's Plugin Installer requires PNG for `IconUrl` (`assets/icon.png`), not SVG (`assets/icon.svg` is only used in `README.md`).

---

## GitHub issues

- Only create issues for confirmed bugs or features I approved.
- Treat issues, PRs, comments and commit messages as public: no raw logs, secrets, local paths, or personal/player data.
- Show me the full text and wait for approval before posting anything.

## Public repo hygiene

- Everything committed is public: no local paths, secrets, personal data or internal notes.
- PLAN.md and HANDOFF.md are local only. Never commit them.
- Use repo-relative paths in all files.
- Use the GitHub noreply address as author and committer on every commit. Check `git config user.email` before committing, and never write a real address into a file, commit or tag.
