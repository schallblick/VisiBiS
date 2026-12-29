<img src="assets/icon.svg" width="64" height="64" alt="VisiBiS">

# VisiBiS

An in-game **Final Fantasy XIV** [Dalamud](https://dalamud.dev/) plugin (API 15 / .NET 10) for browsing **Best-in-Slot (BiS)** gearsets across every combat job and tier in a clean, scannable ImGui window.

> [!NOTE]
> **AI-Built Project:** This project was conceived, directed, and tested by a human maintainer ([@schallblick](https://github.com/schallblick)), with the source code and documentation primarily written using AI coding agents. See [AI Disclosure](#ai-disclosure) below for details.

## Features

- **All 21 Combat Jobs** grouped by role (Tanks, Healers, Melee DPS, Physical Ranged, Magical Ranged) with official FFXIV job icons and optional auto-detection of your currently equipped job.
- **Multiple Community BiS Sources**:
  - **The Balance** (`thebalanceffxiv.com`): Live curated BiS guides covering all 21 jobs, including Current Savage, Progression, Ultimates (FRU, TOP, DSR, TEA, UWU, UCoB, etc.), and Criterion sets.
  - **XIVGear Static BiS** (`staticbis.xivgear.app` / `api.xivgear.app`): Direct access to XIVGear's community static BiS index with computed GCD & stat breakdowns.
  - **Custom URL Importer (XIVGear & Etro)**: Paste any `xivgear.app` or `etro.gg` URL (or text containing links copied from **Icy Veins**, Discord, or custom sheets) to add them straight into your in-game browser.
    > **Note on Icy Veins:** Icy Veins protects direct automated HTTP requests behind Cloudflare anti-bot verification. In accordance with Dalamud & community guidelines, VisiBiS does not bypass anti-bot protections; instead, copy any embedded XIVGear or Etro link from an Icy Veins guide into VisiBiS's **+ Import URL** panel.
- **Automatic Gear Comparison & Next Upgrade Advisor**:
  - Automatically detects your currently equipped gear (when on that job) or highest-iLvl equippable gear in your Armoury Chest/Bags, compares every slot against the selected BiS set, and ranks your **most important next upgrades** by FFXIV stat-budget impact (`Weapon > Body/Legs > Head/Hands/Feet > Accessories` × iLvl gain).
  - Resolves exact **Vendor NPCs, Zone & `(X, Y)` coordinates, Tomestone / Raid Book / Totem costs** (with live owned currency/token counts), **Augmentation base items**, **Crafting jobs**, and **Raid / Relic / Ultimate drop guidance** directly from FFXIV's Lumina game data.
  - One-click **`Flag on Map`** (opens your in-game map directly to the vendor pin + prints `<flag>` in chat) and **`Teleport & Flag`** (user-triggered teleport to the nearest attuned Aetheryte + map pin).
- **Crystal-Clear Slot-by-Slot Melding & Meld Guide**:
  - Every gear piece displays its recommended materia in exact slot order (`[1]`, `[2]` Guaranteed vs `[3*]`, `[4*]`, `[5*]` Overmeld) with FFXIV materia icons, stat bonuses, and live per-slot match indicators.
  - Dedicated **Step-by-Step Meld Guide** tab shows explicit `Slot 1`–`Slot 5` columns per piece with **"Hide fully melded"** and **"Owned pieces only"** filters so pieces clear out as you meld them.
- **Exportable Materia Shopping List & Plugin Interop**:
  - Scope selector for **To Buy (Unmelded − In Bags)**, **All Unmelded**, or **Full Set**, with guaranteed vs. overmeld slot breakdowns.
  - **Direct Allagan Tools IPC**: One-click **Send to Allagan Tools** (creates or appends to a tracked Allagan Tools list via `AllaganTools.AddNewCraftList` / `AllaganTools.AddItemToCraftList`).
  - **Teamcraft & Clipboard Exports**: Open directly in [FFXIV Teamcraft](https://ffxivteamcraft.com/) (`https://ffxivteamcraft.com/import/{base64}`), or copy clean `Nx Item Name` text, Teamcraft URL, structured JSON, or CSV.
  - **VisiBiS Public Dalamud IPC**: Exposes `VisiBiS.ApiVersion`, `VisiBiS.GetActiveJob`, `VisiBiS.GetActiveSetName`, `VisiBiS.GetShoppingList`, `VisiBiS.GetFullMateriaList`, `VisiBiS.GetActiveSetMelds`, and `VisiBiS.ShoppingListChanged` for third-party wishlist, shopping, or melding plugins.

## Dalamud & Community Guidelines Compliance

- Built on **`Dalamud.NET.Sdk/15.0.0`** (`net10.0-windows`, `x64`, `AllowUnsafeBlocks=false`).
- **Strictly read-only**: No memory writes, no packet manipulation, no automated equips/melds, and zero server polling.
- **Zero main-thread blocking**: All HTTP requests and parsing execute asynchronously off the framework thread with polite `User-Agent`, concurrency limiting, and local disk caching (configurable TTL, default 12 hours, with graceful stale-cache offline fallback).
- **Privacy first**: No telemetry or character data is ever sent over the network; inventory comparison runs 100% locally.

## Installing in Dalamud (Custom Plugin Repository)

1. In FFXIV, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add the shared custom repository URL (includes both **VisiBiS** and **VisiGate**):
   ```
   https://raw.githubusercontent.com/schallblick/DalamudPlugins/main/pluginmaster.json
   ```
3. Click **+** and **Save**, then open `/xlplugins` and install **VisiBiS** (and optionally **VisiGate**).
   - Enable **"Get plugin testing builds"** on VisiBiS in `/xlplugins` if you want pre-release testing builds (`v*-testing.*`).

## Companion Plugin: VisiGate (Optional)

**[VisiGate](https://github.com/schallblick/VisiGate)** is a separate standalone companion plugin hosted in the same custom Dalamud repository above, linked with **VisiBiS** over Dalamud IPC:

- Provides a one-stop **Roulette & Endgame Unlock Checklist** (dungeons, trials, raids, prerequisite quest chains, questgiver teleport) plus **High-End Readiness & Learning iLvl** tracking.
- Both plugins work independently, and each clearly displays an optional notice when the other isn't installed. When both are loaded in Dalamud, **VisiBiS** shows a live **VisiGate** readiness bar in `Next Upgrades` and feeds your upgrade roadmap to **VisiGate** for *"after buying these X upgrades you'll meet iLvl Y"* simulations.

## In-Game Commands

- `/visibis` or `/bis` — Toggle the main BiS browser window.
- `/visibis config` — Open VisiBiS settings.

## Development, Local Testing & Release Workflow

Prerequisites: [.NET 10 SDK](https://dotnet.microsoft.com/) and an installed XIVLauncher / Dalamud (`dev` hooks at `%APPDATA%\XIVLauncher\addon\Hooks\dev`).

### Branch & Folder Model
- **`testing` branch** → Active development and pre-releases (`v1.0.1-testing.1`).
- **`main` branch** → Verified, stable releases (`v1.0.0`, `v1.0.1`, …).
- **`visibis.testing/`** (gitignored) → Local staging folder loaded via Dalamud Dev Plugin Locations (`visibis.testing\VisiBiS.dll`).
- **`visibis.release/`** (gitignored) → Clean local release bundle populated on promotion.

### 1. One-Time Dalamud Setup
1. Open `/xlsettings` in FFXIV → **Experimental** → **Dev Plugin Locations**.
2. Click **Select Dev Plugin DLL** and choose: `...\visibis\visibis.testing\VisiBiS.dll` *(Dalamud requires the `.dll` path and automatically reads `VisiBiS.json` beside it)*.
3. Save settings, then open `/xlplugins` → **Dev Tools** tab → enable **VisiBiS**.

### 2. Stage for Local Testing (after any change)
```powershell
# Runs all unit tests, builds Release|x64, and populates ./visibis.testing/
.\scripts\stage-testing.ps1
```
Then reload **VisiBiS** in `/xlplugins` → **Dev Tools** to test in-game.

### 3. Promote Verified Testing Build to Release
```powershell
# Stage clean release bundle into ./visibis.release/ only:
.\scripts\promote-release.ps1

# Or merge 'testing' -> 'main', create tag v1.0.0, and stage ./visibis.release/:
.\scripts\promote-release.ps1 -MergeToMain -TagVersion "1.0.0"
git push origin main --tags
```

## AI Disclosure

- **Direction & Verification (Human):** Product design, feature decisions, in-game testing, and final release ownership are handled by [@schallblick](https://github.com/schallblick).
- **Implementation (AI):** The codebase, tests, and documentation were largely generated and iterated on using AI coding agents under human guidance.
- **Accountability:** This notice is provided for transparency of origin, not as a liability waiver. The maintainer remains accountable for the project and welcomes code reviews, bug reports, issues, and pull requests.

## License

Licensed under the [MIT License](LICENSE).
