using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using VisiBiS.Models;
using VisiBiS.Services;

namespace VisiBiS.Windows;

public sealed class MainWindow : Window, IDisposable
{
    private static readonly Vector4 ColorSuccess = new(0.38f, 0.86f, 0.48f, 1.0f);
    private static readonly Vector4 ColorOwned = new(0.45f, 0.78f, 0.98f, 1.0f);
    private static readonly Vector4 ColorWarning = new(0.96f, 0.78f, 0.34f, 1.0f);
    private static readonly Vector4 ColorOvermeld = new(0.96f, 0.42f, 0.38f, 1.0f);
    private static readonly Vector4 ColorGuaranteed = new(0.36f, 0.84f, 0.56f, 1.0f);
    private static readonly Vector4 ColorMissing = new(0.62f, 0.62f, 0.66f, 1.0f);
    private static readonly Vector4 ColorMuted = new(0.68f, 0.70f, 0.74f, 1.0f);
    private static readonly Vector4 ColorError = new(0.95f, 0.42f, 0.42f, 1.0f);
    private static readonly Vector4 ColorAccent = new(0.95f, 0.82f, 0.46f, 1.0f);
    private static readonly Vector4 ColorRelic = new(0.78f, 0.56f, 0.98f, 1.0f);

    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly Action openConfigWindow;
    private readonly BisCatalogService catalogService;
    private readonly GameDataService gameData;
    private readonly AcquisitionService acquisitionService;
    private readonly NavigationService navigationService;
    private readonly InventoryTrackerService inventoryTracker;
    private readonly PluginInteropService interopService;
    private readonly ITextureProvider textureProvider;
    private readonly IPlayerState playerState;
    private readonly IClientState clientState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;

    private readonly Lock stateLock = new();
    private CancellationTokenSource? catalogCts;
    private CancellationTokenSource? sheetCts;

    private JobInfo selectedJob;
    private BisSourceKind selectedSource;
    private List<BisCatalogEntry> catalogEntries = [];
    private BisCatalogEntry? selectedEntry;
    private BisSheet? currentSheet;
    private int selectedSetIndex;

    private bool isLoadingCatalog;
    private bool isLoadingSheet;
    private string? catalogError;
    private string? sheetError;
    private bool initializedOnOpen;

    // Import panel state
    private bool showImportPanel;
    private string importUrlBuffer = string.Empty;
    private string importLabelBuffer = string.Empty;
    private string importTierBuffer = "Imported";
    private int importJobIndex; // 0 = Current selected job, 1 = All jobs
    private string? importStatusMessage;
    private bool importStatusIsError;

    // Filter & Meld Guide state
    private string tierSearchFilter = string.Empty;
    private bool meldHideCompleted;
    private bool meldOwnedOnly;
    private CombatModeKind combatModeFilter = CombatModeKind.Unspecified;

    // Memoized per-frame view cache (invalidated only when active set, inventory version, or index state changes)
    private sealed record ViewModelCacheKey(
        BisGearSet Set,
        string JobAbbrev,
        long InventoryVersion,
        bool TrackInventory,
        bool LoggedIn,
        bool AcquisitionReady);

    private sealed record ActiveSetViewModel(
        Dictionary<GearSlot, ItemOwnershipResult> SlotEvaluations,
        List<MateriaSummaryItem> MateriaSummary,
        List<UpgradeRecommendation> UpgradeRecs,
        int OwnedCount,
        int EquippedCount,
        int FullyMeldedCount);

    private ViewModelCacheKey? cachedViewKey;
    private ActiveSetViewModel? cachedViewModel;

    // Shopping list & navigation feedback state
    private ShoppingListScope shoppingScope;
    private string? exportFeedbackMessage;
    private bool exportFeedbackIsError;
    private DateTimeOffset exportFeedbackUntilUtc = DateTimeOffset.MinValue;
    private List<AllaganToolsListEntry> cachedAllaganLists = [];
    private bool focusUpgradesTabNextFrame;

    public MainWindow(
        Configuration config,
        Action saveConfig,
        Action openConfigWindow,
        BisCatalogService catalogService,
        GameDataService gameData,
        AcquisitionService acquisitionService,
        NavigationService navigationService,
        InventoryTrackerService inventoryTracker,
        PluginInteropService interopService,
        ITextureProvider textureProvider,
        IPlayerState playerState,
        IClientState clientState,
        IChatGui chatGui,
        IPluginLog log)
        : base("VisiBiS — FFXIV Best-in-Slot Browser###VisiBiS_MainWindow", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.openConfigWindow = openConfigWindow;
        this.catalogService = catalogService;
        this.gameData = gameData;
        this.acquisitionService = acquisitionService;
        this.navigationService = navigationService;
        this.inventoryTracker = inventoryTracker;
        this.interopService = interopService;
        this.textureProvider = textureProvider;
        this.playerState = playerState;
        this.clientState = clientState;
        this.chatGui = chatGui;
        this.log = log;

        Size = new Vector2(1140, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(820, 500),
            MaximumSize = new Vector2(2560, 1600),
        };

        selectedSource = config.DefaultSource;
        selectedJob = JobInfo.FindByAbbreviation(config.LastSelectedJob) ?? JobInfo.AllCombatJobs[0];
        shoppingScope = config.DefaultShoppingScope;

        this.inventoryTracker.SnapshotUpdated += SyncActiveSetToIpc;
    }

    public override void OnOpen()
    {
        inventoryTracker.MarkDirty();
        acquisitionService.EnsureIndexedAsync();

        if (config.AutoSelectCurrentJob && TryGetPlayerCombatJob(out var currentJob))
        {
            if (selectedJob != currentJob)
            {
                selectedJob = currentJob;
                initializedOnOpen = false;
            }
        }

        if (!initializedOnOpen)
        {
            initializedOnOpen = true;
            RequestCatalogLoad(forceRefresh: false);
        }
    }

    public void ReloadCurrentCatalog(bool forceRefresh = false)
    {
        RequestCatalogLoad(forceRefresh);
    }

    public override void Draw()
    {
        DrawTopToolbar();
        ImGui.Separator();

        if (showImportPanel)
        {
            DrawImportPanel();
            ImGui.Separator();
        }

        var scale = ImGuiHelpers.GlobalScale;
        var sidebarWidth = 245f * scale;

        using (var leftPane = ImRaii.Child("VisiBiS_Sidebar", new Vector2(sidebarWidth, 0), true))
        {
            if (leftPane.Success)
                DrawSidebar();
        }

        ImGui.SameLine();

        using (var rightPane = ImRaii.Child("VisiBiS_Content", Vector2.Zero, false))
        {
            if (rightPane.Success)
                DrawMainContent();
        }
    }

