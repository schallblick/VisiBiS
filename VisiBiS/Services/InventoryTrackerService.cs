using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Strictly read-only, managed inventory tracker powered by Dalamud's IGameInventory service.
/// Tracks Equipped gear, Armoury Chest, Bags, Saddlebag, and Currencies (Tomestones/Scrips),
/// performs slot-by-slot materia meld comparison, and detects current gear per slot for upgrade advice.
/// </summary>
public sealed class InventoryTrackerService : IDisposable
{
    private static readonly GameInventoryType[] ArmoryContainers =
    [
        GameInventoryType.ArmoryMainHand,
        GameInventoryType.ArmoryOffHand,
        GameInventoryType.ArmoryHead,
        GameInventoryType.ArmoryBody,
        GameInventoryType.ArmoryHands,
        GameInventoryType.ArmoryLegs,
        GameInventoryType.ArmoryFeets,
        GameInventoryType.ArmoryEar,
        GameInventoryType.ArmoryNeck,
        GameInventoryType.ArmoryWrist,
        GameInventoryType.ArmoryRings,
    ];

    private static readonly GameInventoryType[] BagContainers =
    [
        GameInventoryType.Inventory1,
        GameInventoryType.Inventory2,
        GameInventoryType.Inventory3,
        GameInventoryType.Inventory4,
    ];

    private static readonly GameInventoryType[] SaddlebagContainers =
    [
        GameInventoryType.SaddleBag1,
        GameInventoryType.SaddleBag2,
        GameInventoryType.PremiumSaddleBag1,
        GameInventoryType.PremiumSaddleBag2,
    ];

    private sealed record OwnedEntry(
        uint BaseItemId,
        ItemOwnershipState Location,
        int Quantity,
        uint[] MeldedSlotItemIds);

    private readonly IGameInventory gameInventory;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly Configuration config;
    private readonly IPluginLog log;

    private volatile Dictionary<uint, List<OwnedEntry>> snapshot = new();
    private volatile Dictionary<GearSlot, uint> equippedBySlot = new();
    private volatile bool dirty = true;
    private long snapshotVersion;
    private DateTimeOffset lastRefreshUtc = DateTimeOffset.MinValue;

    public event Action? SnapshotUpdated;
    public long SnapshotVersion => Interlocked.Read(ref snapshotVersion);

    public InventoryTrackerService(
        IGameInventory gameInventory,
        IClientState clientState,
        IFramework framework,
        Configuration config,
        IPluginLog log)
    {
        this.gameInventory = gameInventory;
        this.clientState = clientState;
        this.framework = framework;
        this.config = config;
        this.log = log;

        this.gameInventory.InventoryChanged += OnInventoryChanged;
        this.clientState.Login += OnLoginOrLogout;
        this.clientState.Logout += OnLogout;
        this.framework.Update += OnFrameworkUpdate;
    }

    public void MarkDirty() => dirty = true;

    public ItemOwnershipResult EvaluateItem(BisItemSlot slot, byte guaranteedSlotCount)
    {
        if (!config.ShowInventoryTracking || !clientState.IsLoggedIn)
        {
            var unknownSlots = MeldSlotEvaluator.BuildSlotDetails(slot.MateriaItemIds, guaranteedSlotCount, actualSlots: null, isOwned: false, isTracking: false);
            return new ItemOwnershipResult(ItemOwnershipState.Unknown, 0, 0, slot.MateriaItemIds.Count, unknownSlots);
        }

        var current = snapshot;
        if (!current.TryGetValue(slot.ItemId, out var entries) || entries.Count == 0)
        {
            var missingSlots = MeldSlotEvaluator.BuildSlotDetails(slot.MateriaItemIds, guaranteedSlotCount, actualSlots: null, isOwned: false, isTracking: true);
            return new ItemOwnershipResult(ItemOwnershipState.Missing, 0, 0, slot.MateriaItemIds.Count, missingSlots);
        }

        var bestState = ItemOwnershipState.Missing;
        var totalCount = 0;
        OwnedEntry? bestEntry = null;
        var bestScore = -1;
        IReadOnlyList<MeldSlotDetail>? bestSlotDetails = null;
        var bestMatchCount = 0;

        foreach (var entry in entries)
        {
            if (entry.Location > bestState)
                bestState = entry.Location;

            totalCount += entry.Quantity;
            var details = MeldSlotEvaluator.BuildSlotDetails(slot.MateriaItemIds, guaranteedSlotCount, entry.MeldedSlotItemIds, isOwned: true, isTracking: true);
            var matched = details.Count(d => d.MatchState == MeldSlotMatchState.Matched);
            var score = matched * 10 + (int)entry.Location;
            if (score > bestScore)
            {
                bestScore = score;
                bestEntry = entry;
                bestSlotDetails = details;
                bestMatchCount = matched;
            }
        }

        return new ItemOwnershipResult(
            State: bestState,
            OwnedCount: totalCount,
            MatchedMateriaCount: bestMatchCount,
            ExpectedMateriaCount: slot.MateriaItemIds.Count,
            SlotDetails: bestSlotDetails ?? MeldSlotEvaluator.BuildSlotDetails(slot.MateriaItemIds, guaranteedSlotCount, bestEntry?.MeldedSlotItemIds, isOwned: true, isTracking: true));
    }

