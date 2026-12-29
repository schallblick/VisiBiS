using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Pure FFXIV gear upgrade priority calculator.
/// Ranks missing BiS slots by real FFXIV stat-budget impact (Weapon > Body/Legs > Head/Hands/Feet > Accessories)
/// multiplied by item level gain, plus substat and immediate affordability tie-breakers.
/// </summary>
public static class UpgradePriorityCalculator
{
    public static double GetSlotWeight(GearSlot slot) => slot switch
    {
        GearSlot.Weapon => 2.60,
        GearSlot.Body => 1.00,
        GearSlot.Legs => 1.00,
        GearSlot.Head => 0.64,
        GearSlot.Hands => 0.64,
        GearSlot.Feet => 0.64,
        GearSlot.OffHand => 0.52,
        GearSlot.Ears => 0.48,
        GearSlot.Neck => 0.48,
        GearSlot.Wrists => 0.48,
        GearSlot.RingLeft => 0.48,
        GearSlot.RingRight => 0.48,
        _ => 0.50,
    };

    public static string GetSlotTierLabel(GearSlot slot) => slot switch
    {
        GearSlot.Weapon => "Weapon Damage + Main Stat",
        GearSlot.Body or GearSlot.Legs => "Major Left-Side",
        GearSlot.Head or GearSlot.Hands or GearSlot.Feet => "Minor Left-Side",
        GearSlot.OffHand => "Off-Hand / Shield",
        _ => "Accessory",
    };

    public static (double Score, string Reason) CalculatePriority(
        GearSlot slot,
        uint bisItemLevel,
        uint? currentItemLevel,
        bool canAffordNow,
        bool isLongTermRelic = false)
    {
        var weight = GetSlotWeight(slot);
        var tierLabel = GetSlotTierLabel(slot);

        int delta;
        double baseScore;
        string reason;

        if (!currentItemLevel.HasValue || currentItemLevel.Value == 0)
        {
            delta = (int)bisItemLevel;
            baseScore = weight * (Math.Max(10, delta) + 6.0);
            reason = isLongTermRelic
                ? $"Long-Term Relic BiS (Final Step) · {tierLabel}"
                : $"Empty slot · {tierLabel}";
        }
        else
        {
            delta = (int)bisItemLevel - (int)currentItemLevel.Value;
            if (delta > 0)
            {
                baseScore = weight * (delta + 4.0);
                reason = isLongTermRelic
                    ? $"+{delta} iLvl · Long-Term Relic BiS (Final Step)"
                    : $"+{delta} iLvl · {tierLabel}";
            }
            else if (delta == 0)
            {
                baseScore = weight * 3.0;
                reason = isLongTermRelic
                    ? "Long-Term Relic BiS (Final Step · BiS Substats)"
                    : $"Same iLvl · BiS Substats ({tierLabel})";
            }
            else
            {
                // Rare case (e.g. synced Ultimate BiS with lower iLvl piece than current endgame gear)
                baseScore = weight * 2.0;
                reason = isLongTermRelic
                    ? "Long-Term Relic BiS (Synced)"
                    : $"Synced / Substat BiS ({tierLabel})";
            }
        }

        if (canAffordNow && !isLongTermRelic)
        {
            baseScore += 1.5;
            reason += " · Ready to Buy!";
        }

        return (baseScore, reason);
    }

    public static List<UpgradeRecommendation> RankRecommendations(IEnumerable<UpgradeRecommendation> items)
    {
        // Prioritize faster, non-relic gear upgrades first so newly endgame players get immediate
        // actionable gains while chipping away at long multi-step Relic weapon/shield grinds.
        var ordered = items
            .OrderBy(r => r.IsLongTermRelic ? 1 : 0)
            .ThenByDescending(r => r.ImpactScore)
            .ThenByDescending(r => r.ItemLevelDelta)
            .ThenBy(r => r.Slot)
            .ToList();

        var ranked = new List<UpgradeRecommendation>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            ranked.Add(ordered[i] with { Rank = i + 1 });
        }

        return ranked;
    }
}