    private void DrawTopToolbar()
    {
        var scale = ImGuiHelpers.GlobalScale;

        DrawSourceButton("The Balance", BisSourceKind.TheBalance, "Live curated BiS guides from thebalanceffxiv.com (covers all 21 jobs)");
        ImGui.SameLine();
        DrawSourceButton("XIVGear Static", BisSourceKind.XivGearStatic, "Direct catalog from staticbis.xivgear.app CDN");
        ImGui.SameLine();
        var importedCount = config.ImportedEntries.Count;
        DrawSourceButton(
            importedCount > 0 ? $"Imported ({importedCount})" : "Imported",
            BisSourceKind.CustomImported,
            "Custom XIVGear & Etro links you imported (e.g. from Icy Veins or Discord)");

        ImGui.SameLine(0, 14f * scale);

        var canDetect = TryGetPlayerCombatJob(out var playerJob);
        using (ImRaii.Disabled(!canDetect))
        {
            var btnLabel = canDetect ? $"My Job ({playerJob!.Abbreviation})" : "My Job";
            if (ImGui.Button(btnLabel) && playerJob != null)
            {
                SelectJob(playerJob);
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canDetect
                ? $"Switch to your currently equipped job ({playerJob!.Name})"
                : "Log in on a combat job to auto-detect.");
        }

        ImGui.SameLine();

        using (var col = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.24f, 0.44f, 0.66f, 0.85f), showImportPanel))
        {
            if (ImGui.Button(showImportPanel ? "Close Import" : "+ Import URL"))
            {
                showImportPanel = !showImportPanel;
                importStatusMessage = null;
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Import any XIVGear or Etro link (including links copied from Icy Veins or Discord).");

        var rightButtonsWidth = 148f * scale;
        var availX = ImGui.GetContentRegionAvail().X;
        if (availX > rightButtonsWidth)
            ImGui.SameLine(ImGui.GetCursorPosX() + availX - rightButtonsWidth);
        else
            ImGui.SameLine();

        using (ImRaii.Disabled(isLoadingCatalog || isLoadingSheet))
        {
            if (ImGui.Button("Refresh", new Vector2(68f * scale, 0)))
            {
                inventoryTracker.MarkDirty();
                RequestCatalogLoad(forceRefresh: true);
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Re-fetch the current job's BiS catalog and gearset from the source.");

        ImGui.SameLine();
        if (ImGui.Button("Settings", new Vector2(72f * scale, 0)))
            openConfigWindow();
    }

    private void DrawSourceButton(string label, BisSourceKind source, string tooltip)
    {
        var active = selectedSource == source;
        using var col = ImRaii.PushColor(
            ImGuiCol.Button,
            ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive],
            active);

        if (ImGui.Button(label))
        {
            if (selectedSource != source)
            {
                selectedSource = source;
                RequestCatalogLoad(forceRefresh: false);
            }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
    }

    private void DrawImportPanel()
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var child = ImRaii.Child("VisiBiS_ImportBox", new Vector2(0, 128f * scale), true);
        if (!child.Success)
            return;

        ImGui.TextColored(ColorAccent, "Import XIVGear / Etro Links (works with links from Icy Veins, The Balance, Discord, etc.)");
        ImGui.TextColored(
            ColorMuted,
            "Note: Icy Veins protects direct page requests with Cloudflare, so VisiBiS does not scrape it automatically. Copy any XIVGear/Etro link from Icy Veins (or paste text containing links) below.");

        ImGui.Spacing();

        ImGui.SetNextItemWidth(340f * scale);
        ImGui.InputTextWithHint("##ImportUrl", "Paste XIVGear or Etro URL (or text with multiple links)...", ref importUrlBuffer, 4096);

        ImGui.SameLine();
        ImGui.SetNextItemWidth(150f * scale);
        ImGui.InputTextWithHint("##ImportLabel", "Label (optional)", ref importLabelBuffer, 128);

        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f * scale);
        ImGui.InputTextWithHint("##ImportTier", "Tier tag", ref importTierBuffer, 64);

        ImGui.SameLine();
        ImGui.SetNextItemWidth(115f * scale);
        var scopeOptions = new[] { $"For {selectedJob.Abbreviation}", "All Jobs" };
        ImGui.Combo("##ImportScope", ref importJobIndex, scopeOptions, scopeOptions.Length);

        ImGui.SameLine();
        if (ImGui.Button("Add"))
            HandleImportSubmit();

        if (!string.IsNullOrEmpty(importStatusMessage))
        {
            ImGui.TextColored(importStatusIsError ? ColorError : ColorSuccess, importStatusMessage);
        }
    }

    private void HandleImportSubmit()
    {
        var links = BisLinkParser.ExtractAllLinks(importUrlBuffer);
        if (links.Count == 0)
        {
            var single = BisLinkParser.TryParseUrl(importUrlBuffer);
            if (single != null)
                links.Add(single);
        }

        if (links.Count == 0)
        {
            importStatusIsError = true;
            importStatusMessage = "No valid xivgear.app or etro.gg links found in the pasted text.";
            return;
        }

        var jobTag = importJobIndex == 0 ? selectedJob.Abbreviation : "ALL";
        var tierTag = string.IsNullOrWhiteSpace(importTierBuffer) ? "Imported" : importTierBuffer.Trim();
        var added = 0;

        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            var normalizedUrl = BisLinkParser.BuildBrowserUrl(link);
            if (config.ImportedEntries.Any(e => e.Url.Equals(normalizedUrl, StringComparison.OrdinalIgnoreCase) &&
                                                e.JobAbbreviation.Equals(jobTag, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var label = !string.IsNullOrWhiteSpace(importLabelBuffer)
                ? (links.Count == 1 ? importLabelBuffer.Trim() : $"{importLabelBuffer.Trim()} #{i + 1}")
                : $"{(link.Provider == BisLinkProvider.EtroGearset ? "Etro" : "XIVGear")} — {link.Identifier[..Math.Min(12, link.Identifier.Length)]}";

            config.ImportedEntries.Add(new ImportedBisEntry
            {
                Label = label,
                JobAbbreviation = jobTag,
                TierCategory = tierTag,
                Url = normalizedUrl,
                AddedAtUtc = DateTimeOffset.UtcNow,
            });
            added++;
        }

        saveConfig();
        importUrlBuffer = string.Empty;
        importLabelBuffer = string.Empty;

        if (added > 0)
        {
            importStatusIsError = false;
            importStatusMessage = $"Added {added} BiS link(s). Switched to Imported view.";
            selectedSource = BisSourceKind.CustomImported;
            RequestCatalogLoad(forceRefresh: false);
        }
        else
        {
            importStatusIsError = false;
            importStatusMessage = "Those link(s) are already in your Imported list.";
        }
    }

    private void DrawSidebar()
    {
        var scale = ImGuiHelpers.GlobalScale;

        ImGui.TextColored(ColorMuted, "JOB");
        DrawJobSelectorCombo();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(ColorMuted, "TIERS & GUIDES");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##TierFilter", "Filter tiers...", ref tierSearchFilter, 64);

        ImGui.Spacing();

        List<BisCatalogEntry> entriesSnapshot;
        bool loading;
        string? error;
        lock (stateLock)
        {
            entriesSnapshot = catalogEntries;
            loading = isLoadingCatalog;
            error = catalogError;
        }

        if (loading)
        {
            ImGui.TextColored(ColorMuted, "Loading BiS catalog...");
            return;
        }

        if (!string.IsNullOrEmpty(error))
        {
            ImGui.TextColored(ColorError, "Failed to load catalog:");
            ImGui.TextWrapped(error);
            if (ImGui.Button("Retry"))
                RequestCatalogLoad(forceRefresh: true);
            return;
        }

        if (entriesSnapshot.Count == 0)
        {
            if (selectedSource == BisSourceKind.CustomImported)
            {
                ImGui.TextWrapped($"No imported BiS sets for {selectedJob.Name} yet. Click '+ Import URL' above to paste an XIVGear or Etro link.");
            }
            else if (selectedSource == BisSourceKind.XivGearStatic)
            {
                ImGui.TextWrapped($"No active static BiS sheets listed for {selectedJob.Name} on XIVGear CDN. Try 'The Balance' tab for this job!");
                if (ImGui.Button("Switch to The Balance"))
                {
                    selectedSource = BisSourceKind.TheBalance;
                    RequestCatalogLoad(forceRefresh: false);
                }
            }
            else
            {
                ImGui.TextWrapped($"No BiS links found for {selectedJob.Name}.");
            }

            return;
        }

        using var listChild = ImRaii.Child("VisiBiS_TierList", Vector2.Zero, false);
        if (!listChild.Success)
            return;

        var filter = tierSearchFilter.Trim();
        var grouped = entriesSnapshot
            .Where(e => string.IsNullOrEmpty(filter) ||
                        e.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        e.TierCategory.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.TierCategory)
            .OrderBy(g => BisCatalogService.GetTierSortOrder(g.Key));

        foreach (var group in grouped)
        {
            if (!ImGui.CollapsingHeader($"{group.Key} ({group.Count()})##Tier_{group.Key}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;

            foreach (var entry in group)
            {
                var isSelected = selectedEntry?.Id == entry.Id;
                var providerBadge = entry.Link.Provider == BisLinkProvider.EtroGearset ? "[Etro]" : "[XIVGear]";

                using var id = ImRaii.PushId(entry.Id);
                if (ImGui.Selectable($"  {entry.Title}", isSelected))
                {
                    SelectCatalogEntry(entry, forceRefresh: false);
                }

                if (ImGui.IsItemHovered())
                {
                    using var tip = ImRaii.Tooltip();
                    ImGui.TextUnformatted(entry.Title);
                    ImGui.TextColored(ColorMuted, $"{group.Key} · {providerBadge}");
                    if (!string.IsNullOrWhiteSpace(entry.Description))
                    {
                        ImGui.PushTextWrapPos(300f * scale);
                        ImGui.TextWrapped(entry.Description);
                        ImGui.PopTextWrapPos();
                    }
                }
            }
        }
    }

    private void DrawJobSelectorCombo()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var iconSize = 20f * scale;

        DrawGameIcon(selectedJob.IconId, new Vector2(iconSize, iconSize));
        ImGui.SameLine(0, 6f * scale);

        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##JobCombo", $"{selectedJob.Abbreviation} — {selectedJob.Name}", ImGuiComboFlags.HeightLargest);
        if (!combo.Success)
            return;

        foreach (var role in Enum.GetValues<JobRole>())
        {
            var jobsInRole = JobInfo.AllCombatJobs.Where(j => j.Role == role).ToList();
            if (jobsInRole.Count == 0)
                continue;

            ImGui.TextColored(jobsInRole[0].RoleColor, JobInfo.GetRoleDisplayName(role));
            ImGui.Separator();

            foreach (var job in jobsInRole)
            {
                var isCurrent = job == selectedJob;
                using var id = ImRaii.PushId(job.Abbreviation);

                DrawGameIcon(job.IconId, new Vector2(18f * scale, 18f * scale));
                ImGui.SameLine(0, 6f * scale);

                if (ImGui.Selectable($"{job.Abbreviation}  {job.Name}", isCurrent))
                {
                    SelectJob(job);
                }

                if (isCurrent)
                    ImGui.SetItemDefaultFocus();
            }

            ImGui.Spacing();
        }
    }

    private void DrawMainContent()
    {
        var scale = ImGuiHelpers.GlobalScale;

        BisSheet? sheet;
        BisCatalogEntry? entry;
        bool loading;
        string? error;
        lock (stateLock)
        {
            sheet = currentSheet;
            entry = selectedEntry;
            loading = isLoadingSheet;
            error = sheetError;
        }

        if (entry == null)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorMuted, "Select a job and tier from the sidebar to view Best-in-Slot gear.");
            return;
        }

        // Top sheet header bar
        DrawGameIcon(selectedJob.IconId, new Vector2(26f * scale, 26f * scale));
        ImGui.SameLine(0, 8f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(selectedJob.RoleColor, selectedJob.Abbreviation);
        ImGui.SameLine();
        ImGui.TextUnformatted(sheet?.Title ?? entry.Title);

        if (sheet != null)
        {
            ImGui.SameLine(0, 10f * scale);
            ImGui.TextColored(ColorMuted, $"Lv.{sheet.Level} · {(sheet.FromCache ? "Cached" : "Live")}");
        }

        var browserUrl = sheet?.SourceUrl ?? BisLinkParser.BuildBrowserUrl(entry.Link);
        var hasGuidePage = !string.IsNullOrWhiteSpace(entry.SourcePageUrl) &&
                           !entry.SourcePageUrl.Equals(browserUrl, StringComparison.OrdinalIgnoreCase);

        var linksWidth = hasGuidePage ? 220f * scale : 115f * scale;
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > linksWidth)
            ImGui.SameLine(ImGui.GetCursorPosX() + avail - linksWidth);
        else
            ImGui.SameLine();

        if (hasGuidePage && ImGui.SmallButton("Open Guide"))
            Util.OpenLink(entry.SourcePageUrl!);

        if (hasGuidePage)
            ImGui.SameLine();

        if (ImGui.SmallButton("Open Sheet"))
            Util.OpenLink(browserUrl);

        ImGui.Separator();

        if (loading)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorMuted, $"Fetching BiS gearset for {entry.Title}...");
            return;
        }

        if (!string.IsNullOrEmpty(error))
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorError, "Could not load gearset:");
            ImGui.TextWrapped(error);
            if (ImGui.Button("Retry Fetch"))
                SelectCatalogEntry(entry, forceRefresh: true);
            return;
        }

        if (sheet == null || sheet.Sets.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorMuted, "This sheet does not contain any gear sets.");
            return;
        }

        // Evercold 8.0 Dual-Mode (Evolved / Reborn) filter bar when a sheet contains mode-tagged sets
        var hasModeTaggedSets = sheet.Sets.Any(s => s.CombatMode != CombatModeKind.Unspecified);
        var visibleSetIndices = new List<int>(sheet.Sets.Count);
        for (var i = 0; i < sheet.Sets.Count; i++)
        {
            var mode = sheet.Sets[i].CombatMode;
            if (!hasModeTaggedSets || combatModeFilter == CombatModeKind.Unspecified || mode == CombatModeKind.Unspecified || mode == combatModeFilter)
                visibleSetIndices.Add(i);
        }

        if (visibleSetIndices.Count == 0)
        {
            for (var i = 0; i < sheet.Sets.Count; i++)
                visibleSetIndices.Add(i);
        }

        if (hasModeTaggedSets)
        {
            DrawCombatModeFilterBar();
        }

        if (!visibleSetIndices.Contains(selectedSetIndex))
            selectedSetIndex = visibleSetIndices[0];

        // Multi-set selector tabs (e.g. different GCD tiers or Evolved/Reborn sets within one sheet)
        if (visibleSetIndices.Count > 1)
        {
            using var tabBar = ImRaii.TabBar("VisiBiS_SetTabs", ImGuiTabBarFlags.FittingPolicyScroll);
            if (tabBar.Success)
            {
                foreach (var i in visibleSetIndices)
                {
                    var setTab = sheet.Sets[i];
                    var modePrefix = setTab.CombatMode switch
                    {
                        CombatModeKind.Evolved => "[Evolved] ",
                        CombatModeKind.Reborn => "[Reborn] ",
                        _ => string.Empty,
                    };
                    if (ImGui.BeginTabItem($"{modePrefix}{setTab.Name}###SetTab_{i}"))
                    {
                        if (selectedSetIndex != i)
                        {
                            selectedSetIndex = i;
                            SyncActiveSetToIpc();
                        }

                        ImGui.EndTabItem();
                    }
                }
            }
        }
        else
        {
            var singleSet = sheet.Sets[selectedSetIndex];
            if (singleSet.CombatMode != CombatModeKind.Unspecified)
            {
                ImGui.TextColored(ColorOwned, $"[{singleSet.CombatMode} Mode]");
                ImGui.SameLine(0, 6f * scale);
            }
            ImGui.TextColored(ColorAccent, singleSet.Name);
        }

        var activeSet = sheet.Sets[selectedSetIndex];

        if (!string.IsNullOrWhiteSpace(activeSet.Description))
        {
            ImGui.TextColored(ColorMuted, activeSet.Description);
        }

        // Memoized view model: avoids scanning inventory & resolving acquisition 60–144 times/sec
        var vm = GetOrBuildActiveSetViewModel(activeSet);

        DrawSetSummaryStrip(activeSet, sheet.Level, vm);
        ImGui.Spacing();

        var materiaSummary = vm.MateriaSummary;
        var upgradeRecs = vm.UpgradeRecs;

        var toBuyTotal = materiaSummary.Sum(m => m.ToBuy);
        var unmeldedTotal = materiaSummary.Sum(m => m.StillNeeded);
        var shoppingBadge = config.ShowInventoryTracking && clientState.IsLoggedIn
            ? (toBuyTotal > 0 ? $"Shopping List ({toBuyTotal} to buy)" : "Shopping List (Done)")
            : $"Shopping List ({materiaSummary.Sum(m => m.TotalRequired)})";

        var upgradesBadge = config.ShowInventoryTracking && clientState.IsLoggedIn
            ? (upgradeRecs.Count > 0 ? $"Next Upgrades ({upgradeRecs.Count})" : "Next Upgrades (BiS!)")
            : "Next Upgrades";

        using var viewTabs = ImRaii.TabBar("VisiBiS_ViewModeTabs");
        if (!viewTabs.Success)
            return;

        if (ImGui.BeginTabItem("Gear & Melds###View_Gear"))
        {
            if (upgradeRecs.Count > 0)
            {
                DrawNextUpgradeQuickBanner(upgradeRecs);
                ImGui.Spacing();
            }

            var summaryReserve = config.ShowMateriaSummary ? 185f * scale : 0f;
            var tableHeight = Math.Max(200f * scale, ImGui.GetContentRegionAvail().Y - summaryReserve);
            DrawGearTable(activeSet, vm, tableHeight);

            if (config.ShowMateriaSummary)
            {
                ImGui.Spacing();
                DrawCompactShoppingPanel(activeSet, materiaSummary);
            }

            ImGui.EndTabItem();
        }

        var upgradeTabFlags = focusUpgradesTabNextFrame ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        focusUpgradesTabNextFrame = false;
        if (ImGui.BeginTabItem($"{upgradesBadge}###View_Upgrades", upgradeTabFlags))
        {
            DrawUpgradesAdvisorView(activeSet, upgradeRecs);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem($"Step-by-Step Meld Guide ({unmeldedTotal} left)###View_MeldGuide"))
        {
            DrawMeldGuideView(activeSet, vm);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem($"{shoppingBadge}###View_ShoppingList"))
        {
            DrawShoppingListWorkspace(activeSet, materiaSummary);
            ImGui.EndTabItem();
        }
    }

    private ActiveSetViewModel GetOrBuildActiveSetViewModel(BisGearSet activeSet)
    {
        var trackInv = config.ShowInventoryTracking && clientState.IsLoggedIn;
        var key = new ViewModelCacheKey(
            Set: activeSet,
            JobAbbrev: selectedJob.Abbreviation,
            InventoryVersion: inventoryTracker.SnapshotVersion,
            TrackInventory: config.ShowInventoryTracking,
            LoggedIn: clientState.IsLoggedIn,
            AcquisitionReady: acquisitionService.IsReady);

        if (cachedViewModel != null && key == cachedViewKey)
            return cachedViewModel;

        var evals = new Dictionary<GearSlot, ItemOwnershipResult>(activeSet.Items.Count);
        var owned = 0;
        var equipped = 0;
        var fullyMelded = 0;

        foreach (var item in activeSet.Items)
        {
            var info = gameData.GetItemInfo(item.ItemId, item.FallbackName);
            var status = inventoryTracker.EvaluateItem(item, info.MateriaSlots);
            evals[item.Slot] = status;

            if (trackInv && status.IsOwned)
            {
                owned++;
                if (status.State == ItemOwnershipState.Equipped)
                    equipped++;
                if (status.IsFullyMelded)
                    fullyMelded++;
            }
        }

        var materiaSummary = inventoryTracker.BuildMateriaSummary(activeSet, gameData);
        var upgradeRecs = trackInv
            ? inventoryTracker.BuildUpgradeRecommendations(activeSet, selectedJob, gameData, acquisitionService, playerState)
            : [];

        cachedViewKey = key;
        cachedViewModel = new ActiveSetViewModel(evals, materiaSummary, upgradeRecs, owned, equipped, fullyMelded);
        return cachedViewModel;
    }

    private void DrawCombatModeFilterBar()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ColorMuted, "Combat Mode:");
        ImGui.SameLine(0, 6f * scale);
        DrawModeButton("All", CombatModeKind.Unspecified);
        ImGui.SameLine(0, 4f * scale);
        DrawModeButton("Evolved Mode", CombatModeKind.Evolved);
        ImGui.SameLine(0, 4f * scale);
        DrawModeButton("Reborn Mode", CombatModeKind.Reborn);
    }

    private void DrawModeButton(string label, CombatModeKind mode)
    {
        var active = combatModeFilter == mode;
        using var col = ImRaii.PushColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive], active);
        if (ImGui.SmallButton(label))
            combatModeFilter = mode;
    }

    private void DrawSetSummaryStrip(BisGearSet set, int sheetLevel, ActiveSetViewModel vm)
    {
        var scale = ImGuiHelpers.GlobalScale;

        if (config.ShowInventoryTracking && clientState.IsLoggedIn && set.Items.Count > 0)
        {
            var progress = (float)vm.OwnedCount / set.Items.Count;
            var overlay = $"BiS Progress: {vm.OwnedCount}/{set.Items.Count} owned ({vm.EquippedCount} equipped, {vm.FullyMeldedCount} fully melded)";
            using var barColor = ImRaii.PushColor(
                ImGuiCol.PlotHistogram,
                vm.OwnedCount == set.Items.Count && vm.FullyMeldedCount == set.Items.Count
                    ? new Vector4(0.24f, 0.68f, 0.36f, 1.0f)
                    : new Vector4(0.26f, 0.52f, 0.84f, 1.0f));
            ImGui.ProgressBar(progress, new Vector2(-1, 20f * scale), overlay);
        }

        var hasFood = set.FoodItemId.HasValue || !string.IsNullOrWhiteSpace(set.FoodFallbackName);
        var hasStats = set.Stats != null;
        if (!hasFood && !hasStats)
            return;

        if (hasFood)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, "Food:");
            ImGui.SameLine(0, 6f * scale);

            if (set.FoodItemId.HasValue)
            {
                var foodInfo = gameData.GetItemInfo(set.FoodItemId.Value, set.FoodFallbackName);
                DrawGameIcon(foodInfo.IconId, new Vector2(18f * scale, 18f * scale), hq: foodInfo.CanBeHq);
                ImGui.SameLine(0, 4f * scale);
                ImGui.TextUnformatted(foodInfo.Name);
                ImGui.SameLine(0, 6f * scale);
                if (ImGui.SmallButton("Link##FoodLink"))
                    LinkItemInChat(foodInfo);
            }
            else
            {
                ImGui.TextUnformatted(set.FoodFallbackName!);
            }
        }

        if (hasStats && set.Stats != null)
        {
            // Level-aware base substat floor (automatically scales for Lv.90, Lv.100, Evercold Lv.110+)
            var baseSub = set.Stats.BaseSubStat ?? EstimateBaseSubStatForLevel(sheetLevel);
            var basePie = baseSub + 20;

            var chips = new List<string>();
            if (set.Stats.Gcd.HasValue)
                chips.Add($"GCD {set.Stats.Gcd.Value:0.00}s");
            if (set.Stats.AverageItemLevel.HasValue)
                chips.Add($"iLvl {set.Stats.AverageItemLevel.Value:0.#}");
            if (set.Stats.Crit.HasValue)
                chips.Add($"Crit {set.Stats.Crit.Value}");
            if (set.Stats.DirectHit.HasValue)
                chips.Add($"DH {set.Stats.DirectHit.Value}");
            if (set.Stats.Determination.HasValue)
                chips.Add($"Det {set.Stats.Determination.Value}");
            if (set.Stats.SkillSpeed.HasValue && set.Stats.SkillSpeed.Value > baseSub)
                chips.Add($"SkS {set.Stats.SkillSpeed.Value}");
            if (set.Stats.SpellSpeed.HasValue && set.Stats.SpellSpeed.Value > baseSub)
                chips.Add($"SpS {set.Stats.SpellSpeed.Value}");
            if (set.Stats.Tenacity.HasValue && set.Stats.Tenacity.Value > baseSub)
                chips.Add($"Ten {set.Stats.Tenacity.Value}");
            if (set.Stats.Piety.HasValue && set.Stats.Piety.Value > basePie)
                chips.Add($"Pie {set.Stats.Piety.Value}");
            if (set.Stats.Hp.HasValue)
                chips.Add($"HP {set.Stats.Hp.Value:N0}");

            if (chips.Count > 0)
                ImGui.TextColored(ColorMuted, string.Join("  |  ", chips));
        }
    }

    private static int EstimateBaseSubStatForLevel(int level) => level switch
    {
        <= 70 => 364,
        <= 80 => 380,
        <= 90 => 400,
        <= 100 => 420,
        _ => 420 + Math.Max(0, (level - 100) / 10 * 20),
    };

    private void DrawGearTable(BisGearSet set, ActiveSetViewModel vm, float height)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var showStatus = config.ShowInventoryTracking && clientState.IsLoggedIn;
        var colCount = showStatus ? 7 : 6;

        const ImGuiTableFlags flags =
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.BordersInnerH |
            ImGuiTableFlags.Resizable |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("VisiBiS_GearTable", colCount, flags, new Vector2(0, height));
        if (!table.Success)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 70f * scale);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2.0f);
        ImGui.TableSetupColumn("iLvl", ImGuiTableColumnFlags.WidthFixed, 42f * scale);
        ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthFixed, 82f * scale);
        ImGui.TableSetupColumn("Melds by Slot (1–5)", ImGuiTableColumnFlags.WidthStretch, 2.4f);
        if (showStatus)
            ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("##Actions", ImGuiTableColumnFlags.WidthFixed, 46f * scale);
        ImGui.TableHeadersRow();

        foreach (var slot in set.Items)
        {
            var itemInfo = gameData.GetItemInfo(slot.ItemId, slot.FallbackName);
            var ownership = vm.SlotEvaluations.TryGetValue(slot.Slot, out var cachedEval)
                ? cachedEval
                : inventoryTracker.EvaluateItem(slot, itemInfo.MateriaSlots);

            ImGui.TableNextRow(ImGuiTableRowFlags.None, 28f * scale);
            using var rowId = ImRaii.PushId($"{slot.Slot}_{slot.ItemId}");

            ImGui.TableSetColumnIndex(0);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, slot.Slot.ToDisplayName());

            ImGui.TableSetColumnIndex(1);
            DrawGameIcon(itemInfo.IconId, new Vector2(24f * scale, 24f * scale), hq: itemInfo.CanBeHq);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(itemInfo.Name);

            if (ImGui.IsItemHovered())
                DrawItemTooltip(itemInfo, slot, ownership);

            if (ImGui.BeginPopupContextItem($"ItemCtx_{slot.Slot}_{slot.ItemId}"))
            {
                if (ImGui.MenuItem("Link in Chat"))
                    LinkItemInChat(itemInfo);
                if (ImGui.MenuItem("Copy Item Name"))
                    ImGui.SetClipboardText(itemInfo.Name);
                ImGui.EndPopup();
            }

            ImGui.TableSetColumnIndex(2);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(itemInfo.ItemLevel > 0 ? itemInfo.ItemLevel.ToString() : "-");

            ImGui.TableSetColumnIndex(3);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, string.IsNullOrEmpty(itemInfo.AcquisitionHint) ? "-" : itemInfo.AcquisitionHint);

            ImGui.TableSetColumnIndex(4);
            ImGui.AlignTextToFramePadding();
            DrawOrderedMeldsCell(slot, itemInfo, ownership.SlotDetails);

            if (showStatus)
            {
                ImGui.TableSetColumnIndex(5);
                ImGui.AlignTextToFramePadding();
                DrawOwnershipCell(ownership);
            }

            ImGui.TableSetColumnIndex(colCount - 1);
            if (ImGui.SmallButton("Link"))
                LinkItemInChat(itemInfo);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Print a clickable in-game item link to your chat log.");
        }
    }

    /// <summary>
    /// Displays every materia socket in exact slot order (Slot 1..5), clearly distinguishing
    /// Guaranteed slots vs Overmeld slots and showing live per-slot meld completion.
    /// </summary>
    private void DrawOrderedMeldsCell(BisItemSlot slot, ResolvedItemInfo itemInfo, IReadOnlyList<MeldSlotDetail> slotDetails)
    {
        var scale = ImGuiHelpers.GlobalScale;

        if (slot.RelicStats.Count > 0 && slotDetails.Count == 0)
        {
            var prefix = itemInfo.Rarity == 4 ? "Relic" : "Custom Stats";
            var statText = string.Join(", ", slot.RelicStats.Select(kv => $"{GameDataService.AbbreviateStat(kv.Key)} +{kv.Value}"));
            ImGui.TextColored(ColorAccent, $"{prefix}: {statText}");
            return;
        }

        if (slotDetails.Count == 0)
        {
            ImGui.TextColored(ColorMuted, "—");
            return;
        }

        for (var i = 0; i < slotDetails.Count; i++)
        {
            var detail = slotDetails[i];
            var mat = gameData.GetMateriaInfo(detail.ExpectedMateriaItemId);

            if (i > 0)
            {
                ImGui.SameLine(0, 6f * scale);
            }

            // Slot number badge: green [1]/[2] for Guaranteed, red/orange [3*]/[4*]/[5*] for Overmeld
            var badgeColor = detail.IsOvermeld ? ColorOvermeld : ColorGuaranteed;
            var tag = detail.IsOvermeld ? $"[{detail.SlotNumber}*]" : $"[{detail.SlotNumber}]";
            ImGui.TextColored(badgeColor, tag);
            ImGui.SameLine(0, 3f * scale);

            var statLabel = config.CompactMateriaNames
                ? ShortenCompactMateria(mat.CompactName)
                : mat.FullName;

            var textColor = detail.MatchState == MeldSlotMatchState.Matched
                ? ColorSuccess
                : mat.Color;
            var suffix = detail.MatchState == MeldSlotMatchState.Matched ? " OK" : string.Empty;

            ImGui.TextColored(textColor, $"{statLabel}{suffix}");

            if (ImGui.IsItemHovered())
                DrawMeldSlotTooltip(detail, mat);
        }
    }

    private void DrawMeldGuideView(BisGearSet set, ActiveSetViewModel vm)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var trackInv = config.ShowInventoryTracking && clientState.IsLoggedIn;

        // Legend + filter bar
        ImGui.TextColored(ColorGuaranteed, "[1-2] Guaranteed Slot (100%)");
        ImGui.SameLine(0, 14f * scale);
        ImGui.TextColored(ColorOvermeld, "[3*-5*] Overmeld Slot (exact order matters)");
        if (trackInv)
        {
            ImGui.SameLine(0, 14f * scale);
            ImGui.TextColored(ColorSuccess, "OK = Already Melded");
            ImGui.SameLine(0, 18f * scale);
            ImGui.Checkbox("Hide fully melded", ref meldHideCompleted);
            ImGui.SameLine(0, 10f * scale);
            ImGui.Checkbox("Owned pieces only", ref meldOwnedOnly);
        }

        ImGui.Spacing();

        var maxSlots = Math.Max(2, set.Items.Select(i => i.MateriaItemIds.Count).DefaultIfEmpty(2).Max());
        maxSlots = Math.Min(5, maxSlots);

        const ImGuiTableFlags flags =
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.BordersInnerH |
            ImGuiTableFlags.BordersInnerV |
            ImGuiTableFlags.Resizable |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("VisiBiS_MeldGuideTable", 1 + maxSlots, flags, Vector2.Zero);
        if (!table.Success)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Gear Piece", ImGuiTableColumnFlags.WidthStretch, 1.9f);
        for (var s = 1; s <= maxSlots; s++)
        {
            ImGui.TableSetupColumn($"Slot {s}", ImGuiTableColumnFlags.WidthStretch, 1.15f);
        }
        ImGui.TableHeadersRow();

        var displayedRows = 0;
        foreach (var slot in set.Items)
        {
            if (slot.MateriaItemIds.Count == 0 && slot.RelicStats.Count == 0)
                continue;

            var itemInfo = gameData.GetItemInfo(slot.ItemId, slot.FallbackName);
            var ownership = vm.SlotEvaluations.TryGetValue(slot.Slot, out var cachedEval)
                ? cachedEval
                : inventoryTracker.EvaluateItem(slot, itemInfo.MateriaSlots);

            if (trackInv && meldOwnedOnly && !ownership.IsOwned)
                continue;
            if (trackInv && meldHideCompleted && ownership.IsOwned && ownership.IsFullyMelded && slot.RelicStats.Count == 0)
                continue;

            displayedRows++;
            ImGui.TableNextRow(ImGuiTableRowFlags.None, 42f * scale);
            using var rowId = ImRaii.PushId($"MeldRow_{slot.Slot}_{slot.ItemId}");

            // Col 0: Gear piece
            ImGui.TableSetColumnIndex(0);
            DrawGameIcon(itemInfo.IconId, new Vector2(26f * scale, 26f * scale), hq: itemInfo.CanBeHq);
            ImGui.SameLine(0, 6f * scale);
            ImGui.BeginGroup();
            ImGui.TextUnformatted(itemInfo.Name);
            ImGui.TextColored(ColorMuted, $"{slot.Slot.ToDisplayName()} · {itemInfo.MateriaSlots} guaranteed slot{(itemInfo.MateriaSlots == 1 ? string.Empty : "s")}");
            if (trackInv)
            {
                ImGui.SameLine(0, 8f * scale);
                DrawOwnershipCell(ownership);
            }
            ImGui.EndGroup();

            if (ImGui.IsItemHovered())
                DrawItemTooltip(itemInfo, slot, ownership);

            // Relic or custom-stat pieces without materia sockets
            if (slot.MateriaItemIds.Count == 0 && slot.RelicStats.Count > 0)
            {
                ImGui.TableSetColumnIndex(1);
                var prefix = itemInfo.Rarity == 4 ? "Relic Stats" : "Custom Stats";
                var statText = string.Join(", ", slot.RelicStats.Select(kv => $"{GameDataService.AbbreviateStat(kv.Key)} +{kv.Value}"));
                ImGui.TextColored(ColorAccent, $"{prefix}: {statText}");
                continue;
            }

            // Cols 1..maxSlots: Individual sockets
            for (var i = 0; i < maxSlots; i++)
            {
                ImGui.TableSetColumnIndex(1 + i);
                if (i >= ownership.SlotDetails.Count)
                {
                    ImGui.TextColored(ColorMuted, "—");
                    continue;
                }

                var detail = ownership.SlotDetails[i];
                var mat = gameData.GetMateriaInfo(detail.ExpectedMateriaItemId);

                using var cellId = ImRaii.PushId($"Socket_{i}");
                DrawGameIcon(mat.IconId, new Vector2(22f * scale, 22f * scale));
                ImGui.SameLine(0, 5f * scale);

                ImGui.BeginGroup();
                var slotKindColor = detail.IsOvermeld ? ColorOvermeld : ColorGuaranteed;
                var slotKindLabel = detail.IsOvermeld ? $"Overmeld #{detail.OvermeldIndex}" : "Guaranteed";
                ImGui.TextColored(slotKindColor, slotKindLabel);

                if (detail.MatchState == MeldSlotMatchState.Matched)
                {
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.TextColored(ColorSuccess, "[OK]");
                }
                else if (detail.MatchState == MeldSlotMatchState.Mismatch)
                {
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.TextColored(ColorWarning, "[Diff]");
                }

                var matDisplay = config.CompactMateriaNames ? mat.CompactName : mat.FullName;
                ImGui.TextColored(mat.Color, matDisplay);
                ImGui.EndGroup();

                if (ImGui.IsItemHovered())
                    DrawMeldSlotTooltip(detail, mat);

                if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                {
                    var matItem = gameData.GetItemInfo(mat.ItemId, mat.FullName);
                    LinkItemInChat(matItem);
                }

                if (ImGui.BeginPopupContextItem($"MeldCtx_{i}"))
                {
                    if (ImGui.MenuItem("Link Materia in Chat"))
                        LinkItemInChat(gameData.GetItemInfo(mat.ItemId, mat.FullName));
                    if (ImGui.MenuItem("Copy Materia Name"))
                        ImGui.SetClipboardText(mat.FullName);
                    ImGui.EndPopup();
                }
            }
        }

        if (displayedRows == 0)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextColored(ColorSuccess, "All matching pieces are already fully melded!");
        }
    }

    private void DrawCompactShoppingPanel(BisGearSet set, List<MateriaSummaryItem> summary)
    {
        var totalMat = summary.Sum(s => s.TotalRequired);
        var toBuyMat = summary.Sum(s => s.ToBuy);
        var unmeldedMat = summary.Sum(s => s.StillNeeded);
        var trackInv = config.ShowInventoryTracking && clientState.IsLoggedIn;

        var headerText = trackInv
            ? $"Materia Shopping List ({toBuyMat} to buy · {unmeldedMat} unmelded / {totalMat} total)###MateriaSummary"
            : $"Materia Shopping List ({totalMat} total)###MateriaSummary";

        if (!ImGui.CollapsingHeader(headerText, ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (summary.Count == 0)
        {
            ImGui.TextColored(ColorMuted, "No materia specified for this set.");
            return;
        }

        DrawExportActionBar(set, summary, compact: true);
        DrawFeedbackBanner();

        var scale = ImGuiHelpers.GlobalScale;
        var cols = trackInv ? 6 : 4;

        using var table = ImRaii.Table(
            "VisiBiS_MateriaTableCompact",
            cols,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
            new Vector2(0, Math.Max(85f * scale, ImGui.GetContentRegionAvail().Y)));

        if (!table.Success)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Materia", ImGuiTableColumnFlags.WidthStretch, 2.4f);
        ImGui.TableSetupColumn("Slots", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, 52f * scale);
        if (trackInv)
        {
            ImGui.TableSetupColumn("In Bags", ImGuiTableColumnFlags.WidthFixed, 58f * scale);
            ImGui.TableSetupColumn("To Buy", ImGuiTableColumnFlags.WidthFixed, 62f * scale);
        }
        ImGui.TableSetupColumn("##MatLink", ImGuiTableColumnFlags.WidthFixed, 46f * scale);
        ImGui.TableHeadersRow();

        foreach (var entry in summary)
        {
            var mat = gameData.GetMateriaInfo(entry.MateriaItemId);
            ImGui.TableNextRow();
            using var id = ImRaii.PushId((int)entry.MateriaItemId);

            ImGui.TableSetColumnIndex(0);
            DrawGameIcon(mat.IconId, new Vector2(18f * scale, 18f * scale));
            ImGui.SameLine(0, 6f * scale);
            ImGui.TextColored(mat.Color, mat.FullName);

            ImGui.TableSetColumnIndex(1);
            DrawSlotBreakdownText(entry);

            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted($"{entry.TotalRequired}x");

            if (trackInv)
            {
                ImGui.TableSetColumnIndex(3);
                ImGui.TextUnformatted($"{entry.OwnedInInventory}x");

                ImGui.TableSetColumnIndex(4);
                var buyColor = entry.ToBuy == 0 ? ColorSuccess : ColorWarning;
                ImGui.TextColored(buyColor, $"{entry.ToBuy}x");
            }

            ImGui.TableSetColumnIndex(cols - 1);
            if (ImGui.SmallButton("Link"))
                LinkItemInChat(gameData.GetItemInfo(entry.MateriaItemId, mat.FullName));
        }
    }

    private void DrawShoppingListWorkspace(BisGearSet set, List<MateriaSummaryItem> summary)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var trackInv = config.ShowInventoryTracking && clientState.IsLoggedIn;

        if (summary.Count == 0)
        {
            ImGui.TextColored(ColorMuted, "No materia required for this BiS set.");
            return;
        }

        // Export controls + scope switcher
        DrawExportActionBar(set, summary, compact: false);
        DrawFeedbackBanner();

        var totalOvermelds = summary.Sum(s => s.OvermeldSlots);
        if (totalOvermelds > 0)
        {
            ImGui.TextColored(
                ColorWarning,
                $"Note: This set includes {totalOvermelds} overmeld slot(s). Exported quantities reflect exact slots — consider buying extra materia for overmeld RNG.");
        }

        ImGui.Spacing();

        var effectiveScope = trackInv ? shoppingScope : ShoppingListScope.FullSet;
        var cols = trackInv ? 7 : 4;
        var ipcReserve = 78f * scale;

        using (var table = ImRaii.Table(
            "VisiBiS_ShoppingTableFull",
            cols,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
            new Vector2(0, Math.Max(180f * scale, ImGui.GetContentRegionAvail().Y - ipcReserve))))
        {
            if (table.Success)
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Materia", ImGuiTableColumnFlags.WidthStretch, 2.4f);
                ImGui.TableSetupColumn("Slot Breakdown", ImGuiTableColumnFlags.WidthFixed, 128f * scale);
                ImGui.TableSetupColumn("Set Total", ImGuiTableColumnFlags.WidthFixed, 68f * scale);
                if (trackInv)
                {
                    ImGui.TableSetupColumn("Unmelded", ImGuiTableColumnFlags.WidthFixed, 72f * scale);
                    ImGui.TableSetupColumn("In Bags", ImGuiTableColumnFlags.WidthFixed, 64f * scale);
                    ImGui.TableSetupColumn("Export Qty", ImGuiTableColumnFlags.WidthFixed, 78f * scale);
                }
                ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
                ImGui.TableHeadersRow();

                foreach (var entry in summary)
                {
                    var mat = gameData.GetMateriaInfo(entry.MateriaItemId);
                    var exportQty = entry.GetQuantityForScope(effectiveScope);

                    ImGui.TableNextRow(ImGuiTableRowFlags.None, 26f * scale);
                    using var id = ImRaii.PushId($"Shop_{entry.MateriaItemId}");

                    ImGui.TableSetColumnIndex(0);
                    DrawGameIcon(mat.IconId, new Vector2(22f * scale, 22f * scale));
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(mat.Color, mat.FullName);

                    ImGui.TableSetColumnIndex(1);
                    ImGui.AlignTextToFramePadding();
                    DrawSlotBreakdownText(entry);

                    ImGui.TableSetColumnIndex(2);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted($"{entry.TotalRequired}x");

                    if (trackInv)
                    {
                        ImGui.TableSetColumnIndex(3);
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(entry.StillNeeded == 0 ? ColorSuccess : ColorOwned, $"{entry.StillNeeded}x");

                        ImGui.TableSetColumnIndex(4);
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted($"{entry.OwnedInInventory}x");

                        ImGui.TableSetColumnIndex(5);
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(exportQty == 0 ? ColorSuccess : ColorWarning, $"{exportQty}x");
                    }

                    ImGui.TableSetColumnIndex(cols - 1);
                    if (ImGui.SmallButton("Link"))
                        LinkItemInChat(gameData.GetItemInfo(entry.MateriaItemId, mat.FullName));
                    ImGui.SameLine(0, 4f * scale);
                    if (ImGui.SmallButton("Copy"))
                    {
                        ImGui.SetClipboardText(mat.FullName);
                        ShowExportFeedback($"Copied '{mat.FullName}' to clipboard.", isError: false);
                    }
                }
            }
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Plugin Interop & IPC Channels (for Wishlist / Market / Melder Plugins)"))
        {
            ImGui.TextColored(ColorMuted, "Other Dalamud plugins can query VisiBiS live via Dalamud IPC:");
            ImGui.BulletText("VisiBiS.GetShoppingList  ->  Dictionary<uint itemId, uint quantity>");
            ImGui.BulletText("VisiBiS.GetFullMateriaList  ->  Dictionary<uint itemId, uint quantity>");
            ImGui.BulletText("VisiBiS.GetActiveSetMelds  ->  Dictionary<uint gearItemId, uint[] orderedMateriaIds>");
            ImGui.BulletText("VisiBiS.ShoppingListChanged  ->  Event pushed when selection or inventory changes");
        }
    }

    private void DrawExportActionBar(BisGearSet set, List<MateriaSummaryItem> summary, bool compact)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var trackInv = config.ShowInventoryTracking && clientState.IsLoggedIn;
        var effectiveScope = trackInv ? shoppingScope : ShoppingListScope.FullSet;

        if (trackInv)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, "Scope:");
            ImGui.SameLine(0, 4f * scale);
            ImGui.SetNextItemWidth((compact ? 115f : 145f) * scale);
            var scopeIdx = (int)shoppingScope;
            var scopeNames = new[] { "To Buy (Needed)", "All Unmelded", "Full Set" };
            if (ImGui.Combo("##ShoppingScope", ref scopeIdx, scopeNames, scopeNames.Length))
            {
                shoppingScope = (ShoppingListScope)scopeIdx;
                config.DefaultShoppingScope = shoppingScope;
                saveConfig();
                SyncActiveSetToIpc();
            }

            ImGui.SameLine(0, 10f * scale);
        }

        var exportRows = ShoppingListExporter.BuildExportRows(
            summary,
            effectiveScope,
            id => gameData.GetMateriaInfo(id).FullName);
        var hasItems = exportRows.Count > 0;
        var listTitle = $"VisiBiS {selectedJob.Abbreviation} — {set.Name}";

        // Allagan Tools direct IPC button
        var allaganReady = interopService.IsAllaganToolsAvailable();
        using (ImRaii.Disabled(!hasItems || !allaganReady))
        {
            if (ImGui.SmallButton("Send to Allagan Tools"))
            {
                var dict = ShoppingListExporter.ToItemQuantityDictionary(exportRows);
                var ok = interopService.TryCreateAllaganToolsList(listTitle, dict, config.AutoEnableAllaganToolsList, out var msg);
                ShowExportFeedback(msg, !ok);
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(allaganReady
                ? "Create a new tracked shopping/craft list directly in Allagan Tools via IPC."
                : "Install & enable Allagan Tools to send your shopping list directly via IPC.");
        }

        if (!compact && allaganReady && hasItems)
        {
            ImGui.SameLine(0, 4f * scale);
            if (ImGui.SmallButton("Append...##AllaganAppend"))
            {
                cachedAllaganLists = interopService.GetAllaganToolsLists();
                ImGui.OpenPopup("VisiBiS_AllaganAppendPopup");
            }

            using var popup = ImRaii.Popup("VisiBiS_AllaganAppendPopup");
            if (popup.Success)
            {
                if (cachedAllaganLists.Count == 0)
                {
                    ImGui.TextDisabled("No existing Allagan Tools lists found.");
                }
                else
                {
                    ImGui.TextColored(ColorMuted, "Append materia to existing Allagan Tools list:");
                    ImGui.Separator();
                    foreach (var list in cachedAllaganLists)
                    {
                        if (ImGui.Selectable(list.Name))
                        {
                            var dict = ShoppingListExporter.ToItemQuantityDictionary(exportRows);
                            var ok = interopService.TryAppendToAllaganToolsList(list.Key, list.Name, dict, out var msg);
                            ShowExportFeedback(msg, !ok);
                        }
                    }
                }
            }
        }

        ImGui.SameLine(0, 6f * scale);
        using (ImRaii.Disabled(!hasItems))
        {
            if (ImGui.SmallButton("Open Teamcraft"))
            {
                var url = ShoppingListExporter.ToTeamcraftImportUrl(exportRows);
                if (!string.IsNullOrEmpty(url))
                {
                    Util.OpenLink(url);
                    ShowExportFeedback("Opened Teamcraft import list in your browser.", isError: false);
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Open this materia shopping list directly in FFXIV Teamcraft.");

            ImGui.SameLine(0, 4f * scale);
            if (ImGui.SmallButton("Copy Text"))
            {
                ImGui.SetClipboardText(ShoppingListExporter.ToSimpleImportText(exportRows));
                ShowExportFeedback($"Copied {exportRows.Count} materia line(s) ('Nx Name') to clipboard.", isError: false);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Copy clean 'Nx Item Name' list for Teamcraft text import, Discord, or list plugins.");

            if (!compact)
            {
                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("Copy TC URL"))
                {
                    var url = ShoppingListExporter.ToTeamcraftImportUrl(exportRows);
                    ImGui.SetClipboardText(url);
                    ShowExportFeedback("Copied Teamcraft import URL to clipboard.", isError: false);
                }

                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("Copy JSON"))
                {
                    ImGui.SetClipboardText(ShoppingListExporter.ToJson(exportRows, set.Name, selectedJob.Abbreviation));
                    ShowExportFeedback("Copied structured JSON shopping list (with itemIds) to clipboard.", isError: false);
                }

                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("Copy CSV"))
                {
                    ImGui.SetClipboardText(ShoppingListExporter.ToCsv(exportRows));
                    ShowExportFeedback("Copied CSV shopping list to clipboard.", isError: false);
                }
            }
        }
    }

    private void DrawFeedbackBanner()
    {
        if (string.IsNullOrEmpty(exportFeedbackMessage) || DateTimeOffset.UtcNow > exportFeedbackUntilUtc)
            return;

        ImGui.TextColored(exportFeedbackIsError ? ColorError : ColorSuccess, exportFeedbackMessage);
    }

    private static void DrawSlotBreakdownText(MateriaSummaryItem entry)
    {
        if (entry.OvermeldSlots > 0 && entry.GuaranteedSlots > 0)
        {
            ImGui.TextColored(ColorGuaranteed, $"{entry.GuaranteedSlots}G");
            ImGui.SameLine(0, 4f);
            ImGui.TextColored(ColorMuted, "+");
            ImGui.SameLine(0, 4f);
            ImGui.TextColored(ColorOvermeld, $"{entry.OvermeldSlots} OM");
        }
        else if (entry.OvermeldSlots > 0)
        {
            ImGui.TextColored(ColorOvermeld, $"{entry.OvermeldSlots} Overmeld");
        }
        else
        {
            ImGui.TextColored(ColorGuaranteed, $"{entry.GuaranteedSlots} Guaranteed");
        }
    }

    private void DrawMeldSlotTooltip(MeldSlotDetail detail, ResolvedMateriaInfo expectedMat)
    {
        using var tip = ImRaii.Tooltip();
        var headerColor = detail.IsOvermeld ? ColorOvermeld : ColorGuaranteed;
        var header = detail.IsOvermeld
            ? $"Slot {detail.SlotNumber} — Overmeld #{detail.OvermeldIndex} (Forbidden Melding)"
            : $"Slot {detail.SlotNumber} — Guaranteed Materia Slot (100%)";

        ImGui.TextColored(headerColor, header);
        ImGui.Separator();
        ImGui.TextColored(expectedMat.Color, $"Expected: {expectedMat.FullName}");
        if (expectedMat.StatValue > 0)
            ImGui.TextColored(ColorMuted, $"Stat Bonus: +{expectedMat.StatValue} {expectedMat.StatShortName}");

        if (detail.MatchState != MeldSlotMatchState.Unknown)
        {
            ImGui.Spacing();
            switch (detail.MatchState)
            {
                case MeldSlotMatchState.Matched:
                    ImGui.TextColored(ColorSuccess, "Current Gear: Matched!");
                    break;
                case MeldSlotMatchState.Empty:
                    ImGui.TextColored(ColorWarning, "Current Gear: Slot is currently empty");
                    break;
                case MeldSlotMatchState.Mismatch when detail.ActualMateriaItemId.HasValue:
                    var actual = gameData.GetMateriaInfo(detail.ActualMateriaItemId.Value);
                    ImGui.TextColored(ColorError, $"Current Gear: {actual.FullName} (different materia)");
                    break;
                case MeldSlotMatchState.MissingItem:
                    ImGui.TextColored(ColorMuted, "Current Gear: Item not yet owned");
                    break;
            }
        }

        if (detail.IsOvermeld)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorMuted, "Tip: Overmeld slots must be melded in exact order.");
        }
    }

    private static void DrawOwnershipCell(ItemOwnershipResult ownership)
    {
        var color = ownership.State switch
        {
            ItemOwnershipState.Equipped => ownership.IsFullyMelded ? ColorSuccess : ColorWarning,
            ItemOwnershipState.OwnedInArmoury or ItemOwnershipState.OwnedInBags or ItemOwnershipState.OwnedInSaddlebag =>
                ownership.IsFullyMelded ? ColorOwned : ColorWarning,
            ItemOwnershipState.Missing => ColorMissing,
            _ => ColorMuted,
        };

        var text = ownership.IsOwned && ownership.ExpectedMateriaCount > 0
            ? $"{ownership.ShortLabel} ({ownership.MatchedMateriaCount}/{ownership.ExpectedMateriaCount})"
            : ownership.ShortLabel;

        ImGui.TextColored(color, text);
    }

    private void DrawItemTooltip(ResolvedItemInfo itemInfo, BisItemSlot slot, ItemOwnershipResult ownership)
    {
        using var tip = ImRaii.Tooltip();
        ImGui.TextUnformatted(itemInfo.Name);
        if (itemInfo.ItemLevel > 0)
            ImGui.TextColored(ColorMuted, $"Item Level {itemInfo.ItemLevel} · {slot.Slot.ToDisplayName()} · {itemInfo.MateriaSlots} Guaranteed Slot(s)");

        if (itemInfo.SubStats.Count > 0)
        {
            ImGui.Separator();
            foreach (var (stat, val) in itemInfo.SubStats)
                ImGui.TextUnformatted($"  {stat} +{val}");
        }

        if (ownership.SlotDetails.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(ColorMuted, "Melds by Slot:");
            foreach (var detail in ownership.SlotDetails)
            {
                var mat = gameData.GetMateriaInfo(detail.ExpectedMateriaItemId);
                var kind = detail.IsOvermeld ? $"Slot {detail.SlotNumber} (OM #{detail.OvermeldIndex})" : $"Slot {detail.SlotNumber} (Guaranteed)";
                var statusSuffix = detail.MatchState == MeldSlotMatchState.Matched ? " [OK]" : string.Empty;
                ImGui.TextColored(detail.IsOvermeld ? ColorOvermeld : ColorGuaranteed, $"  {kind}: ");
                ImGui.SameLine(0, 0);
                ImGui.TextColored(mat.Color, $"{mat.FullName}{statusSuffix}");
            }
        }

        if (ownership.State != ItemOwnershipState.Unknown)
        {
            ImGui.Separator();
            ImGui.TextUnformatted($"Status: {ownership.ShortLabel}");
            if (ownership.IsOwned && ownership.ExpectedMateriaCount > 0)
                ImGui.TextUnformatted($"Melds Matched: {ownership.MatchedMateriaCount} / {ownership.ExpectedMateriaCount}");
        }

        if (acquisitionService.IsReady)
        {
            var acq = acquisitionService.ResolveAcquisition(slot.ItemId, inventoryTracker.GetItemQuantityOwned);
            ImGui.Separator();
            ImGui.TextColored(ColorAccent, $"How to Get: {acq.PrimarySummary}");
            if (acq.PrimaryVendor != null)
                ImGui.TextColored(ColorOwned, $"Vendor: {acq.PrimaryVendor.ShortLocation}");
            if (!string.IsNullOrWhiteSpace(acq.DutyOrDropGuidance))
            {
                ImGui.PushTextWrapPos(360f * ImGuiHelpers.GlobalScale);
                ImGui.TextColored(ColorMuted, acq.DutyOrDropGuidance);
                ImGui.PopTextWrapPos();
            }
        }

        ImGui.Spacing();
        ImGui.TextColored(ColorMuted, "Right-click row to copy name or link in chat.");
    }

    private void DrawNextUpgradeQuickBanner(List<UpgradeRecommendation> recommendations)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var top = recommendations[0];
        var relicGoal = recommendations.FirstOrDefault(r => r.IsLongTermRelic);

        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.14f, 0.20f, 0.28f, 0.65f));
        using var child = ImRaii.Child("VisiBiS_NextUpgradeBanner", new Vector2(0, 34f * scale), true, ImGuiWindowFlags.NoScrollbar);
        if (!child.Success)
            return;

        ImGui.AlignTextToFramePadding();
        var heading = top.IsLongTermRelic ? "Final BiS Goal:" : "Next Quick Upgrade #1:";
        ImGui.TextColored(top.IsLongTermRelic ? ColorRelic : ColorAccent, heading);
        ImGui.SameLine(0, 6f * scale);
        DrawGameIcon(top.BisItemIconId, new Vector2(20f * scale, 20f * scale));
        ImGui.SameLine(0, 5f * scale);
        ImGui.TextUnformatted($"{top.Slot.ToDisplayName()} — {top.BisItemName}");
        ImGui.SameLine(0, 8f * scale);

        var deltaStr = top.ItemLevelDelta > 0
            ? $"(+{top.ItemLevelDelta} iLvl)"
            : "(BiS Substats)";
        ImGui.TextColored(top.Acquisition.CanAffordPrimary ? ColorSuccess : ColorOwned, deltaStr);

        if (top.Acquisition.CanAffordPrimary)
        {
            ImGui.SameLine(0, 6f * scale);
            ImGui.TextColored(ColorSuccess, "[Ready to Buy]");
        }

        if (relicGoal != null && !top.IsLongTermRelic)
        {
            ImGui.SameLine(0, 8f * scale);
            ImGui.TextColored(ColorRelic, "[+ Chip away at Relic]");
            if (ImGui.IsItemHovered())
            {
                using var tip = ImRaii.Tooltip();
                ImGui.PushTextWrapPos(340f * scale);
                ImGui.TextColored(ColorRelic, $"Long-Term BiS: {relicGoal.BisItemName} (iLvl {relicGoal.BisItemLevel})");
                ImGui.TextWrapped("Your BiS weapon is a final-stage Relic, which takes time to complete and is only BiS at its last step. Work on it steadily while focusing on faster gear upgrades first.");
                ImGui.PopTextWrapPos();
            }
        }

        // Right-aligned quick actions
        var hasVendor = top.Acquisition.PrimaryVendor != null;
        var buttonsWidth = (hasVendor ? 235f : 115f) * scale;
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > buttonsWidth)
            ImGui.SameLine(ImGui.GetCursorPosX() + avail - buttonsWidth);
        else
            ImGui.SameLine();

        if (hasVendor && top.Acquisition.PrimaryVendor != null)
        {
            DrawVendorActionButtons(top.Acquisition.PrimaryVendor, top.BisItemName, "BannerTop", compact: true);
            ImGui.SameLine(0, 6f * scale);
        }

        if (ImGui.SmallButton("Upgrade Plan >"))
            focusUpgradesTabNextFrame = true;
    }

    private void DrawUpgradesAdvisorView(BisGearSet set, List<UpgradeRecommendation> recommendations)
    {
        var scale = ImGuiHelpers.GlobalScale;

        if (!clientState.IsLoggedIn)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorMuted, "Log in to automatically compare your equipped/owned gear against this BiS set.");
            return;
        }

        if (!config.ShowInventoryTracking)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorWarning, "Inventory tracking is disabled in Settings. Enable it to analyze your gear and upgrades.");
            return;
        }

        DrawFeedbackBanner();
        DrawVisiGateCompanionStrip();

        if (!acquisitionService.IsReady)
        {
            ImGui.TextColored(ColorMuted, "Indexing FFXIV vendor locations, token costs, and raid info from Lumina...");
        }

        if (recommendations.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorSuccess, $"You already own every piece of '{set.Name}' for {selectedJob.Name}!");
            ImGui.TextColored(ColorMuted, "Check the Step-by-Step Meld Guide tab to finish any remaining materia melds.");
            return;
        }

        var relicRecs = recommendations.Where(r => r.IsLongTermRelic).ToList();
        var quickRecs = recommendations.Where(r => !r.IsLongTermRelic).ToList();

        // If the BiS set uses a Relic weapon/shield you don't own yet, show a dedicated Long-Term Relic callout
        // explaining that it's only BiS at the final step and pointing you to faster immediate gear upgrades first!
        if (relicRecs.Count > 0 && quickRecs.Count > 0)
        {
            DrawRelicLongTermBanner(relicRecs, quickRecs);
            ImGui.Spacing();
        }

        // Hero Card for #1 Recommended Next Upgrade (prioritizes the best quick non-relic upgrade first)
        DrawUpgradeHeroCard(recommendations[0], hasRelicInSet: relicRecs.Count > 0);
        ImGui.Spacing();

        var isOnSelectedJob = playerState.IsLoaded &&
                              JobInfo.FindByClassJobId(playerState.ClassJob.RowId) == selectedJob;
        ImGui.TextColored(
            ColorMuted,
            isOnSelectedJob
                ? $"Prioritized Upgrade Roadmap ({recommendations.Count} slots left — compared against your equipped {selectedJob.Abbreviation} gear):"
                : $"Prioritized Upgrade Roadmap ({recommendations.Count} slots left — compared against your highest-iLvl owned {selectedJob.Abbreviation} gear):");

        const ImGuiTableFlags flags =
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.BordersInnerH |
            ImGuiTableFlags.Resizable |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingStretchProp;

        using var table = ImRaii.Table("VisiBiS_UpgradesTable", 7, flags, Vector2.Zero);
        if (!table.Success)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 28f * scale);
        ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 68f * scale);
        ImGui.TableSetupColumn("Current Gear", ImGuiTableColumnFlags.WidthStretch, 1.55f);
        ImGui.TableSetupColumn("BiS Target", ImGuiTableColumnFlags.WidthStretch, 1.75f);
        ImGui.TableSetupColumn("Gain", ImGuiTableColumnFlags.WidthFixed, 66f * scale);
        ImGui.TableSetupColumn("Where & Cost (Tokens / Tomes / Duty)", ImGuiTableColumnFlags.WidthStretch, 2.35f);
        ImGui.TableSetupColumn("Go", ImGuiTableColumnFlags.WidthFixed, 110f * scale);
        ImGui.TableHeadersRow();

        foreach (var rec in recommendations)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, 32f * scale);
            using var id = ImRaii.PushId($"Upg_{rec.Slot}_{rec.BisSlot.ItemId}");

            // Col 0: Rank
            ImGui.TableSetColumnIndex(0);
            ImGui.AlignTextToFramePadding();
            if (rec.IsLongTermRelic)
                ImGui.TextColored(ColorRelic, "Relic");
            else
                ImGui.TextColored(rec.Rank == 1 ? ColorAccent : ColorMuted, $"#{rec.Rank}");

            // Col 1: Slot
            ImGui.TableSetColumnIndex(1);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, rec.Slot.ToDisplayName());

            // Col 2: Current Gear
            ImGui.TableSetColumnIndex(2);
            if (rec.CurrentGear != null)
            {
                DrawGameIcon(rec.CurrentGear.IconId, new Vector2(22f * scale, 22f * scale));
                ImGui.SameLine(0, 5f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{rec.CurrentGear.ItemName} ({rec.CurrentGear.ItemLevel})");
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(ColorMissing, "None detected");
            }

            // Col 3: BiS Target
            ImGui.TableSetColumnIndex(3);
            DrawGameIcon(rec.BisItemIconId, new Vector2(22f * scale, 22f * scale));
            ImGui.SameLine(0, 5f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{rec.BisItemName} ({rec.BisItemLevel})");
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                LinkItemInChat(gameData.GetItemInfo(rec.BisSlot.ItemId, rec.BisItemName));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Click to link BiS item in chat.");

            // Col 4: Gain
            ImGui.TableSetColumnIndex(4);
            ImGui.AlignTextToFramePadding();
            if (rec.ItemLevelDelta > 0)
                ImGui.TextColored(ColorSuccess, $"+{rec.ItemLevelDelta} iLvl");
            else if (rec.ItemLevelDelta == 0)
                ImGui.TextColored(ColorOwned, "Substats");
            else
                ImGui.TextColored(ColorMuted, $"{rec.ItemLevelDelta} (Sync)");

            // Col 5: Where & Cost
            ImGui.TableSetColumnIndex(5);
            ImGui.AlignTextToFramePadding();
            DrawInlineAcquisitionSummary(rec.Acquisition);
            if (ImGui.IsItemHovered())
                DrawAcquisitionTooltip(rec);

            // Col 6: Go / Navigation Actions
            ImGui.TableSetColumnIndex(6);
            if (rec.Acquisition.PrimaryVendor != null)
            {
                DrawVendorActionButtons(rec.Acquisition.PrimaryVendor, rec.BisItemName, $"Row_{rec.Rank}", compact: true);
            }
            else if (rec.Acquisition.BaseVendor != null)
            {
                DrawVendorActionButtons(rec.Acquisition.BaseVendor, rec.BisItemName, $"RowBase_{rec.Rank}", compact: true);
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                var badge = rec.Acquisition.Kind switch
                {
                    AcquisitionKind.CraftedOrMarket => "Market / Craft",
                    AcquisitionKind.RelicQuest => "Relic Quest",
                    AcquisitionKind.UltimateTotem => "Run Ultimate",
                    _ => "Run Duty",
                };
                ImGui.TextColored(ColorMuted, badge);
                if (ImGui.IsItemHovered())
                    DrawAcquisitionTooltip(rec);
            }
        }
    }

    private void DrawRelicLongTermBanner(
        List<UpgradeRecommendation> relicRecs,
        List<UpgradeRecommendation> quickRecs)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var primaryRelic = relicRecs[0];
        var nextFewQuick = string.Join(", ", quickRecs.Take(3).Select(r => $"{r.Slot.ToDisplayName()} ({r.BisItemName})"));

        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.20f, 0.14f, 0.27f, 0.72f));
        using var card = ImRaii.Child("VisiBiS_RelicGoalCard", new Vector2(0, 92f * scale), true);
        if (!card.Success)
            return;

        DrawGameIcon(primaryRelic.BisItemIconId, new Vector2(24f * scale, 24f * scale));
        ImGui.SameLine(0, 7f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ColorRelic, $"LONG-TERM GOAL — RELIC BIS ({string.Join(" & ", relicRecs.Select(r => r.Slot.ToDisplayName()))}):");
        ImGui.SameLine(0, 6f * scale);
        ImGui.TextUnformatted($"{primaryRelic.BisItemName} (iLvl {primaryRelic.BisItemLevel})");

        ImGui.TextWrapped(
            "Keep chipping away at your Relic questline since it is your BiS weapon — however, a Relic only becomes BiS at its very final step, which takes a while to reach. " +
            $"While working toward it, focus first on faster upgrades below like {nextFewQuick}.");

        if (primaryRelic.ItemLevelDelta >= 10)
        {
            ImGui.TextColored(
                ColorMuted,
                $"Tip: Your current weapon is {primaryRelic.ItemLevelDelta} iLvl behind BiS — consider a quick interim weapon (Crafted / Extreme Trial / Tomestone) while progressing the Relic.");
        }
    }

    private void DrawUpgradeHeroCard(UpgradeRecommendation top, bool hasRelicInSet)
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.13f, 0.18f, 0.25f, 0.78f));
        using var card = ImRaii.Child("VisiBiS_HeroUpgrade", new Vector2(0, 142f * scale), true);
        if (!card.Success)
            return;

        // Top row: Title + Priority reason + Action buttons
        ImGui.AlignTextToFramePadding();
        var titlePrefix = top.IsLongTermRelic
            ? "FINAL REMAINING UPGRADE — RELIC BIS"
            : (hasRelicInSet ? "RECOMMENDED IMMEDIATE FOCUS (#1)" : "RECOMMENDED NEXT UPGRADE (#1)");
        ImGui.TextColored(top.IsLongTermRelic ? ColorRelic : ColorAccent, $"{titlePrefix} — {top.Slot.ToDisplayName().ToUpperInvariant()}");
        ImGui.SameLine(0, 10f * scale);
        ImGui.TextColored(top.Acquisition.CanAffordPrimary ? ColorSuccess : ColorOwned, $"[{top.PriorityReason}]");

        ImGui.Separator();

        // Comparison row: Current -> BiS
        if (top.CurrentGear != null)
        {
            DrawGameIcon(top.CurrentGear.IconId, new Vector2(28f * scale, 28f * scale));
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, $"{top.CurrentGear.ItemName} (iLvl {top.CurrentGear.ItemLevel})");
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMissing, "No current gear detected");
        }

        ImGui.SameLine(0, 10f * scale);
        ImGui.TextColored(ColorAccent, "-->");
        ImGui.SameLine(0, 10f * scale);

        DrawGameIcon(top.BisItemIconId, new Vector2(28f * scale, 28f * scale));
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{top.BisItemName} (iLvl {top.BisItemLevel})");

        ImGui.SameLine(0, 8f * scale);
        if (ImGui.SmallButton("Link##HeroLink"))
            LinkItemInChat(gameData.GetItemInfo(top.BisSlot.ItemId, top.BisItemName));

        // Acquisition details & live token/tomestone balances
        var acq = top.Acquisition;
        if (acq.PrimaryCosts.Count > 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorMuted, "Cost:");
            foreach (var cost in acq.PrimaryCosts)
            {
                ImGui.SameLine(0, 8f * scale);
                DrawGameIcon(cost.IconId, new Vector2(18f * scale, 18f * scale));
                ImGui.SameLine(0, 4f * scale);
                var color = cost.HasEnough ? ColorSuccess : ColorWarning;
                ImGui.TextColored(color, $"{cost.OwnedCount:N0} / {cost.RequiredCount:N0} {cost.ItemName}");
            }
        }
        else
        {
            ImGui.TextColored(ColorOwned, acq.PrimarySummary);
        }

        if (acq.BaseItemCosts.Count > 0)
        {
            ImGui.TextColored(ColorMuted, "Base Tome Item:");
            foreach (var bc in acq.BaseItemCosts)
            {
                ImGui.SameLine(0, 8f * scale);
                var color = bc.HasEnough ? ColorSuccess : ColorMuted;
                ImGui.TextColored(color, $"{bc.OwnedCount:N0} / {bc.RequiredCount:N0} {bc.ItemName}");
            }
        }

        // Location + Take Me There buttons OR What to Run info
        if (acq.PrimaryVendor != null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorOwned, $"Vendor: {acq.PrimaryVendor.ShortLocation}");
            ImGui.SameLine(0, 12f * scale);
            DrawVendorActionButtons(acq.PrimaryVendor, top.BisItemName, "Hero", compact: false);

            if (acq.BaseVendor != null && acq.BaseVendor.NpcId != acq.PrimaryVendor.NpcId)
            {
                ImGui.SameLine(0, 6f * scale);
                if (ImGui.SmallButton($"Flag Base Vendor ({acq.BaseVendor.NpcName})"))
                {
                    var ok = navigationService.FlagVendorOnMap(acq.BaseVendor, top.BisItemName, out var msg);
                    ShowExportFeedback(msg, !ok);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(acq.DutyOrDropGuidance))
        {
            ImGui.TextColored(ColorMuted, acq.DutyOrDropGuidance);
        }
    }

    private void DrawVendorActionButtons(VendorLocationInfo vendor, string itemName, string idSuffix, bool compact)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var canTp = navigationService.CanTeleportTo(vendor, out var tpReason);
        var via = navigationService.IsLifestreamAvailable() ? " (via Lifestream)" : " (standalone)";

        using (ImRaii.Disabled(!canTp))
        {
            var tpLabel = compact ? $"TP##TP_{idSuffix}" : $"Teleport & Flag##TP_{idSuffix}";
            if (ImGui.SmallButton(tpLabel))
            {
                var ok = navigationService.TeleportAndFlagVendor(vendor, itemName, out var msg);
                ShowExportFeedback(msg, !ok);
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(canTp
                ? $"Teleport to {vendor.NearestAetheryteName ?? vendor.ZoneName}{via} and flag {vendor.NpcName} ({vendor.FormattedCoordinates}) on your map."
                : tpReason);
        }

        ImGui.SameLine(0, 4f * scale);
        var flagLabel = compact ? $"Flag##Flag_{idSuffix}" : $"Flag on Map##Flag_{idSuffix}";
        if (ImGui.SmallButton(flagLabel))
        {
            var ok = navigationService.FlagVendorOnMap(vendor, itemName, out var msg);
            ShowExportFeedback(msg, !ok);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Open map pin at {vendor.ShortLocation} and print clickable <flag> in chat.");
    }

    private static void DrawInlineAcquisitionSummary(ItemAcquisitionInfo acq)
    {
        if (acq.PrimaryCosts.Count > 0)
        {
            var parts = acq.PrimaryCosts.Select(c => $"{c.OwnedCount}/{c.RequiredCount} {ShortenCurrencyName(c.ItemName)}");
            var prefix = acq.PrimaryVendor != null ? $"{acq.PrimaryVendor.ZoneName}: " : string.Empty;
            var color = acq.CanAffordPrimary ? ColorSuccess : ColorWarning;
            ImGui.TextColored(color, $"{prefix}{string.Join(" + ", parts)}");
            return;
        }

        ImGui.TextColored(ColorMuted, acq.PrimarySummary);
    }

    private void DrawAcquisitionTooltip(UpgradeRecommendation rec)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var acq = rec.Acquisition;

        using var tip = ImRaii.Tooltip();
        ImGui.TextColored(ColorAccent, $"{rec.BisItemName} (iLvl {rec.BisItemLevel})");
        ImGui.TextColored(ColorMuted, rec.PriorityReason);
        ImGui.Separator();

        if (acq.PrimaryCosts.Count > 0)
        {
            ImGui.TextUnformatted("Required Tokens / Currencies:");
            foreach (var c in acq.PrimaryCosts)
            {
                var col = c.HasEnough ? ColorSuccess : ColorWarning;
                ImGui.TextColored(col, $"  • {c.OwnedCount:N0} / {c.RequiredCount:N0} {c.ItemName}");
            }
        }

        if (acq.BaseItemCosts.Count > 0)
        {
            ImGui.TextUnformatted("Base Unaugmented Item Cost:");
            foreach (var c in acq.BaseItemCosts)
            {
                var col = c.HasEnough ? ColorSuccess : ColorMuted;
                ImGui.TextColored(col, $"  • {c.OwnedCount:N0} / {c.RequiredCount:N0} {c.ItemName}");
            }
        }

        if (acq.PrimaryVendor != null)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColorOwned, $"Vendor: {acq.PrimaryVendor.ShortLocation}");
            if (!string.IsNullOrWhiteSpace(acq.PrimaryVendor.NearestAetheryteName))
                ImGui.TextColored(ColorMuted, $"Nearest Aetheryte: {acq.PrimaryVendor.NearestAetheryteName}");
        }

        if (!string.IsNullOrWhiteSpace(acq.DutyOrDropGuidance))
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(360f * scale);
            ImGui.TextWrapped(acq.DutyOrDropGuidance);
            ImGui.PopTextWrapPos();
        }
    }

    private static string ShortenCurrencyName(string name)
    {
        return name
            .Replace("Allagan Tomestone of ", "Tomes of ", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private static string ShortenCompactMateria(string compactName)
    {
        // "Crit XII (+54)" -> "Crit XII" to keep inline gear rows super clean while tooltips show full +54 bonus
        var paren = compactName.IndexOf(" (", StringComparison.Ordinal);
        return paren > 0 ? compactName[..paren] : compactName;
    }

    private void DrawGameIcon(uint iconId, Vector2 size, bool hq = false)
    {
        if (iconId == 0)
        {
            ImGui.Dummy(size);
            return;
        }

        var lookup = new GameIconLookup(iconId, itemHq: hq);
        var tex = textureProvider.GetFromGameIcon(lookup).GetWrapOrDefault();
        if (tex != null)
            ImGui.Image(tex.Handle, size);
        else
            ImGui.Dummy(size);
    }

    private void LinkItemInChat(ResolvedItemInfo item)
    {
        try
        {
            var se = new SeStringBuilder()
                .AddText("[VisiBiS] ")
                .Append(SeString.CreateItemLink(item.ItemId, item.CanBeHq))
                .BuiltString;
            chatGui.Print(se);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to print item link for {ItemId}", item.ItemId);
        }
    }

    private void ShowExportFeedback(string message, bool isError)
    {
        exportFeedbackMessage = message;
        exportFeedbackIsError = isError;
        exportFeedbackUntilUtc = DateTimeOffset.UtcNow.AddSeconds(6);
    }

    private void SyncActiveSetToIpc()
    {
        BisSheet? sheet;
        int setIdx;
        JobInfo job;
        lock (stateLock)
        {
            sheet = currentSheet;
            setIdx = selectedSetIndex;
            job = selectedJob;
        }

        if (sheet == null || sheet.Sets.Count == 0 || setIdx < 0 || setIdx >= sheet.Sets.Count)
            return;

        var activeSet = sheet.Sets[setIdx];
        var summary = inventoryTracker.BuildMateriaSummary(activeSet, gameData);
        var effectiveScope = config.ShowInventoryTracking && clientState.IsLoggedIn
            ? shoppingScope
            : ShoppingListScope.FullSet;

        var shoppingDict = ShoppingListExporter.ToItemQuantityDictionary(
            ShoppingListExporter.BuildExportRows(summary, effectiveScope, id => gameData.GetMateriaInfo(id).FullName));
        var fullDict = ShoppingListExporter.ToItemQuantityDictionary(
            ShoppingListExporter.BuildExportRows(summary, ShoppingListScope.FullSet, id => gameData.GetMateriaInfo(id).FullName));

        var orderedMelds = new Dictionary<uint, uint[]>();
        foreach (var item in activeSet.Items)
        {
            if (item.MateriaItemIds.Count > 0)
                orderedMelds[item.ItemId] = item.MateriaItemIds.ToArray();
        }

        var upgrades = config.ShowInventoryTracking && clientState.IsLoggedIn
            ? inventoryTracker.BuildUpgradeRecommendations(activeSet, job, gameData, acquisitionService, playerState)
            : [];

        interopService.UpdateActiveSetState(job.Abbreviation, activeSet.Name, shoppingDict, fullDict, orderedMelds, upgrades);
    }

    private void DrawVisiGateCompanionStrip()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var hasVisiGate = interopService.IsVisiGateAvailable();

        if (hasVisiGate)
        {
            var headline = interopService.GetVisiGateReadinessHeadline()
                ?? "VisiGate is connected — view which Savage raids, Extremes & Ultimates your iLvl and next upgrades unlock.";
            using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.12f, 0.22f, 0.20f, 0.65f));
            using var bar = ImRaii.Child("VisiBiS_VisiGateConnected", new Vector2(0, 32f * scale), true, ImGuiWindowFlags.NoScrollbar);
            if (!bar.Success)
                return;

            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorSuccess, "VisiGate:");
            ImGui.SameLine(0, 6f * scale);
            ImGui.TextUnformatted(headline);

            var btnW = 110f * scale;
            var avail = ImGui.GetContentRegionAvail().X;
            if (avail > btnW)
                ImGui.SameLine(ImGui.GetCursorPosX() + avail - btnW);
            else
                ImGui.SameLine();

            if (ImGui.SmallButton("Open VisiGate"))
                interopService.TryOpenVisiGate();

            ImGui.Spacing();
        }
        else if (!config.DismissVisiGateNotice)
        {
            using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.16f, 0.16f, 0.20f, 0.65f));
            using var bar = ImRaii.Child("VisiBiS_VisiGateNotice", new Vector2(0, 32f * scale), true, ImGuiWindowFlags.NoScrollbar);
            if (!bar.Success)
                return;

            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColorAccent, "Companion Plugin:");
            ImGui.SameLine(0, 6f * scale);
            ImGui.TextColored(ColorMuted, "Install VisiGate to see which Raids/Trials your iLvl (and these upgrades) qualify for + quest unlock guides & TP.");

            var btnW = 68f * scale;
            var avail = ImGui.GetContentRegionAvail().X;
            if (avail > btnW)
                ImGui.SameLine(ImGui.GetCursorPosX() + avail - btnW);
            else
                ImGui.SameLine();

            if (ImGui.SmallButton("Dismiss##VisiGateDismiss"))
            {
                config.DismissVisiGateNotice = true;
                saveConfig();
            }

            ImGui.Spacing();
        }
    }

    private bool TryGetPlayerCombatJob([NotNullWhen(true)] out JobInfo? job)
    {
        job = null;
        if (!clientState.IsLoggedIn || !playerState.IsLoaded)
            return false;

        job = JobInfo.FindByClassJobId(playerState.ClassJob.RowId);
        return job != null;
    }

    private void SelectJob(JobInfo job)
    {
        selectedJob = job;
        config.LastSelectedJob = job.Abbreviation;
        saveConfig();
        RequestCatalogLoad(forceRefresh: false);
    }

    private void RequestCatalogLoad(bool forceRefresh)
    {
        catalogCts?.Cancel();
        catalogCts?.Dispose();
        catalogCts = new CancellationTokenSource();
        var ct = catalogCts.Token;

        var job = selectedJob;
        var source = selectedSource;

        lock (stateLock)
        {
            isLoadingCatalog = true;
            catalogError = null;
            catalogEntries = [];
            selectedEntry = null;
            currentSheet = null;
            sheetError = null;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var entries = await catalogService.GetCatalogForJobAsync(job, source, forceRefresh, ct)
                    .ConfigureAwait(false);

                if (ct.IsCancellationRequested)
                    return;

                var autoPick = entries
                    .OrderBy(e => BisCatalogService.GetTierSortOrder(e.TierCategory))
                    .FirstOrDefault();

                lock (stateLock)
                {
                    catalogEntries = entries;
                    isLoadingCatalog = false;
                }

                if (autoPick != null)
                    SelectCatalogEntry(autoPick, forceRefresh);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Superseded by newer selection
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Failed to load BiS catalog for {Job} ({Source})", job.Abbreviation, source);
                if (!ct.IsCancellationRequested)
                {
                    lock (stateLock)
                    {
                        isLoadingCatalog = false;
                        catalogError = ex.Message;
                    }
                }
            }
        }, ct);
    }

    private void SelectCatalogEntry(BisCatalogEntry entry, bool forceRefresh)
    {
        sheetCts?.Cancel();
        sheetCts?.Dispose();
        sheetCts = new CancellationTokenSource();
        var ct = sheetCts.Token;

        lock (stateLock)
        {
            selectedEntry = entry;
            selectedSetIndex = 0;
            isLoadingSheet = true;
            sheetError = null;
            currentSheet = null;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var sheet = await catalogService.LoadSheetAsync(entry.Link, forceRefresh, ct)
                    .ConfigureAwait(false);

                if (ct.IsCancellationRequested)
                    return;

                lock (stateLock)
                {
                    currentSheet = sheet;
                    selectedSetIndex = 0;
                    isLoadingSheet = false;
                }

                SyncActiveSetToIpc();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Superseded by newer selection
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Failed to load BiS sheet {Title}", entry.Title);
                if (!ct.IsCancellationRequested)
                {
                    lock (stateLock)
                    {
                        isLoadingSheet = false;
                        sheetError = ex.Message;
                    }
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        inventoryTracker.SnapshotUpdated -= SyncActiveSetToIpc;
        catalogCts?.Cancel();
        catalogCts?.Dispose();
        sheetCts?.Cancel();
        sheetCts?.Dispose();
    }
}
