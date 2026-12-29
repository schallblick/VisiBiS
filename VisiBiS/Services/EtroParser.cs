using System.Text.Json;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Parses Etro (etro.gg/api/gearsets/{id}/) gearset JSON responses.
/// </summary>
public static class EtroParser
{
    private static readonly (string JsonKey, GearSlot Slot, string? RingSuffix)[] SlotMappings =
    [
        ("weapon", GearSlot.Weapon, null),
        ("offHand", GearSlot.OffHand, null),
        ("head", GearSlot.Head, null),
        ("body", GearSlot.Body, null),
        ("hands", GearSlot.Hands, null),
        ("legs", GearSlot.Legs, null),
        ("feet", GearSlot.Feet, null),
        ("ears", GearSlot.Ears, null),
        ("neck", GearSlot.Neck, null),
        ("wrists", GearSlot.Wrists, null),
        ("fingerL", GearSlot.RingLeft, "L"),
        ("fingerR", GearSlot.RingRight, "R"),
    ];

    public static BisSheet ParseGearsetJson(
        string json,
        string? sourceUrl,
        string? resolvedFoodName = null,
        uint? resolvedFoodItemId = null,
        bool fromCache = false)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var name = GetString(root, "name") ?? "Etro Gearset";
        var job = GetString(root, "jobAbbrev");
        var level = GetInt(root, "level") ?? 100;
        var patch = GetString(root, "patch");
        var notes = GetString(root, "notes");

        var materiaLookup = ParseMateriaMap(root);
        var items = new List<BisItemSlot>();

        foreach (var (jsonKey, slot, ringSuffix) in SlotMappings)
        {
            var itemId = GetUInt(root, jsonKey);
            if (!itemId.HasValue || itemId.Value == 0)
                continue;

            var materiaIds = ResolveSlotMateria(materiaLookup, itemId.Value, ringSuffix);
            items.Add(new BisItemSlot
            {
                Slot = slot,
                ItemId = itemId.Value,
                MateriaItemIds = materiaIds,
            });
        }

