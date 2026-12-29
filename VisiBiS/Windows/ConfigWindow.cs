using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using VisiBiS.Models;
using VisiBiS.Services;

namespace VisiBiS.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly BisCatalogService catalogService;
    private readonly DiskCacheService diskCache;
    private readonly InventoryTrackerService inventoryTracker;
    private readonly Action onSettingsChanged;

    private string? cacheMessage;

    public ConfigWindow(
        Configuration config,
        Action saveConfig,
        BisCatalogService catalogService,
        DiskCacheService diskCache,
        InventoryTrackerService inventoryTracker,
        Action onSettingsChanged)
        : base("VisiBiS Settings###VisiBiS_ConfigWindow")
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.catalogService = catalogService;
        this.diskCache = diskCache;
        this.inventoryTracker = inventoryTracker;
        this.onSettingsChanged = onSettingsChanged;

        Size = new Vector2(520, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 340),
            MaximumSize = new Vector2(1000, 900),
        };
    }

    public override void Draw()
    {
        var changed = false;

        ImGui.TextUnformatted("General");
        ImGui.Separator();

        var sourceNames = new[] { "The Balance (All 21 Jobs)", "XIVGear Static BiS CDN", "Imported / Custom" };
        var sourceIdx = (int)config.DefaultSource;
        ImGui.SetNextItemWidth(240f * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("Default Source", ref sourceIdx, sourceNames, sourceNames.Length))
        {
            config.DefaultSource = (BisSourceKind)sourceIdx;
            changed = true;
        }

        var autoJob = config.AutoSelectCurrentJob;
        if (ImGui.Checkbox("Auto-select my currently equipped combat job on open", ref autoJob))
        {
            config.AutoSelectCurrentJob = autoJob;
            changed = true;
        }

        var showArchive = config.ShowArchivedTiers;
        if (ImGui.Checkbox("Show archived / older expansion tiers in XIVGear Static BiS", ref showArchive))
        {
            config.ShowArchivedTiers = showArchive;
            changed = true;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Display & Read-Only Tracking");
        ImGui.Separator();

        var trackInv = config.ShowInventoryTracking;
        if (ImGui.Checkbox("Track owned / equipped BiS items & melds (read-only)", ref trackInv))
        {
            config.ShowInventoryTracking = trackInv;
            inventoryTracker.MarkDirty();
            changed = true;
        }

        using (ImRaii.Disabled(!config.ShowInventoryTracking))
        {
            var saddlebag = config.IncludeSaddlebagInTracking;
            if (ImGui.Checkbox("Include Chocobo Saddlebag in ownership check", ref saddlebag))
            {
                config.IncludeSaddlebagInTracking = saddlebag;
                inventoryTracker.MarkDirty();
                changed = true;
            }
        }

        var compactMat = config.CompactMateriaNames;
        if (ImGui.Checkbox("Use compact materia names in gear table (e.g. 'Crit XII (+54)')", ref compactMat))
        {
            config.CompactMateriaNames = compactMat;
            changed = true;
        }

        var showMatSummary = config.ShowMateriaSummary;
        if (ImGui.Checkbox("Show Materia Shopping List panel under Gear & Melds", ref showMatSummary))
        {
            config.ShowMateriaSummary = showMatSummary;
            changed = true;
        }

        var autoEnableAllagan = config.AutoEnableAllaganToolsList;
        if (ImGui.Checkbox("Auto-enable newly created Allagan Tools list on export", ref autoEnableAllagan))
        {
            config.AutoEnableAllaganToolsList = autoEnableAllagan;
            changed = true;
        }

        var showVisiGateTip = !config.DismissVisiGateNotice;
        if (ImGui.Checkbox("Show VisiGate companion plugin notice when VisiGate is not installed", ref showVisiGateTip))
        {
            config.DismissVisiGateNotice = !showVisiGateTip;
            changed = true;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Caching & Network Etiquette");
        ImGui.Separator();

        var ttlHours = config.CacheDurationHours;
        ImGui.SetNextItemWidth(160f * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Cache duration (hours)", ref ttlHours, 1, 72))
        {
            config.CacheDurationHours = ttlHours;
            changed = true;
        }

        ImGui.TextDisabled($"Cached files on disk: {diskCache.GetCachedFileCount()}");
        if (ImGui.Button("Clear Local Cache"))
        {
            catalogService.ClearAllCaches();
            cacheMessage = "Cache cleared. Next view will fetch fresh BiS data.";
            onSettingsChanged();
        }

        if (!string.IsNullOrEmpty(cacheMessage))
        {
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(0.38f, 0.86f, 0.48f, 1.0f), cacheMessage);
        }

        ImGui.Spacing();
        ImGui.TextUnformatted($"Imported Links ({config.ImportedEntries.Count})");
        ImGui.Separator();

        if (config.ImportedEntries.Count == 0)
        {
            ImGui.TextDisabled("No custom imported links yet. Use '+ Import URL' in the main window.");
        }
        else
        {
            using var child = ImRaii.Child("VisiBiS_ImportedList", new Vector2(0, 120f * ImGuiHelpers.GlobalScale), true);
            if (child.Success)
            {
                int? removeIndex = null;
                for (var i = 0; i < config.ImportedEntries.Count; i++)
                {
                    var item = config.ImportedEntries[i];
                    using var id = ImRaii.PushId(item.Id);

                    if (ImGui.SmallButton("Remove"))
                        removeIndex = i;

                    ImGui.SameLine();
                    ImGui.TextUnformatted($"[{item.JobAbbreviation}] {item.Label} ({item.TierCategory})");
                }

                if (removeIndex.HasValue)
                {
                    config.ImportedEntries.RemoveAt(removeIndex.Value);
                    changed = true;
                    onSettingsChanged();
                }
            }
        }

        if (changed)
            saveConfig();
    }
}
