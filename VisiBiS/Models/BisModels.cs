namespace VisiBiS.Models;

public enum BisSourceKind
{
    TheBalance = 0,
    XivGearStatic = 1,
    CustomImported = 2,
}

public enum BisLinkProvider
{
    XivGearStaticPath,
    XivGearShortlink,
    EtroGearset,
}

public sealed record BisLinkReference(
    BisLinkProvider Provider,
    string Identifier,
    int? OnlySetIndex,
    string OriginalUrl);

public sealed class BisCatalogEntry
{
    public required string Id { get; init; }
    public required string JobAbbreviation { get; init; }
    public required string TierCategory { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public required BisSourceKind Source { get; init; }
    public required BisLinkReference Link { get; init; }
    public string? SourcePageUrl { get; init; }
}

public sealed class BisSheet
{
    public required string Title { get; init; }
    public string? JobAbbreviation { get; init; }
    public int Level { get; init; }
    public string? Description { get; init; }
    public string? SourceUrl { get; init; }
    public DateTimeOffset FetchedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool FromCache { get; init; }
    public required List<BisGearSet> Sets { get; init; }
}

public enum CombatModeKind
{
    Unspecified = 0,
    Evolved = 1,
    Reborn = 2,
}

public sealed class BisGearSet
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public uint? FoodItemId { get; init; }
    public string? FoodFallbackName { get; init; }
    public CombatModeKind CombatMode { get; init; } = CombatModeKind.Unspecified;
    public required List<BisItemSlot> Items { get; init; }
    public BisStatsSummary? Stats { get; init; }
}

public sealed class BisItemSlot
{
    public required GearSlot Slot { get; init; }
    public required uint ItemId { get; init; }
    public string? FallbackName { get; init; }
    public List<uint> MateriaItemIds { get; init; } = [];
    public Dictionary<string, int> RelicStats { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class BisStatsSummary
{
    public double? Gcd { get; init; }
    public double? AverageItemLevel { get; init; }
    public int? BaseSubStat { get; init; }
    public int? Crit { get; init; }
    public int? DirectHit { get; init; }
    public int? Determination { get; init; }
    public int? SkillSpeed { get; init; }
    public int? SpellSpeed { get; init; }
    public int? Tenacity { get; init; }
    public int? Piety { get; init; }
    public int? Hp { get; init; }
}

public sealed class MateriaSummaryItem
{
    public required uint MateriaItemId { get; init; }
    public int TotalRequired { get; init; }
    public int GuaranteedSlots { get; init; }
    public int OvermeldSlots { get; init; }
    public int StillNeeded { get; init; }
    public int OwnedInInventory { get; init; }

    public int ToBuy => Math.Max(0, StillNeeded - OwnedInInventory);

    public int GetQuantityForScope(ShoppingListScope scope) => scope switch
    {
        ShoppingListScope.ToBuy => ToBuy,
        ShoppingListScope.AllUnmelded => StillNeeded,
        ShoppingListScope.FullSet => TotalRequired,
        _ => ToBuy,
    };
}

public sealed class ImportedBisEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public string JobAbbreviation { get; set; } = string.Empty;
    public string TierCategory { get; set; } = "Imported";
    public string Url { get; set; } = string.Empty;
    public DateTimeOffset AddedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