    public int GetItemQuantityOwned(uint itemId)
    {
        if (!config.ShowInventoryTracking || !clientState.IsLoggedIn)
            return 0;

        var current = snapshot;
        if (!current.TryGetValue(itemId, out var entries))
            return 0;

        var total = 0;
        foreach (var e in entries)
            total += e.Quantity;
        return total;
    }

    /// <summary>
    /// Automatically detects your currently equipped gear (if logged in on <paramref name="targetJob"/>)
    /// or your highest-iLvl equippable gear in Equipped/Armoury/Bags for <paramref name="targetJob"/>.
    /// </summary>
    public Dictionary<GearSlot, DetectedSlotGear> DetectCurrentGearForJob(
        JobInfo targetJob,
        GameDataService gameData,
        IPlayerState playerState)
    {
        var result = new Dictionary<GearSlot, DetectedSlotGear>();
        if (!clientState.IsLoggedIn)
            return result;

        var isPlayerOnTargetJob = playerState.IsLoaded &&
                                  JobInfo.FindByClassJobId(playerState.ClassJob.RowId) == targetJob;

        var currentEquipped = equippedBySlot;
        var allOwned = snapshot;

        // First, if the player is currently on this job, use their exact equipped pieces
        if (isPlayerOnTargetJob)
        {
            foreach (var (slot, itemId) in currentEquipped)
            {
                if (itemId == 0)
                    continue;

                var info = gameData.GetItemInfo(itemId);
                result[slot] = new DetectedSlotGear(itemId, info.Name, info.ItemLevel, info.IconId, IsEquipped: true);
            }
        }

        // For any remaining slots (or when viewing an alternate job), find the highest-iLvl equippable piece owned
        uint? usedUniqueRingId = null;
        if (result.TryGetValue(GearSlot.RingLeft, out var eqLeft) && gameData.IsItemUnique(eqLeft.ItemId))
            usedUniqueRingId = eqLeft.ItemId;

        foreach (var slot in GearSlotExtensions.OrderedSlots)
        {
            if (result.ContainsKey(slot))
                continue;

            DetectedSlotGear? best = null;
            foreach (var (itemId, entries) in allOwned)
            {
                if (entries.Count == 0)
                    continue;
                if (slot == GearSlot.RingRight && usedUniqueRingId == itemId)
                    continue;
                if (!gameData.DoesItemFitSlot(itemId, slot))
                    continue;
                if (!gameData.CanJobEquipItem(itemId, targetJob))
                    continue;

                var info = gameData.GetItemInfo(itemId);
                if (best == null || info.ItemLevel > best.ItemLevel)
                {
                    var isEq = entries.Any(e => e.Location == ItemOwnershipState.Equipped);
                    best = new DetectedSlotGear(itemId, info.Name, info.ItemLevel, info.IconId, IsEquipped: isEq);
                }
            }

            if (best != null)
            {
                result[slot] = best;
                if (slot == GearSlot.RingLeft && gameData.IsItemUnique(best.ItemId))
                    usedUniqueRingId = best.ItemId;
            }
        }

        return result;
    }

