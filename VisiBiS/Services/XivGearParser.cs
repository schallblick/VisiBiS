using System.Globalization;
using System.Text.Json;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Parses XIVGear static BiS index trees, static BiS sheet JSON, shortlink JSON, and fulldata JSON.
/// </summary>
public static class XivGearParser
{
    public static List<BisCatalogEntry> ParseStaticIndex(string indexJson)
    {
        var entries = new List<BisCatalogEntry>();
        using var doc = JsonDocument.Parse(indexJson);
        if (!doc.RootElement.TryGetProperty("children", out var rootChildren) ||
            rootChildren.ValueKind != JsonValueKind.Array)
        {
            return entries;
        }

        foreach (var jobNode in rootChildren.EnumerateArray())
        {
            var jobSlug = GetString(jobNode, "fileName");
            var job = JobInfo.FindByAbbreviation(jobSlug);
            if (job == null)
                continue;

            WalkIndexNode(jobNode, job, [], entries);
        }

        return entries;
    }

    private static void WalkIndexNode(
        JsonElement node,
        JobInfo job,
        List<string> relativeSegments,
        List<BisCatalogEntry> output)
    {
        if (!node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
            return;

        foreach (var child in children.EnumerateArray())
        {
            var type = GetString(child, "type");
            var fileName = GetString(child, "fileName");
            if (string.IsNullOrWhiteSpace(fileName) || fileName.StartsWith('_'))
                continue;

            if (string.Equals(type, "dir", StringComparison.OrdinalIgnoreCase))
            {
                var nextSegments = new List<string>(relativeSegments) { fileName };
                WalkIndexNode(child, job, nextSegments, output);
            }
            else if (string.Equals(type, "file", StringComparison.OrdinalIgnoreCase) &&
                     fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var stem = fileName[..^5];
                var pathParts = new List<string> { job.XivGearSlug };
                pathParts.AddRange(relativeSegments);
                pathParts.Add(stem);
                var bisPath = string.Join('/', pathParts);

                var contentName = GetString(child, "contentName");
                var contentDesc = GetString(child, "contentDescription");
                var tierCategory = ClassifyStaticPath(relativeSegments, stem);
                var displayTitle = !string.IsNullOrWhiteSpace(contentName)
                    ? contentName
                    : FormatPathTitle(relativeSegments, stem);

                var link = new BisLinkReference(
                    BisLinkProvider.XivGearStaticPath,
                    bisPath,
                    null,
                    $"https://xivgear.app/?page=bis|{bisPath.Replace('/', '|')}");

                output.Add(new BisCatalogEntry
                {
                    Id = $"xivgear:{bisPath.ToLowerInvariant()}",
                    JobAbbreviation = job.Abbreviation,
                    TierCategory = tierCategory,
                    Title = displayTitle,
                    Description = string.IsNullOrWhiteSpace(contentDesc) ? null : contentDesc.Trim(),
                    Source = BisSourceKind.XivGearStatic,
                    Link = link,
                    SourcePageUrl = link.OriginalUrl,
                });
            }
        }
    }

    public static BisSheet ParseSheetJson(string json, string? sourceUrl, int? onlySetIndex = null, bool fromCache = false)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Some API wrappers return { "type": "TopLevelExport", "data": { ... } }
        if (root.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object)
            root = dataEl;

        var sheetName = GetString(root, "name") ?? "XIVGear BiS Sheet";
        var job = GetString(root, "job");
        var level = GetInt(root, "level") ?? 100;
        var description = GetString(root, "description");
        var sets = new List<BisGearSet>();

        if (root.TryGetProperty("sets", out var setsEl) && setsEl.ValueKind == JsonValueKind.Array)
        {
            var allSets = setsEl.EnumerateArray().ToList();
            if (onlySetIndex.HasValue && onlySetIndex.Value >= 0 && onlySetIndex.Value < allSets.Count)
            {
                var target = ParseSingleSet(allSets[onlySetIndex.Value]);
                if (target != null)
                    sets.Add(target);
            }
            else
            {
                foreach (var setEl in allSets)
                {
                    if (GetBool(setEl, "isSeparator"))
                        continue;

                    var parsed = ParseSingleSet(setEl);
                    if (parsed != null)
                        sets.Add(parsed);
                }
            }
        }
        else if (root.TryGetProperty("items", out _) || root.TryGetProperty("gear", out _))
        {
            // Single-set export returned by shortlinks
            var single = ParseSingleSet(root);
            if (single != null)
                sets.Add(single);
        }

        return new BisSheet
        {
            Title = sheetName,
            JobAbbreviation = string.IsNullOrWhiteSpace(job) ? null : job.ToUpperInvariant(),
            Level = level,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            SourceUrl = sourceUrl,
            FetchedAtUtc = DateTimeOffset.UtcNow,
            FromCache = fromCache,
            Sets = sets,
        };
    }

