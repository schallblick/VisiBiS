using Dalamud.Configuration;
using VisiBiS.Models;

namespace VisiBiS;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>
    /// Preferred default BiS catalog source when opening the main window.
    /// </summary>
    public BisSourceKind DefaultSource { get; set; } = BisSourceKind.TheBalance;

    /// <summary>
    /// Automatically select the player's currently equipped combat job when opening VisiBiS.
    /// </summary>
    public bool AutoSelectCurrentJob { get; set; } = true;

    /// <summary>
    /// Last manually selected job abbreviation (used when not logged in or AutoSelectCurrentJob is disabled).
    /// </summary>
    public string LastSelectedJob { get; set; } = "PLD";

    /// <summary>
    /// Hours to keep downloaded BiS catalogs and sheets cached on disk before refreshing automatically.
    /// </summary>
    public int CacheDurationHours { get; set; } = 12;

    /// <summary>
    /// Show live read-only Equipped / Armoury / Bag ownership tracking.
    /// </summary>
    public bool ShowInventoryTracking { get; set; } = true;

    /// <summary>
    /// Include Chocobo Saddlebag when checking owned gear.
    /// </summary>
    public bool IncludeSaddlebagInTracking { get; set; } = true;

    /// <summary>
    /// Show compact materia abbreviations (e.g. "Crit XII") instead of full item names in the gear table.
    /// </summary>
    public bool CompactMateriaNames { get; set; } = true;

    /// <summary>
    /// Show the aggregated Materia Shopping List collapsible section below the gear list.
    /// </summary>
    public bool ShowMateriaSummary { get; set; } = true;

    /// <summary>
    /// Show archived/older tier entries from XIVGear Static BiS.
    /// </summary>
    public bool ShowArchivedTiers { get; set; } = false;

    /// <summary>
    /// Default scope for the Materia Shopping List and exports (ToBuy, AllUnmelded, or FullSet).
    /// </summary>
    public ShoppingListScope DefaultShoppingScope { get; set; } = ShoppingListScope.ToBuy;

    /// <summary>
    /// Automatically enable a newly created Allagan Tools list when exporting via IPC.
    /// </summary>
    public bool AutoEnableAllaganToolsList { get; set; } = true;

    /// <summary>
    /// Hide the optional VisiGate companion plugin banner in the Next Upgrades tab.
    /// </summary>
    public bool DismissVisiGateNotice { get; set; } = false;

    /// <summary>
    /// User-imported custom XIVGear / Etro links (e.g., copied from Icy Veins, Discord, or custom sheets).
    /// </summary>
    public List<ImportedBisEntry> ImportedEntries { get; set; } = [];
}