    public List<UpgradeRecommendation> BuildUpgradeRecommendations(
        BisGearSet set,
        JobInfo job,
        GameDataService gameData,
        AcquisitionService acquisition,
        IPlayerState playerState)
    {
        if (!clientState.IsLoggedIn)
            return [];

        var detected = DetectCurrentGearForJob(job, gameData, playerState);
        var recommendations = new List<UpgradeRecommendation>();

        foreach (var bisSlot in set.Items)
        {
            var bisInfo = gameData.GetItemInfo(bisSlot.ItemId, bisSlot.FallbackName);
            var ownership = EvaluateItem(bisSlot, bisInfo.MateriaSlots);

            // Already own this exact BiS item -> no upgrade needed for this slot
            if (ownership.IsOwned)
                continue;

            detected.TryGetValue(bisSlot.Slot, out var currentGear);
            var acq = acquisition.ResolveAcquisition(bisSlot.ItemId, GetItemQuantityOwned);
            // Only flag true purple Relics (Rarity == 4) / RelicQuest as long-term Relics — NOT Evercold's customizable Raid Gear substats!
            var isRelic = acq.Kind == AcquisitionKind.RelicQuest ||
                          bisInfo.Rarity == 4 ||
                          string.Equals(bisInfo.AcquisitionHint, "Relic", StringComparison.OrdinalIgnoreCase);

            var currentIlvl = currentGear?.ItemLevel;
            var delta = currentIlvl.HasValue ? (int)bisInfo.ItemLevel - (int)currentIlvl.Value : (int)bisInfo.ItemLevel;
            var (score, reason) = UpgradePriorityCalculator.CalculatePriority(
                bisSlot.Slot,
                bisInfo.ItemLevel,
                currentIlvl,
                acq.CanAffordPrimary,
                isRelic);

            recommendations.Add(new UpgradeRecommendation(
                Rank: 0,
                Slot: bisSlot.Slot,
                BisSlot: bisSlot,
                CurrentGear: currentGear,
                BisItemName: bisInfo.Name,
                BisItemLevel: bisInfo.ItemLevel,
                BisItemIconId: bisInfo.IconId,
                ItemLevelDelta: delta,
                ImpactScore: score,
                PriorityReason: reason,
                Acquisition: acq,
                IsLongTermRelic: isRelic));
        }

        return UpgradePriorityCalculator.RankRecommendations(recommendations);
    }

