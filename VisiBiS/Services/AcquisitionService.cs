using System.Collections.Concurrent;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Resolves exact in-game FFXIV acquisition paths (Vendor NPC, Zone + Map X/Y, Nearest Aetheryte,
/// Tomestone/Book/Totem costs, Augmentation base items, Raid/Duty drop guidance, and Crafting recipes)
/// directly from Lumina game sheets with zero external scraping.
/// </summary>
public sealed partial class AcquisitionService
{
    private sealed record RawCost(uint ItemId, uint Quantity);

    private sealed record RawShopOffer(
        uint SpecialShopId,
        string ShopName,
        string? RequiredDutyName,
        List<RawCost> Costs);

    private sealed record RawNpcInfo(
        uint NpcId,
        string Name,
        VendorLocationInfo? Location);

    private sealed record StaticCostTemplate(uint ItemId, string ItemName, uint RequiredCount, uint IconId);

    private sealed record StaticAcquisitionTemplate(
        AcquisitionKind Kind,
        string PrimarySummary,
        string? DutyOrDropGuidance,
        List<StaticCostTemplate> PrimaryCosts,
        List<StaticCostTemplate> BaseItemCosts,
        VendorLocationInfo? PrimaryVendor,
        VendorLocationInfo? BaseVendor,
        bool IsCraftable,
        string? CrafterJobName);

    private readonly IDataManager dataManager;
    private readonly GameDataService gameData;
    private readonly IPluginLog log;

    private readonly Lock buildLock = new();
    private volatile bool isIndexed;
    private volatile bool isIndexing;

    private Dictionary<uint, List<RawShopOffer>> itemToOffers = new();
    private Dictionary<uint, List<RawNpcInfo>> shopToNpcs = new();
    private Dictionary<uint, string> itemToCrafter = new();
    private readonly ConcurrentDictionary<uint, string> itemDescriptions = new();
    private readonly ConcurrentDictionary<uint, StaticAcquisitionTemplate> staticTemplateCache = new();

    [GeneratedRegex(@"from\s+(?:the\s+)?(?<duty>[^.]+?)\.", RegexOptions.IgnoreCase)]
    private static partial Regex DutyFromDescriptionRegex();

    public AcquisitionService(IDataManager dataManager, GameDataService gameData, IPluginLog log)
    {
        this.dataManager = dataManager;
        this.gameData = gameData;
        this.log = log;
    }

    public bool IsReady => isIndexed;

    /// <summary>
    /// Ensures Lumina vendor/recipe index is built lazily on a background thread without blocking UI.
    /// </summary>
    public void EnsureIndexedAsync()
    {
        if (isIndexed || isIndexing)
            return;

        lock (buildLock)
        {
            if (isIndexed || isIndexing)
                return;
            isIndexing = true;
        }

        _ = Task.Run(() =>
        {
            try
            {
                BuildIndex();
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Failed to build Lumina vendor/acquisition index");
            }
            finally
            {
                isIndexed = true;
                isIndexing = false;
            }
        });
    }

    public ItemAcquisitionInfo ResolveAcquisition(uint itemId, Func<uint, int> getOwnedCount)
    {
        if (!isIndexed)
        {
            EnsureIndexedAsync();
            return new ItemAcquisitionInfo(
                Kind: AcquisitionKind.Unknown,
                PrimarySummary: "Indexing FFXIV vendor & duty data...",
                DutyOrDropGuidance: null,
                PrimaryCosts: [],
                BaseItemCosts: [],
                PrimaryVendor: null,
                BaseVendor: null,
                IsCraftable: false,
                CrafterJobName: null);
        }

        // Static vendor/cost/duty metadata is cached per itemId; only live owned currency counts are overlaid
        var template = staticTemplateCache.GetOrAdd(itemId, BuildStaticTemplate);

        var primaryCosts = template.PrimaryCosts.Count == 0
            ? (IReadOnlyList<CurrencyCostEntry>)[]
            : template.PrimaryCosts
                .Select(c => new CurrencyCostEntry(c.ItemId, c.ItemName, c.RequiredCount, getOwnedCount(c.ItemId), c.IconId))
                .ToList();

        var baseCosts = template.BaseItemCosts.Count == 0
            ? (IReadOnlyList<CurrencyCostEntry>)[]
            : template.BaseItemCosts
                .Select(c => new CurrencyCostEntry(c.ItemId, c.ItemName, c.RequiredCount, getOwnedCount(c.ItemId), c.IconId))
                .ToList();

        return new ItemAcquisitionInfo(
            Kind: template.Kind,
            PrimarySummary: template.PrimarySummary,
            DutyOrDropGuidance: template.DutyOrDropGuidance,
            PrimaryCosts: primaryCosts,
            BaseItemCosts: baseCosts,
            PrimaryVendor: template.PrimaryVendor,
            BaseVendor: template.BaseVendor,
            IsCraftable: template.IsCraftable,
            CrafterJobName: template.CrafterJobName);
    }

    private StaticAcquisitionTemplate BuildStaticTemplate(uint itemId)
    {
        var itemInfo = gameData.GetItemInfo(itemId);
        var isCraftable = itemToCrafter.TryGetValue(itemId, out var crafterJob);

        itemToOffers.TryGetValue(itemId, out var offers);
        RawShopOffer? bestOffer = null;
        VendorLocationInfo? bestVendor = null;

        if (offers != null && offers.Count > 0)
        {
            (bestOffer, bestVendor) = PickBestOffer(offers);
        }

        if (bestOffer != null)
        {
            var costs = bestOffer.Costs
                .Select(c =>
                {
                    var costInfo = gameData.GetItemInfo(c.ItemId);
                    return new StaticCostTemplate(c.ItemId, costInfo.Name, c.Quantity, costInfo.IconId);
                })
                .ToList();

            var baseCosts = new List<StaticCostTemplate>();
            VendorLocationInfo? baseVendor = null;
            var isAugmented = itemInfo.Name.StartsWith("Augmented ", StringComparison.OrdinalIgnoreCase);

            if (isAugmented)
            {
                foreach (var c in costs)
                {
                    if (itemToOffers.TryGetValue(c.ItemId, out var subOffers) && subOffers.Count > 0)
                    {
                        var (subOffer, subVendor) = PickBestOffer(subOffers);
                        if (subOffer != null)
                        {
                            baseVendor ??= subVendor;
                            foreach (var sc in subOffer.Costs)
                            {
                                var scInfo = gameData.GetItemInfo(sc.ItemId);
                                if (baseCosts.All(x => x.ItemId != sc.ItemId))
                                    baseCosts.Add(new StaticCostTemplate(sc.ItemId, scInfo.Name, sc.Quantity, scInfo.IconId));
                            }
                        }
                    }
                }
            }

            var (kind, summary, dutyHint) = ClassifyOffer(itemInfo, bestOffer, costs, baseCosts, bestVendor);

            return new StaticAcquisitionTemplate(
                Kind: kind,
                PrimarySummary: summary,
                DutyOrDropGuidance: dutyHint,
                PrimaryCosts: costs,
                BaseItemCosts: baseCosts,
                PrimaryVendor: bestVendor,
                BaseVendor: baseVendor,
                IsCraftable: isCraftable,
                CrafterJobName: crafterJob);
        }

        if (isCraftable)
        {
            return new StaticAcquisitionTemplate(
                Kind: AcquisitionKind.CraftedOrMarket,
                PrimarySummary: $"Crafted ({crafterJob}) or Market Board",
                DutyOrDropGuidance: "Craft via recipe or purchase HQ from the Market Board.",
                PrimaryCosts: [],
                BaseItemCosts: [],
                PrimaryVendor: null,
                BaseVendor: null,
                IsCraftable: true,
                CrafterJobName: crafterJob);
        }

        var itemDesc = GetItemDescription(itemId);
        if (itemInfo.Rarity == 4 || itemInfo.AcquisitionHint == "Relic")
        {
            return new StaticAcquisitionTemplate(
                Kind: AcquisitionKind.RelicQuest,
                PrimarySummary: "Relic Weapon / Shield Questline",
                DutyOrDropGuidance: !string.IsNullOrWhiteSpace(itemDesc)
                    ? itemDesc
                    : "Obtained by progressing the corresponding expansion's Relic Weapon questline.",
                PrimaryCosts: [],
                BaseItemCosts: [],
                PrimaryVendor: null,
                BaseVendor: null,
                IsCraftable: false,
                CrafterJobName: null);
        }

        if (itemInfo.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase))
        {
            return new StaticAcquisitionTemplate(
                Kind: AcquisitionKind.UltimateTotem,
                PrimarySummary: "Ultimate Raid Clear Totem Exchange",
                DutyOrDropGuidance: "Clear the corresponding Ultimate duty for a totem, then trade at the endgame raid vendor.",
                PrimaryCosts: [],
                BaseItemCosts: [],
                PrimaryVendor: null,
                BaseVendor: null,
                IsCraftable: false,
                CrafterJobName: null);
        }

        return new StaticAcquisitionTemplate(
            Kind: AcquisitionKind.RaidDropOrBook,
            PrimarySummary: itemInfo.ItemLevel > 0 ? $"Raid / Seasonal Gear (iLvl {itemInfo.ItemLevel})" : "Raid / Seasonal Gear",
            DutyOrDropGuidance: !string.IsNullOrWhiteSpace(itemDesc)
                ? itemDesc
                : "Obtained from endgame Raid drops/exchanges or Seasonal Adventure progression.",
            PrimaryCosts: [],
            BaseItemCosts: [],
            PrimaryVendor: null,
            BaseVendor: null,
            IsCraftable: false,
            CrafterJobName: null);
    }

    private (AcquisitionKind Kind, string Summary, string? DutyHint) ClassifyOffer(
        ResolvedItemInfo item,
        RawShopOffer offer,
        List<StaticCostTemplate> costs,
        List<StaticCostTemplate> baseCosts,
        VendorLocationInfo? vendor)
    {
        var costText = string.Join(" + ", costs.Select(c => $"{c.RequiredCount}x {c.ItemName}"));
        var dutyHints = new List<string>();

        if (!string.IsNullOrWhiteSpace(offer.RequiredDutyName))
            dutyHints.Add($"Duty: {offer.RequiredDutyName}");

        var isTomestone = costs.Any(c => c.ItemName.Contains("Tomestone", StringComparison.OrdinalIgnoreCase));
        var isSeasonal = offer.ShopName.Contains("Season", StringComparison.OrdinalIgnoreCase) ||
                         costs.Any(c => c.ItemName.Contains("Season", StringComparison.OrdinalIgnoreCase) ||
                                        c.ItemName.Contains("Adventure", StringComparison.OrdinalIgnoreCase));
        var isUltimateTotem = costs.Any(c => c.ItemName.Contains("Totem", StringComparison.OrdinalIgnoreCase)) &&
                              (item.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase) ||
                               costs.Any(c => GetItemDescription(c.ItemId).Contains("Ultimate", StringComparison.OrdinalIgnoreCase)));
        var isTrialTotem = costs.Any(c => c.ItemName.Contains("Totem", StringComparison.OrdinalIgnoreCase));
        var isRaidBook = costs.Any(c =>
            c.ItemName.Contains("Mythos", StringComparison.OrdinalIgnoreCase) ||
            c.ItemName.Contains("Manifesto", StringComparison.OrdinalIgnoreCase) ||
            c.ItemName.Contains("Datalog", StringComparison.OrdinalIgnoreCase) ||
            c.ItemName.Contains("Book", StringComparison.OrdinalIgnoreCase) ||
            c.ItemName.Contains("Page", StringComparison.OrdinalIgnoreCase) ||
            c.ItemName.Contains("Holo", StringComparison.OrdinalIgnoreCase));

        foreach (var cost in costs)
        {
            var desc = GetItemDescription(cost.ItemId);
            if (string.IsNullOrWhiteSpace(desc))
                continue;

            var extracted = ExtractDutySentence(desc);
            if (!string.IsNullOrWhiteSpace(extracted) &&
                !dutyHints.Any(h => h.Equals(extracted, StringComparison.OrdinalIgnoreCase)))
            {
                dutyHints.Add(extracted);
            }
        }

        if (item.Name.StartsWith("Augmented ", StringComparison.OrdinalIgnoreCase))
        {
            var baseSummary = baseCosts.Count > 0
                ? $"Base item costs {string.Join(" + ", baseCosts.Select(c => $"{c.RequiredCount}x {c.ItemName}"))}."
                : null;
            if (!string.IsNullOrWhiteSpace(baseSummary))
                dutyHints.Add(baseSummary);

            return (
                AcquisitionKind.AugmentedTomestone,
                $"Augment: {costText}",
                dutyHints.Count > 0 ? string.Join(" ", dutyHints) : "Upgrade base gear with a Savage/Alliance/Hunt upgrade material.");
        }

        if (isUltimateTotem)
        {
            return (
                AcquisitionKind.UltimateTotem,
                $"Ultimate Exchange: {costText}",
                dutyHints.Count > 0 ? string.Join(" ", dutyHints) : "Clear the Ultimate raid for a totem, then exchange at the vendor.");
        }

        if (isRaidBook)
        {
            var dropNote = dutyHints.Count > 0
                ? $"Direct Savage coffer drop OR trade books — {string.Join(" ", dutyHints)}"
                : "Drops directly as a Savage raid coffer, or trade raid books at the vendor.";
            return (
                AcquisitionKind.RaidDropOrBook,
                $"Raid Coffer or {costText}",
                dropNote);
        }

        if (isTrialTotem)
        {
            var dropNote = dutyHints.Count > 0
                ? $"Extreme Trial drop OR trade totems — {string.Join(" ", dutyHints)}"
                : "Drops directly from the Extreme Trial or trade totems at the vendor.";
            return (
                AcquisitionKind.ExtremeTrial,
                $"Trial Drop or {costText}",
                dropNote);
        }

        if (isTomestone)
        {
            var zoneHint = vendor != null ? $"Buy from {vendor.NpcName} in {vendor.ZoneName}." : "Buy from the Tomestone vendor.";
            return (
                AcquisitionKind.TomestoneVendor,
                $"Tomestone: {costText}",
                zoneHint);
        }

        if (isSeasonal)
        {
            var zoneHint = vendor != null ? $"Seasonal exchange at {vendor.NpcName} in {vendor.ZoneName}." : "Earned via Seasonal Adventure progression.";
            return (
                AcquisitionKind.SeasonalProgression,
                $"Seasonal: {costText}",
                zoneHint);
        }

        return (
            AcquisitionKind.SpecialVendor,
            $"Vendor: {costText}",
            dutyHints.Count > 0 ? string.Join(" ", dutyHints) : (vendor != null ? $"Exchange at {vendor.NpcName} ({vendor.ZoneName})." : null));
    }

    private (RawShopOffer? Offer, VendorLocationInfo? Vendor) PickBestOffer(List<RawShopOffer> offers)
    {
        RawShopOffer? bestOffer = null;
        VendorLocationInfo? bestVendor = null;
        var bestScore = int.MinValue;

        foreach (var offer in offers)
        {
            VendorLocationInfo? loc = null;
            if (shopToNpcs.TryGetValue(offer.SpecialShopId, out var npcs))
            {
                // Prefer NPCs that have a resolved map location and a nearest Aetheryte
                var pickedNpc = npcs
                    .OrderByDescending(n => n.Location != null)
                    .ThenByDescending(n => n.Location?.NearestAetheryteId != null)
                    .FirstOrDefault();
                loc = pickedNpc?.Location;
            }

            var score = 0;
            if (loc != null)
                score += 100;
            if (loc?.NearestAetheryteId != null)
                score += 30;
            if (offer.Costs.Count > 0)
                score += 10;
            // Slightly prefer fewer total cost items (simpler direct purchase)
            score -= offer.Costs.Count;

            if (score > bestScore)
            {
                bestScore = score;
                bestOffer = offer;
                bestVendor = loc;
            }
        }

        return (bestOffer, bestVendor);
    }

    private void BuildIndex()
    {
        var specialShops = dataManager.GetExcelSheet<SpecialShop>();
        var enpcBases = dataManager.GetExcelSheet<ENpcBase>();
        var enpcResidents = dataManager.GetExcelSheet<ENpcResident>();
        var preHandlers = dataManager.GetExcelSheet<PreHandler>();
        var topicSelects = dataManager.GetExcelSheet<TopicSelect>();
        var customTalks = dataManager.GetExcelSheet<CustomTalk>();
        var levels = dataManager.GetExcelSheet<Level>();
        var aetherytes = dataManager.GetExcelSheet<Aetheryte>();
        var recipes = dataManager.GetExcelSheet<Recipe>();
        var craftTypes = dataManager.GetExcelSheet<CraftType>();
        var tomestonesItems = dataManager.GetExcelSheet<TomestonesItem>();

        // 0. Map Tomestones type ID (1=Poetics, 2=Uncapped, 3=Capped) -> active Item RowId
        var tomestoneCurrencyToItem = new Dictionary<uint, uint>();
        if (tomestonesItems != null)
        {
            foreach (var ti in tomestonesItems)
            {
                if (ti.Tomestones.RowId > 0 && ti.Item.RowId > 0)
                    tomestoneCurrencyToItem[ti.Tomestones.RowId] = ti.Item.RowId;
            }
        }

        // 1. Index main Aetherytes by TerritoryId
        var territoryAetheryte = new Dictionary<uint, (uint AetheryteId, string Name)>();
        if (aetherytes != null)
        {
            foreach (var aeth in aetherytes)
            {
                if (!aeth.IsAetheryte || aeth.Territory.RowId == 0)
                    continue;

                var placeName = aeth.PlaceName.ValueNullable?.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(placeName))
                    continue;

                territoryAetheryte.TryAdd(aeth.Territory.RowId, (aeth.RowId, placeName));
            }
        }

        // 2. Index ENpc locations from Level sheet (Type == 8 is EventNpc)
        var npcLocations = new Dictionary<uint, VendorLocationInfo>();
        if (levels != null && enpcResidents != null)
        {
            foreach (var lvl in levels)
            {
                if (lvl.Type != 8 || lvl.Object.RowId == 0 || lvl.Territory.RowId == 0)
                    continue;

                var npcId = lvl.Object.RowId;
                if (npcLocations.ContainsKey(npcId))
                    continue;

                var territory = lvl.Territory.ValueNullable;
                var map = lvl.Map.ValueNullable ?? territory?.Map.ValueNullable;
                if (!territory.HasValue || !map.HasValue)
                    continue;

                var zoneName = territory.Value.PlaceName.ValueNullable?.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(zoneName))
                    continue;

                var npcName = enpcResidents.TryGetRow(npcId, out var res)
                    ? res.Singular.ExtractText()
                    : string.Empty;
                if (string.IsNullOrWhiteSpace(npcName))
                    npcName = $"Vendor #{npcId}";
                else
                    npcName = CapitalizeFirst(npcName);

                var (mapX, mapY) = WorldToMapCoordinates(lvl.X, lvl.Z, map.Value.SizeFactor, map.Value.OffsetX, map.Value.OffsetY);
                territoryAetheryte.TryGetValue(territory.Value.RowId, out var aeth);

                npcLocations[npcId] = new VendorLocationInfo(
                    NpcId: npcId,
                    NpcName: npcName,
                    ZoneName: zoneName,
                    TerritoryId: territory.Value.RowId,
                    MapId: map.Value.RowId,
                    WorldPosition: new Vector3(lvl.X, lvl.Y, lvl.Z),
                    MapX: mapX,
                    MapY: mapY,
                    NearestAetheryteId: aeth.AetheryteId > 0 ? aeth.AetheryteId : null,
                    NearestAetheryteName: string.IsNullOrWhiteSpace(aeth.Name) ? null : aeth.Name);
            }
        }

        // 3. Map SpecialShopId -> ENpcInfo via ENpcBase -> (direct | PreHandler | TopicSelect | CustomTalk)
        var shopNpcMap = new Dictionary<uint, List<RawNpcInfo>>();
        if (enpcBases != null && enpcResidents != null)
        {
            foreach (var npc in enpcBases)
            {
                var foundShopIds = new HashSet<uint>();
                foreach (var dataRef in npc.ENpcData)
                {
                    CollectSpecialShopIds(dataRef.RowId, foundShopIds, specialShops, preHandlers, topicSelects, customTalks, depth: 0);
                }

                if (foundShopIds.Count == 0)
                    continue;

                npcLocations.TryGetValue(npc.RowId, out var loc);
                var name = loc?.NpcName;
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = enpcResidents.TryGetRow(npc.RowId, out var res)
                        ? CapitalizeFirst(res.Singular.ExtractText())
                        : $"Vendor #{npc.RowId}";
                }

                var npcInfo = new RawNpcInfo(npc.RowId, name, loc);
                foreach (var shopId in foundShopIds)
                {
                    if (!shopNpcMap.TryGetValue(shopId, out var list))
                    {
                        list = [];
                        shopNpcMap[shopId] = list;
                    }

                    list.Add(npcInfo);
                }
            }
        }

        // 4. Index SpecialShop offers: ReceiveItem -> Costs
        var offersByItem = new Dictionary<uint, List<RawShopOffer>>();
        if (specialShops != null)
        {
            foreach (var shop in specialShops)
            {
                if (shop.RowId == 0)
                    continue;

                var shopName = shop.Name.ExtractText();
                var reqDuty = shop.RequiredContentFinderCondition.ValueNullable?.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(reqDuty))
                    reqDuty = null;

                foreach (var entry in shop.Item)
                {
                    var costs = new List<RawCost>();
                    foreach (var cost in entry.ItemCosts)
                    {
                        if (cost.ItemCost.RowId == 0 || cost.CurrencyCost == 0)
                            continue;

                        var resolvedCostItemId = ResolveShopCurrencyItemId(shop.UseCurrencyType, cost.ItemCost.RowId, tomestoneCurrencyToItem);
                        costs.Add(new RawCost(resolvedCostItemId, cost.CurrencyCost));
                    }

                    if (costs.Count == 0)
                        continue;

                    foreach (var recv in entry.ReceiveItems)
                    {
                        var recvItemId = recv.Item.RowId;
                        if (recvItemId == 0)
                            continue;

                        if (!offersByItem.TryGetValue(recvItemId, out var list))
                        {
                            list = [];
                            offersByItem[recvItemId] = list;
                        }

                        list.Add(new RawShopOffer(shop.RowId, shopName, reqDuty, costs));
                    }
                }
            }
        }

        // 5. Index craftable items from Recipe sheet
        var craftMap = new Dictionary<uint, string>();
        if (recipes != null)
        {
            foreach (var recipe in recipes)
            {
                var resultId = recipe.ItemResult.RowId;
                if (resultId == 0 || craftMap.ContainsKey(resultId))
                    continue;

                var crafterName = recipe.CraftType.ValueNullable?.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(crafterName) && craftTypes != null && craftTypes.TryGetRow(recipe.CraftType.RowId, out var ctRow))
                    crafterName = ctRow.Name.ExtractText();

                craftMap[resultId] = string.IsNullOrWhiteSpace(crafterName) ? "Crafted" : crafterName;
            }
        }

        shopToNpcs = shopNpcMap;
        itemToOffers = offersByItem;
        itemToCrafter = craftMap;

        log.Information(
            "VisiBiS acquisition index ready: {Items} vendor items, {Shops} shops mapped to NPCs, {Recipes} craftable items.",
            offersByItem.Count,
            shopNpcMap.Count,
            craftMap.Count);
    }

    private static uint ResolveShopCurrencyItemId(
        byte useCurrencyType,
        uint rawItemCostId,
        Dictionary<uint, uint> tomestoneCurrencyToItem)
    {
        // SpecialShop UseCurrencyType == 16 uses Tomestones RowId (1=Poetics, 2=Uncapped, 3=Capped)
        // in ItemCost for tomestone entries instead of the direct Item RowId.
        if (useCurrencyType == 16 && tomestoneCurrencyToItem.TryGetValue(rawItemCostId, out var tomeItemId))
            return tomeItemId;

        return rawItemCostId;
    }

    private static void CollectSpecialShopIds(
        uint dataId,
        HashSet<uint> output,
        ExcelSheet<SpecialShop>? specialShops,
        ExcelSheet<PreHandler>? preHandlers,
        ExcelSheet<TopicSelect>? topicSelects,
        ExcelSheet<CustomTalk>? customTalks,
        int depth)
    {
        if (dataId == 0 || depth > 3)
            return;

        // SpecialShop IDs in FFXIV reside in 0x001B0000 range (1769472..1835007)
        if (specialShops != null && specialShops.HasRow(dataId))
        {
            output.Add(dataId);
            return;
        }

        if (preHandlers != null && preHandlers.TryGetRow(dataId, out var pre) && pre.Target.RowId > 0)
        {
            CollectSpecialShopIds(pre.Target.RowId, output, specialShops, preHandlers, topicSelects, customTalks, depth + 1);
            return;
        }

        if (topicSelects != null && topicSelects.TryGetRow(dataId, out var topic))
        {
            foreach (var shopRef in topic.Shop)
            {
                if (shopRef.RowId > 0)
                    CollectSpecialShopIds(shopRef.RowId, output, specialShops, preHandlers, topicSelects, customTalks, depth + 1);
            }

            return;
        }

        if (customTalks != null && customTalks.TryGetRow(dataId, out var talk))
        {
            if (talk.SpecialLinks.RowId > 0)
                CollectSpecialShopIds(talk.SpecialLinks.RowId, output, specialShops, preHandlers, topicSelects, customTalks, depth + 1);

            foreach (var script in talk.Script)
            {
                if (script.ScriptArg > 0)
                    CollectSpecialShopIds(script.ScriptArg, output, specialShops, preHandlers, topicSelects, customTalks, depth + 1);
            }
        }
    }

    private string GetItemDescription(uint itemId)
    {
        return itemDescriptions.GetOrAdd(itemId, id =>
        {
            var sheet = dataManager.GetExcelSheet<Item>();
            if (sheet != null && sheet.TryGetRow(id, out var row))
                return row.Description.ExtractText().Replace('\n', ' ').Trim();
            return string.Empty;
        });
    }

    private static string? ExtractDutySentence(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var m = DutyFromDescriptionRegex().Match(description);
        if (m.Success)
        {
            var duty = m.Groups["duty"].Value.Trim();
            if (duty.Length is >= 4 and <= 120)
                return $"Drops/earned from {duty}.";
        }

        // Fall back to first sentence if short and informative
        var dot = description.IndexOf('.');
        var first = dot > 0 ? description[..(dot + 1)].Trim() : description.Trim();
        return first.Length <= 140 ? first : first[..137] + "...";
    }

    public static (float MapX, float MapY) WorldToMapCoordinates(
        float worldX,
        float worldZ,
        ushort sizeFactor,
        short offsetX,
        short offsetY)
    {
        var scale = sizeFactor / 100.0f;
        if (scale <= 0f)
            scale = 1.0f;

        var mapX = (41.0f / scale) * (((worldX + offsetX) * scale + 1024.0f) / 2048.0f) + 1.0f;
        var mapY = (41.0f / scale) * (((worldZ + offsetY) * scale + 1024.0f) / 2048.0f) + 1.0f;
        return (MathF.Round(mapX, 1), MathF.Round(mapY, 1));
    }

    private static string CapitalizeFirst(string s)
    {
        if (string.IsNullOrEmpty(s))
            return s;
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}