        // Check custom relics map if weapon/offHand was a custom relic entry
        if (root.TryGetProperty("relics", out var relicsEl) && relicsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var relicProp in relicsEl.EnumerateObject())
            {
                if (!GearSlotExtensions.TryParseXivGearSlot(relicProp.Name, out var relicSlot))
                    continue;

                if (items.Any(i => i.Slot == relicSlot) || relicProp.Value.ValueKind != JsonValueKind.Object)
                    continue;

                var relicItemId = GetUInt(relicProp.Value, "baseItem") ?? GetUInt(relicProp.Value, "id");
                var relicName = GetString(relicProp.Value, "name");
                if (relicItemId.HasValue && relicItemId.Value > 0)
                {
                    items.Add(new BisItemSlot
                    {
                        Slot = relicSlot,
                        ItemId = relicItemId.Value,
                        FallbackName = relicName,
                    });
                }
            }
        }

        items.Sort((a, b) => a.Slot.CompareTo(b.Slot));

        var descParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(patch))
            descParts.Add($"Patch {patch}");
        if (!string.IsNullOrWhiteSpace(notes))
            descParts.Add(notes.Trim());

        var gearSet = new BisGearSet
        {
            Name = name,
            Description = descParts.Count > 0 ? string.Join(" — ", descParts) : null,
            FoodItemId = resolvedFoodItemId,
            FoodFallbackName = resolvedFoodName,
            Items = items,
            Stats = ParseTotalParams(root),
        };

        return new BisSheet
        {
            Title = name,
            JobAbbreviation = string.IsNullOrWhiteSpace(job) ? null : job.ToUpperInvariant(),
            Level = level,
            Description = gearSet.Description,
            SourceUrl = sourceUrl,
            FetchedAtUtc = DateTimeOffset.UtcNow,
            FromCache = fromCache,
            Sets = [gearSet],
        };
    }

    public static uint? ExtractEtroFoodApiId(string gearsetJson)
    {
        using var doc = JsonDocument.Parse(gearsetJson);
        return GetUInt(doc.RootElement, "food");
    }

    public static (uint? GameItemId, string? Name) ParseEtroFoodJson(string foodJson)
    {
        using var doc = JsonDocument.Parse(foodJson);
        var root = doc.RootElement;
        var name = GetString(root, "name");
        var itemId = GetUInt(root, "itemId") ?? GetUInt(root, "gameId");
        return (itemId, name);
    }

    private static Dictionary<string, List<uint>> ParseMateriaMap(JsonElement root)
    {
        var map = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("materia", out var matRoot) || matRoot.ValueKind != JsonValueKind.Object)
            return map;

        foreach (var itemEntry in matRoot.EnumerateObject())
        {
            var ids = new List<uint>();
            if (itemEntry.Value.ValueKind == JsonValueKind.Object)
            {
                var ordered = itemEntry.Value.EnumerateObject()
                    .OrderBy(p => int.TryParse(p.Name, out var idx) ? idx : int.MaxValue);

                foreach (var slotProp in ordered)
                {
                    if (slotProp.Value.ValueKind == JsonValueKind.Number &&
                        slotProp.Value.TryGetUInt32(out var mid) &&
                        mid > 0)
                    {
                        ids.Add(mid);
                    }
                }
            }
            else if (itemEntry.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var arrEl in itemEntry.Value.EnumerateArray())
                {
                    if (arrEl.ValueKind == JsonValueKind.Number && arrEl.TryGetUInt32(out var mid) && mid > 0)
                        ids.Add(mid);
                }
            }

            if (ids.Count > 0)
                map[itemEntry.Name] = ids;
        }

        return map;
    }

    private static List<uint> ResolveSlotMateria(
        Dictionary<string, List<uint>> map,
        uint itemId,
        string? ringSuffix)
    {
        if (!string.IsNullOrEmpty(ringSuffix))
        {
            var suffixedKey = $"{itemId}{ringSuffix}";
            if (map.TryGetValue(suffixedKey, out var ringList))
                return [.. ringList];
        }

        if (map.TryGetValue(itemId.ToString(), out var list))
            return [.. list];

        return [];
    }

    private static BisStatsSummary? ParseTotalParams(JsonElement root)
    {
        if (!root.TryGetProperty("totalParams", out var paramsEl) || paramsEl.ValueKind != JsonValueKind.Array)
            return null;

        int? crit = null, dhit = null, det = null, sks = null, sps = null, ten = null, pie = null, hp = null;
        double? avgIlvl = null;

        foreach (var entry in paramsEl.EnumerateArray())
        {
            var name = GetString(entry, "name");
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var numVal = GetDouble(entry, "value");
            if (!numVal.HasValue)
                continue;

            switch (name.Trim().ToUpperInvariant())
            {
                case "CRT":
                case "CRITICAL HIT":
                    crit = (int)Math.Round(numVal.Value);
                    break;
                case "DH":
                case "DIRECT HIT":
                case "DIRECT HIT RATE":
                    if (GetString(entry, "units") != "%")
                        dhit = (int)Math.Round(numVal.Value);
                    break;
                case "DET":
                case "DETERMINATION":
                    det = (int)Math.Round(numVal.Value);
                    break;
                case "SKS":
                case "SKILL SPEED":
                    sks = (int)Math.Round(numVal.Value);
                    break;
                case "SPS":
                case "SPELL SPEED":
                    sps = (int)Math.Round(numVal.Value);
                    break;
                case "TEN":
                case "TENACITY":
                    ten = (int)Math.Round(numVal.Value);
                    break;
                case "PIE":
                case "PIETY":
                    pie = (int)Math.Round(numVal.Value);
                    break;
                case "HP":
                    hp = (int)Math.Round(numVal.Value);
                    break;
                case "AVERAGE ITEM LEVEL":
                    avgIlvl = numVal.Value;
                    break;
            }
        }

        if (crit == null && dhit == null && det == null && avgIlvl == null && hp == null)
            return null;

        return new BisStatsSummary
        {
            AverageItemLevel = avgIlvl,
            Crit = crit,
            DirectHit = dhit,
            Determination = det,
            SkillSpeed = sks,
            SpellSpeed = sps,
            Tenacity = ten,
            Piety = pie,
            Hp = hp,
        };
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? GetInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static uint? GetUInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out var n) ? n : null;

    private static double? GetDouble(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) ? n : null;
}
