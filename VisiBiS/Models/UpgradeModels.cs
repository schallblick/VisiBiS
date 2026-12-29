using System.Numerics;

namespace VisiBiS.Models;

public enum AcquisitionKind
{
    Unknown = 0,
    TomestoneVendor = 1,
    AugmentedTomestone = 2,
    RaidDropOrBook = 3,
    UltimateTotem = 4,
    ExtremeTrial = 5,
    RelicQuest = 6,
    CraftedOrMarket = 7,
    SpecialVendor = 8,
    SeasonalProgression = 9,
}

public sealed record CurrencyCostEntry(
    uint ItemId,
    string ItemName,
    uint RequiredCount,
    int OwnedCount,
    uint IconId)
{
    public bool HasEnough => OwnedCount >= RequiredCount;
}

public sealed record VendorLocationInfo(
    uint NpcId,
    string NpcName,
    string ZoneName,
    uint TerritoryId,
    uint MapId,
    Vector3 WorldPosition,
    float MapX,
    float MapY,
    uint? NearestAetheryteId,
    string? NearestAetheryteName)
{
    public string FormattedCoordinates => $"X: {MapX:0.0}, Y: {MapY:0.0}";
    public string ShortLocation => $"{NpcName} — {ZoneName} ({FormattedCoordinates})";
}

public sealed record ItemAcquisitionInfo(
    AcquisitionKind Kind,
    string PrimarySummary,
    string? DutyOrDropGuidance,
    IReadOnlyList<CurrencyCostEntry> PrimaryCosts,
    IReadOnlyList<CurrencyCostEntry> BaseItemCosts,
    VendorLocationInfo? PrimaryVendor,
    VendorLocationInfo? BaseVendor,
    bool IsCraftable,
    string? CrafterJobName)
{
    public bool CanBuyOrExchange => PrimaryVendor != null;

    public bool CanAffordPrimary =>
        PrimaryCosts.Count > 0 && PrimaryCosts.All(c => c.HasEnough);
}

public sealed record DetectedSlotGear(
    uint ItemId,
    string ItemName,
    uint ItemLevel,
    uint IconId,
    bool IsEquipped);

public sealed record UpgradeRecommendation(
    int Rank,
    GearSlot Slot,
    BisItemSlot BisSlot,
    DetectedSlotGear? CurrentGear,
    string BisItemName,
    uint BisItemLevel,
    uint BisItemIconId,
    int ItemLevelDelta,
    double ImpactScore,
    string PriorityReason,
    ItemAcquisitionInfo Acquisition,
    bool IsLongTermRelic = false);