    private static BisGearSet? ParseSingleSet(JsonElement setEl)
    {
        if (setEl.ValueKind != JsonValueKind.Object)
            return null;

        var name = GetString(setEl, "name") ?? "BiS Set";
        var desc = GetString(setEl, "description");
        var foodId = ParseFoodId(setEl);
        var items = new List<BisItemSlot>();

        if (TryGetObject(setEl, "items", out var itemsObj) || TryGetObject(setEl, "gear", out itemsObj))
        {
            foreach (var prop in itemsObj.EnumerateObject())
            {
                if (!GearSlotExtensions.TryParseXivGearSlot(prop.Name, out var slot))
                    continue;

                if (prop.Value.ValueKind != JsonValueKind.Object)
                    continue;

                var itemId = GetUInt(prop.Value, "id");
                if (!itemId.HasValue || itemId.Value == 0)
                    continue;

                var materiaIds = ParseMateriaList(prop.Value);
                var relicStats = ParseRelicStats(prop.Value);

                items.Add(new BisItemSlot
                {
                    Slot = slot,
                    ItemId = itemId.Value,
                    MateriaItemIds = materiaIds,
                    RelicStats = relicStats,
                });
            }
        }

        if (items.Count == 0)
            return null;

        items.Sort((a, b) => a.Slot.CompareTo(b.Slot));

        return new BisGearSet
        {
            Name = name,
            Description = string.IsNullOrWhiteSpace(desc) ? null : desc.Trim(),
            FoodItemId = foodId,
            CombatMode = DetectCombatMode(name, desc),
            Items = items,
            Stats = ParseComputedStats(setEl),
        };
    }

    public static CombatModeKind DetectCombatMode(string? name, string? description = null)
    {
        var combined = $"{name} {description}";
        var hasEvolved = combined.Contains("evolved", StringComparison.OrdinalIgnoreCase);
        var hasReborn = combined.Contains("reborn", StringComparison.OrdinalIgnoreCase);
        if (hasEvolved && !hasReborn)
            return CombatModeKind.Evolved;
        if (hasReborn && !hasEvolved)
            return CombatModeKind.Reborn;
        return CombatModeKind.Unspecified;
    }

    private static uint? ParseFoodId(JsonElement setEl)
    {
        if (!setEl.TryGetProperty("food", out var foodEl))
            return null;

        if (foodEl.ValueKind == JsonValueKind.Number && foodEl.TryGetUInt32(out var id) && id > 0)
            return id;

        if (foodEl.ValueKind == JsonValueKind.Object)
        {
            var nested = GetUInt(foodEl, "id");
            if (nested.HasValue && nested.Value > 0)
                return nested.Value;
        }

        return null;
    }

    private static List<uint> ParseMateriaList(JsonElement itemEl)
    {
        var result = new List<uint>();
        if (!itemEl.TryGetProperty("materia", out var matEl) || matEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var entry in matEl.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Number && entry.TryGetUInt32(out var directId) && directId > 0)
            {
                result.Add(directId);
            }
            else if (entry.ValueKind == JsonValueKind.Object)
            {
                var id = GetInt(entry, "id");
                if (id.HasValue && id.Value > 0)
                    result.Add((uint)id.Value);
            }
        }

