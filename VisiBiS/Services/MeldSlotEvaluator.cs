using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Pure slot-by-slot materia meld evaluator that separates Guaranteed slots (1..guaranteedSlotCount)
/// from Overmeld slots (guaranteedSlotCount+1..5) and compares them against currently melded slots.
/// </summary>
public static class MeldSlotEvaluator
{
    public static List<MeldSlotDetail> BuildSlotDetails(
        IReadOnlyList<uint> expectedMateriaIds,
        byte guaranteedSlotCount,
        IReadOnlyList<uint>? actualSlots,
        bool isOwned,
        bool isTracking)
    {
        var details = new List<MeldSlotDetail>(expectedMateriaIds.Count);
        if (expectedMateriaIds.Count == 0)
            return details;

        // Track unmatched actual guaranteed melds so swapped guaranteed slots still count as matched,
        // whereas overmeld slots strictly verify exact positional order.
        var guaranteedPool = new Dictionary<uint, int>();
        if (isOwned && actualSlots != null)
        {
            var gLimit = Math.Min((int)guaranteedSlotCount, actualSlots.Count);
            for (var i = 0; i < gLimit; i++)
            {
                var actualId = actualSlots[i];
                if (actualId == 0)
                    continue;

                if (i >= expectedMateriaIds.Count || expectedMateriaIds[i] != actualId)
                    guaranteedPool[actualId] = guaranteedPool.GetValueOrDefault(actualId) + 1;
            }
        }

        for (var i = 0; i < expectedMateriaIds.Count; i++)
        {
            var expectedId = expectedMateriaIds[i];
            var slotNumber = i + 1;
            var isOvermeld = i >= guaranteedSlotCount;
            var overmeldIndex = isOvermeld ? (i - guaranteedSlotCount + 1) : 0;

            uint? actualId = (isOwned && actualSlots != null && i < actualSlots.Count && actualSlots[i] > 0)
                ? actualSlots[i]
                : null;

            MeldSlotMatchState matchState;
            if (!isTracking)
            {
                matchState = MeldSlotMatchState.Unknown;
            }
            else if (!isOwned)
            {
                matchState = MeldSlotMatchState.MissingItem;
            }
            else if (actualId == expectedId)
            {
                matchState = MeldSlotMatchState.Matched;
            }
            else if (!isOvermeld && guaranteedPool.TryGetValue(expectedId, out var poolCount) && poolCount > 0)
            {
                guaranteedPool[expectedId] = poolCount - 1;
                matchState = MeldSlotMatchState.Matched;
            }
            else if (!actualId.HasValue)
            {
                matchState = MeldSlotMatchState.Empty;
            }
            else
            {
                matchState = MeldSlotMatchState.Mismatch;
            }

            details.Add(new MeldSlotDetail(
                SlotNumber: slotNumber,
                IsOvermeld: isOvermeld,
                OvermeldIndex: overmeldIndex,
                ExpectedMateriaItemId: expectedId,
                ActualMateriaItemId: actualId,
                MatchState: matchState));
        }

        return details;
    }
}
