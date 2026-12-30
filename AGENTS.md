# VisiBiS — Project Agent Guidelines

> **Branch notice for agents:** The authoritative, up-to-date `AGENTS.md` and `HANDOFF.md` live on the **`testing`** branch (`origin/testing`). Always switch to and pull `testing` before starting work—`main` only holds promoted releases and may lag behind.

## Local Testing & Release Workflow
- **Active development branch:** Always work on the `testing` branch unless explicitly asked otherwise.
- **After every code change:** Run `.\scripts\stage-testing.ps1` before finishing. This runs the full `VisiBiS.Tests` suite, builds `Release|x64`, and refreshes `./visibis.testing/` (Dalamud loads `./visibis.testing/VisiBiS.dll` via Dev Plugin Locations).
- **Release promotion:** Only run `.\scripts\promote-release.ps1` (or merge `testing` → `main`, commit, tag, or push) after the user explicitly confirms in-game testing passed and approves the release/git action.
- **Gitignored staging folders:** Never commit `./visibis.testing/` or `./visibis.release/`.

## Key Commands
```powershell
# Run unit tests, build Release|x64, and update ./visibis.testing/ for Dalamud
.\scripts\stage-testing.ps1

# Stage clean release bundle only (no git branch changes)
.\scripts\promote-release.ps1

# Promote verified testing branch -> main and tag (requires explicit user approval)
.\scripts\promote-release.ps1 -MergeToMain -TagVersion "1.0.0"
```

## Plugin & Companion Conventions
- Target **Dalamud API 15 / .NET 10 (`Dalamud.NET.Sdk/15.0.0`)**; keep all network I/O and Lumina indexing off the main framework thread and strictly read-only (teleport/map actions must only run on explicit user click).
- Preserve backwards-compatible Dalamud IPC channels (`VisiBiS.ApiVersion`, `VisiBiS.GetActiveJob`, `VisiBiS.GetActiveSetName`, `VisiBiS.GetShoppingList`, `VisiBiS.GetFullMateriaList`, `VisiBiS.GetActiveSetMelds`, `VisiBiS.GetUpgradeSimulationJson`, `VisiBiS.OpenMainWindow`, `VisiBiS.ShoppingListChanged`) used by the companion **VisiGate** plugin and third-party consumers.
- Keep **FFXIV 8.0 (*Evercold*)** future-proofing intact: dynamic Lumina `ClassJob` discovery, dynamic `ClassJobCategory` checks, level-aware stat floors, dual-mode (`Evolved`/`Reborn`) set tags, and `Rarity == 4`-based Relic detection.