        return result;
    }

    private static Dictionary<string, int> ParseRelicStats(JsonElement itemEl)
    {
        var stats = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Support both current XIVGear "relicStats" and potential Evercold 8.0 customizable raid gear fields
        if (!TryGetObject(itemEl, "relicStats", out var customEl) &&
            !TryGetObject(itemEl, "customStats", out customEl) &&
            !TryGetObject(itemEl, "editedStats", out customEl))
        {
            return stats;
        }

        foreach (var prop in customEl.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var val) && val > 0)
                stats[prop.Name] = val;
        }

        return stats;
    }

    private static BisStatsSummary? ParseComputedStats(JsonElement setEl)
    {
        if (!TryGetObject(setEl, "computedStats", out var cs))
            return null;

        var sks = GetInt(cs, "skillspeed");
        var sps = GetInt(cs, "spellspeed");
        var haste = GetInt(cs, "gearHaste") ?? 0;
        int? baseSubStat = null;

        double? gcd = GetDouble(cs, "gcdPhys") ?? GetDouble(cs, "gcdMag");
        var gcdPhys = GetDouble(cs, "gcdPhys");
        var gcdMag = GetDouble(cs, "gcdMag");
        if (gcdPhys.HasValue && gcdMag.HasValue)
            gcd = Math.Min(gcdPhys.Value, gcdMag.Value);

        if (TryGetObject(cs, "levelStats", out var levelStats))
        {
            baseSubStat = GetInt(levelStats, "baseSubStat");
            var levelDiv = GetInt(levelStats, "levelDiv");
            var higherSpeed = Math.Max(sks ?? 0, sps ?? 0);
            if (!gcd.HasValue && baseSubStat.HasValue && levelDiv.HasValue && levelDiv.Value > 0 && higherSpeed >= baseSubStat.Value)
            {
                gcd = ComputeBaseGcd(higherSpeed, baseSubStat.Value, levelDiv.Value, haste);
            }
        }

        return new BisStatsSummary
        {
            Gcd = gcd,
            AverageItemLevel = GetDouble(cs, "ilvl"),
            BaseSubStat = baseSubStat,
            Crit = GetInt(cs, "crit"),
            DirectHit = GetInt(cs, "dhit"),
            Determination = GetInt(cs, "determination"),
            SkillSpeed = sks,
            SpellSpeed = sps,
            Tenacity = GetInt(cs, "tenacity"),
            Piety = GetInt(cs, "piety"),
            Hp = GetInt(cs, "hp"),
        };
    }

    private static double ComputeBaseGcd(int speedStat, int baseSubStat, int levelDiv, int hastePercent)
    {
        var speedMod = Math.Floor(130.0 * (speedStat - baseSubStat) / levelDiv);
        var gcdMs = Math.Floor((1000.0 - speedMod) * 2500.0 / 1000.0);
        var hasteAdjusted = Math.Floor(gcdMs * (100.0 - hastePercent) / 100.0);
        return Math.Floor(hasteAdjusted / 10.0) / 100.0;
    }

    public static string ClassifyStaticPath(IReadOnlyList<string> folders, string stem)
    {
        var firstFolder = folders.Count > 0 ? folders[0].ToLowerInvariant() : string.Empty;
        var lowerStem = stem.ToLowerInvariant();

        if (firstFolder == "archive" || lowerStem.Contains("archive"))
            return "Archive";
        if (firstFolder == "ultimate" || lowerStem is "fru" or "top" or "dsr" or "tea" or "uwu" or "ucob" or "dmu")
            return "Ultimate";
        if (firstFolder == "criterion")
            return "Criterion";
        if (lowerStem.Contains("prog") || lowerStem.Contains("week1") || lowerStem.Contains("week-1"))
            return "Progression";
        if (firstFolder == "baseline" || lowerStem.Contains("baseline") || lowerStem.Contains("crafted"))
            return "Baseline / Crafted";
        if (lowerStem.Contains("current") || lowerStem == "bis")
            return "Current Savage";

        return "Other Tiers";
    }

    private static string FormatPathTitle(IReadOnlyList<string> folders, string stem)
    {
        var parts = folders.Concat([stem]).Select(s => s.ToUpperInvariant() switch
        {
            "FRU" => "FRU (Futures Rewritten)",
            "TOP" => "TOP (Omega Protocol)",
            "DSR" => "DSR (Dragonsong's Reprise)",
            "TEA" => "TEA (Epic of Alexander)",
            "UWU" => "UWU (Weapon's Refrain)",
            "UCOB" => "UCoB (Unending Coil)",
            "DMU" => "DMU Ultimate",
            "CURRENT" => "Current Tier BiS",
            "PROG" => "Progression BiS",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Replace('-', ' ').Replace('_', ' ')),
        });

        return string.Join(" — ", parts);
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement obj)
    {
        if (parent.TryGetProperty(name, out obj) && obj.ValueKind == JsonValueKind.Object)
            return true;

        obj = default;
        return false;
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool GetBool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False && v.GetBoolean();

    private static int? GetInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static uint? GetUInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out var n) ? n : null;

    private static double? GetDouble(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) ? n : null;
}
