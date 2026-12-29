namespace VisiBiS.Models;

public enum ItemOwnershipState
{
    Unknown = 0,
    Missing = 1,
    OwnedInSaddlebag = 2,
    OwnedInBags = 3,
    OwnedInArmoury = 4,
    Equipped = 5,
}

public enum MeldSlotMatchState
{
    Unknown = 0,
    MissingItem = 1,
    Empty = 2,
    Mismatch = 3,
    Matched = 4,
}

/// <summary>
/// Detailed per-socket meld expectation and live comparison for a single materia slot (1..5).
/// </summary>
public sealed record MeldSlotDetail(
    int SlotNumber,
    bool IsOvermeld,
    int OvermeldIndex,
    uint ExpectedMateriaItemId,
    uint? ActualMateriaItemId,
    MeldSlotMatchState MatchState)
{
    public string SlotLabel => IsOvermeld ? $"OM {OvermeldIndex}" : $"Slot {SlotNumber}";
    public string CompactSlotTag => IsOvermeld ? $"M{SlotNumber}*" : $"M{SlotNumber}";
}

public sealed record ItemOwnershipResult(
    ItemOwnershipState State,
    int OwnedCount,
    int MatchedMateriaCount,
    int ExpectedMateriaCount,
    IReadOnlyList<MeldSlotDetail> SlotDetails)
{
    public bool IsOwned => State >= ItemOwnershipState.OwnedInSaddlebag;

    public bool IsFullyMelded => ExpectedMateriaCount == 0 || MatchedMateriaCount >= ExpectedMateriaCount;

    public string ShortLabel => State switch
    {
        ItemOwnershipState.Equipped => "Equipped",
        ItemOwnershipState.OwnedInArmoury => "Armoury",
        ItemOwnershipState.OwnedInBags => "Inventory",
        ItemOwnershipState.OwnedInSaddlebag => "Saddlebag",
        ItemOwnershipState.Missing => "Missing",
        _ => "-",
    };
}

public enum ShoppingListScope
{
    ToBuy = 0,
    AllUnmelded = 1,
    FullSet = 2,
}