    public List<MateriaSummaryItem> BuildMateriaSummary(BisGearSet set, GameDataService gameData)
    {
        var totalRequired = new Dictionary<uint, int>();
        var guaranteedCounts = new Dictionary<uint, int>();
        var overmeldCounts = new Dictionary<uint, int>();
        var stillNeeded = new Dictionary<uint, int>();

        foreach (var slot in set.Items)
        {
            if (slot.MateriaItemIds.Count == 0)
                continue;

            var itemInfo = gameData.GetItemInfo(slot.ItemId, slot.FallbackName);
            var evaluation = EvaluateItem(slot, itemInfo.MateriaSlots);

            foreach (var detail in evaluation.SlotDetails)
            {
                var matId = detail.ExpectedMateriaItemId;
                totalRequired[matId] = totalRequired.GetValueOrDefault(matId) + 1;

                if (detail.IsOvermeld)
                    overmeldCounts[matId] = overmeldCounts.GetValueOrDefault(matId) + 1;
                else
                    guaranteedCounts[matId] = guaranteedCounts.GetValueOrDefault(matId) + 1;

                if (detail.MatchState != MeldSlotMatchState.Matched)
                    stillNeeded[matId] = stillNeeded.GetValueOrDefault(matId) + 1;
            }
        }

        return totalRequired
            .OrderByDescending(kv => stillNeeded.GetValueOrDefault(kv.Key))
            .ThenByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key)
            .Select(kv => new MateriaSummaryItem
            {
                MateriaItemId = kv.Key,
                TotalRequired = kv.Value,
                GuaranteedSlots = guaranteedCounts.GetValueOrDefault(kv.Key),
                OvermeldSlots = overmeldCounts.GetValueOrDefault(kv.Key),
                StillNeeded = stillNeeded.GetValueOrDefault(kv.Key),
                OwnedInInventory = GetItemQuantityOwned(kv.Key),
            })
            .ToList();
    }

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events) => dirty = true;

    private void OnLoginOrLogout() => dirty = true;

    private void OnLogout(int type, int code)
    {
        snapshot = new Dictionary<uint, List<OwnedEntry>>();
        equippedBySlot = new Dictionary<GearSlot, uint>();
        dirty = false;
        Interlocked.Increment(ref snapshotVersion);
        SnapshotUpdated?.Invoke();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!dirty || !config.ShowInventoryTracking)
            return;

        if (!clientState.IsLoggedIn)
        {
            dirty = false;
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if ((now - lastRefreshUtc).TotalMilliseconds < 250)
            return;

        dirty = false;
        lastRefreshUtc = now;
        RebuildSnapshotOnFrameworkThread();
    }

    private void RebuildSnapshotOnFrameworkThread()
    {
        try
        {
            var next = new Dictionary<uint, List<OwnedEntry>>();
            var nextEquipped = new Dictionary<GearSlot, uint>();

            ScanEquipped(next, nextEquipped);

            foreach (var container in ArmoryContainers)
                ScanContainer(container, ItemOwnershipState.OwnedInArmoury, next);

            foreach (var container in BagContainers)
                ScanContainer(container, ItemOwnershipState.OwnedInBags, next);

            // Include Currency container so Tomestones & Scrips are tracked for upgrade readiness
            ScanContainer(GameInventoryType.Currency, ItemOwnershipState.OwnedInBags, next);

            if (config.IncludeSaddlebagInTracking)
            {
                foreach (var container in SaddlebagContainers)
                    ScanContainer(container, ItemOwnershipState.OwnedInSaddlebag, next);
            }

            snapshot = next;
            equippedBySlot = nextEquipped;
            Interlocked.Increment(ref snapshotVersion);
            SnapshotUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Failed to refresh inventory snapshot");
        }
    }

    private void ScanEquipped(
        Dictionary<uint, List<OwnedEntry>> target,
        Dictionary<GearSlot, uint> equippedMap)
    {
        var items = gameInventory.GetInventoryItems(GameInventoryType.EquippedItems);
        foreach (var item in items)
        {
            if (item.IsEmpty || item.BaseItemId == 0)
                continue;

            var melds = ExtractOrderedMeldedSlotItemIds(item);
            AddOwnedEntry(target, item.BaseItemId, ItemOwnershipState.Equipped, Math.Max(1, item.Quantity), melds);

            if (TryMapEquippedInventorySlot(item.InventorySlot, out var gearSlot))
                equippedMap[gearSlot] = item.BaseItemId;
        }
    }

    private static bool TryMapEquippedInventorySlot(uint invSlot, out GearSlot slot)
    {
        // Standard FFXIV EquippedItems slot indices (5 was legacy Waist, 13 is Soul Crystal)
        switch (invSlot)
        {
            case 0: slot = GearSlot.Weapon; return true;
            case 1: slot = GearSlot.OffHand; return true;
            case 2: slot = GearSlot.Head; return true;
            case 3: slot = GearSlot.Body; return true;
            case 4: slot = GearSlot.Hands; return true;
            case 6: slot = GearSlot.Legs; return true;
            case 7: slot = GearSlot.Feet; return true;
            case 8: slot = GearSlot.Ears; return true;
            case 9: slot = GearSlot.Neck; return true;
            case 10: slot = GearSlot.Wrists; return true;
            case 11: slot = GearSlot.RingRight; return true;
            case 12: slot = GearSlot.RingLeft; return true;
            default: slot = default; return false;
        }
    }

    private void ScanContainer(
        GameInventoryType containerType,
        ItemOwnershipState location,
        Dictionary<uint, List<OwnedEntry>> target)
    {
        var items = gameInventory.GetInventoryItems(containerType);
        foreach (var item in items)
        {
            if (item.IsEmpty || item.BaseItemId == 0)
                continue;

            var melds = ExtractOrderedMeldedSlotItemIds(item);
            AddOwnedEntry(target, item.BaseItemId, location, Math.Max(1, item.Quantity), melds);
        }
    }

    private static void AddOwnedEntry(
        Dictionary<uint, List<OwnedEntry>> target,
        uint itemId,
        ItemOwnershipState location,
        int quantity,
        uint[] melds)
    {
        var entry = new OwnedEntry(itemId, location, quantity, melds);
        if (!target.TryGetValue(itemId, out var list))
        {
            list = [];
            target[itemId] = list;
        }

        list.Add(entry);
    }

    private static uint[] ExtractOrderedMeldedSlotItemIds(GameInventoryItem item)
    {
        var entries = item.MateriaEntries;
        if (entries == null || entries.Count == 0)
            return [];

        var slots = new uint[entries.Count];
        var anyNonZero = false;
        for (var i = 0; i < entries.Count; i++)
        {
            var m = entries[i];
            var matRow = m.Type.ValueNullable;
            if (!matRow.HasValue)
                continue;

            var gradeIdx = (int)m.Grade.RowId;
            if (gradeIdx >= 0 && gradeIdx < matRow.Value.Item.Count)
            {
                var matItemId = matRow.Value.Item[gradeIdx].RowId;
                if (matItemId > 0)
                {
                    slots[i] = matItemId;
                    anyNonZero = true;
                }
            }
        }

        return anyNonZero ? slots : [];
    }

    public void Dispose()
    {
        gameInventory.InventoryChanged -= OnInventoryChanged;
        clientState.Login -= OnLoginOrLogout;
        clientState.Logout -= OnLogout;
        framework.Update -= OnFrameworkUpdate;
    }
}
