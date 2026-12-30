namespace VisiBiS.Services;

/// <summary>
/// Translates the cost column of a <c>SpecialShop</c> row into a real item ID.
/// Depending on the shop's <c>UseCurrencyType</c>, small cost values are currency indexes, not item IDs.
/// </summary>
public static class ShopCurrencyResolver
{
    /// <summary>Cost values are indexes into a fixed list of Poetics and scrips.</summary>
    private const byte FixedCurrencyList = 16;

    /// <summary>
    /// Cost values are either a <c>Tomestones</c> row ID (1 = Poetics, 2 = uncapped, 3 = capped) or a direct item ID.
    /// </summary>
    private const byte TomestonesOrItems = 2;
    private const byte Tomestones = 4;

    /// <param name="tomestoneToItem">Current <c>Tomestones</c> row ID to item ID map from <c>TomestonesItem</c>.</param>
    /// <remarks>
    /// Two shops for crafting and gathering tools also use type 4 for scrips and are indistinguishable here
    /// from tomestone shops. They sell no combat gear, so they are not special-cased.
    /// </remarks>
    public static uint Resolve(
        byte useCurrencyType,
        uint rawCostId,
        IReadOnlyDictionary<uint, uint> tomestoneToItem) => useCurrencyType switch
    {
        FixedCurrencyList => rawCostId switch
        {
            1 => 28,    // Allagan Tomestone of Poetics
            2 => 33913, // Purple Crafters' Scrip
            4 => 33914, // Purple Gatherers' Scrip
            6 => 41784, // Orange Crafters' Scrip
            7 => 41785, // Orange Gatherers' Scrip
            _ => rawCostId,
        },
        TomestonesOrItems or Tomestones => tomestoneToItem.GetValueOrDefault(rawCostId, rawCostId),
        _ => rawCostId,
    };
}
