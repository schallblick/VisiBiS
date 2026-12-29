using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using VisiBiS.Models;

namespace VisiBiS.Services;

public sealed record ResolvedItemInfo(
    uint ItemId,
    string Name,
    uint ItemLevel,
    uint IconId,
    bool CanBeHq,
    byte MateriaSlots,
    bool AllowsOvermeld,
    byte Rarity,
    string AcquisitionHint,
    IReadOnlyList<(string StatName, int Value)> SubStats);

public sealed record ResolvedMateriaInfo(
    uint ItemId,
    string FullName,
    string CompactName,
    string StatShortName,
    int StatValue,
    uint IconId,
    Vector4 Color);

/// <summary>
/// Thread-safe, read-only Lumina Excel lookup service for FFXIV items, materia, food, stats,
/// and dynamic combat job discovery (auto-supports Evercold 8.0 Bastion/Zephyr and future jobs).
/// </summary>
public sealed class GameDataService
{
    private readonly ExcelSheet<Item>? itemSheet;
    private readonly Dictionary<uint, ResolvedMateriaInfo> materiaIndex = new();
    private readonly ConcurrentDictionary<uint, ResolvedItemInfo> itemCache = new();
    private readonly ConcurrentDictionary<(uint CategoryRowId, string JobAbbrev), bool> equipCategoryCache = new();
    private readonly Dictionary<string, PropertyInfo> classJobCategoryProps;

    public GameDataService(IDataManager dataManager, IPluginLog log)
    {
        itemSheet = dataManager.GetExcelSheet<Item>();
        classJobCategoryProps = typeof(ClassJobCategory)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(bool) && p.Name.Length is >= 2 and <= 4 && p.Name.All(char.IsUpper))
            .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        DiscoverCombatJobsFromLumina(dataManager, log);
        BuildMateriaIndex(dataManager, log);
    }

    public ResolvedItemInfo GetItemInfo(uint itemId, string? fallbackName = null)
    {
        if (itemCache.TryGetValue(itemId, out var cached))
            return cached;

        if (itemSheet != null && itemSheet.TryGetRow(itemId, out var row))
        {
            var name = row.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name))
                name = fallbackName ?? $"Item #{itemId}";

            var subStats = new List<(string StatName, int Value)>();
            for (var i = 0; i < row.BaseParam.Count; i++)
            {
                var param = row.BaseParam[i].ValueNullable;
                var val = row.BaseParamValue[i];
                if (param.HasValue && val > 0)
                {
                    var statName = AbbreviateStat(param.Value.Name.ExtractText());
                    subStats.Add((statName, val));
                }
            }

            var resolved = new ResolvedItemInfo(
                ItemId: itemId,
                Name: name,
                ItemLevel: row.LevelItem.RowId,
                IconId: row.Icon,
                CanBeHq: row.CanBeHq,
                MateriaSlots: row.MateriaSlotCount,
                AllowsOvermeld: row.IsAdvancedMeldingPermitted,
                Rarity: row.Rarity,
                AcquisitionHint: InferAcquisitionHint(name, row),
                SubStats: subStats);

            return itemCache.GetOrAdd(itemId, resolved);
        }

        return new ResolvedItemInfo(
            ItemId: itemId,
            Name: fallbackName ?? $"Item #{itemId}",
            ItemLevel: 0,
            IconId: 0,
            CanBeHq: false,
            MateriaSlots: 0,
            AllowsOvermeld: false,
            Rarity: 0,
            AcquisitionHint: string.Empty,
            SubStats: []);
    }

    public ResolvedMateriaInfo GetMateriaInfo(uint materiaItemId)
    {
        if (materiaIndex.TryGetValue(materiaItemId, out var found))
            return found;

        var item = GetItemInfo(materiaItemId);
        return new ResolvedMateriaInfo(
            ItemId: materiaItemId,
            FullName: item.Name,
            CompactName: item.Name,
            StatShortName: "Mat",
            StatValue: 0,
            IconId: item.IconId,
            Color: new Vector4(0.82f, 0.82f, 0.82f, 1.0f));
    }

    /// <summary>
    /// Dynamically checks Lumina's ClassJobCategory for any job abbreviation — automatically supports
    /// future expansion jobs (such as Evercold 8.0's Bastion &amp; Zephyr) without hardcoded switch tables.
    /// </summary>
    public bool CanJobEquipItem(uint itemId, JobInfo job)
    {
        if (itemSheet == null || !itemSheet.TryGetRow(itemId, out var row))
            return false;

        var catId = row.ClassJobCategory.RowId;
        if (catId == 0)
            return false;

        var abbrev = job.Abbreviation.ToUpperInvariant();
        return equipCategoryCache.GetOrAdd((catId, abbrev), key =>
        {
            var cat = row.ClassJobCategory.ValueNullable;
            if (!cat.HasValue)
                return false;

            if (classJobCategoryProps.TryGetValue(key.JobAbbrev, out var prop))
                return prop.GetValue(cat.Value) is true;

            // Graceful fallback if Lumina column naming differs: check Category display name ("All Classes" or contains abbrev)
            var catName = cat.Value.Name.ExtractText();
            return catName.Contains(key.JobAbbrev, StringComparison.OrdinalIgnoreCase);
        });
    }

    public bool DoesItemFitSlot(uint itemId, GearSlot slot)
    {
        if (itemSheet == null || !itemSheet.TryGetRow(itemId, out var row))
            return false;

        var esc = row.EquipSlotCategory.ValueNullable;
        if (!esc.HasValue)
            return false;

        var e = esc.Value;
        return slot switch
        {
            GearSlot.Weapon => e.MainHand == 1,
            GearSlot.OffHand => e.OffHand == 1,
            GearSlot.Head => e.Head == 1,
            GearSlot.Body => e.Body == 1,
            GearSlot.Hands => e.Gloves == 1,
            GearSlot.Legs => e.Legs == 1,
            GearSlot.Feet => e.Feet == 1,
            GearSlot.Ears => e.Ears == 1,
            GearSlot.Neck => e.Neck == 1,
            GearSlot.Wrists => e.Wrists == 1,
            GearSlot.RingLeft => e.FingerL == 1,
            GearSlot.RingRight => e.FingerR == 1,
            _ => false,
        };
    }

    public bool IsItemUnique(uint itemId) =>
        itemSheet != null && itemSheet.TryGetRow(itemId, out var row) && row.IsUnique;

    private static void DiscoverCombatJobsFromLumina(IDataManager dataManager, IPluginLog log)
    {
        try
        {
            var classJobs = dataManager.GetExcelSheet<ClassJob>();
            if (classJobs == null)
                return;

            var discovered = new List<JobInfo>();
            var baseClassAliases = new Dictionary<uint, uint>();

            foreach (var cj in classJobs)
            {
                if (cj.RowId == 0 || cj.IsLimitedJob)
                    continue;

                // Combat jobs have Role in 1..4 (1=Tank, 2=Melee, 3=Ranged/Caster, 4=Healer) and a soul crystal or JobIndex > 0
                if (cj.Role is < 1 or > 4)
                    continue;

                var isSoulCrystalJob = cj.ItemSoulCrystal.RowId > 0 || cj.JobIndex > 0;
                if (!isSoulCrystalJob)
                    continue;

                var abbrev = cj.Abbreviation.ExtractText().Trim().ToUpperInvariant();
                var englishName = cj.NameEnglish.ExtractText().Trim();
                if (string.IsNullOrWhiteSpace(englishName))
                    englishName = cj.Name.ExtractText().Trim();

                if (string.IsNullOrWhiteSpace(abbrev) || string.IsNullOrWhiteSpace(englishName))
                    continue;

                var role = MapLuminaRole(cj.Role, cj.PrimaryStat);
                var displayName = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(englishName.ToLowerInvariant());
                var roleSlug = JobInfo.GetBalanceRoleSlug(role);
                var jobSlug = JobInfo.ToKebabSlug(englishName);
                var xivGearSlug = abbrev.ToLowerInvariant();

                discovered.Add(new JobInfo(cj.RowId, abbrev, displayName, role, roleSlug, jobSlug, xivGearSlug));

                var parentId = cj.ClassJobParent.RowId;
                if (parentId > 0 && parentId != cj.RowId)
                    baseClassAliases.TryAdd(parentId, cj.RowId);
            }

            if (discovered.Count > 0)
            {
                JobInfo.RegisterDiscoveredJobs(discovered, baseClassAliases);
                log.Information("VisiBiS loaded {Count} combat jobs from Lumina ClassJob sheet.", JobInfo.AllCombatJobs.Count);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Dynamic ClassJob discovery failed; using built-in combat job list");
        }
    }

    private static JobRole MapLuminaRole(byte luminaRole, byte primaryStat) => luminaRole switch
    {
        1 => JobRole.Tank,
        2 => JobRole.MeleeDps,
        // Role 3 = Ranged DPS: PrimaryStat 2 (DEX) = Physical Ranged, 4 (INT) = Magical Ranged
        3 => primaryStat == 4 ? JobRole.MagicalRanged : JobRole.PhysicalRanged,
        4 => JobRole.Healer,
        _ => JobRole.MeleeDps,
    };

    private void BuildMateriaIndex(IDataManager dataManager, IPluginLog log)
    {
        try
        {
            var materiaSheet = dataManager.GetExcelSheet<Materia>();
            if (materiaSheet == null || itemSheet == null)
                return;

            foreach (var matRow in materiaSheet)
            {
                var baseParam = matRow.BaseParam.ValueNullable;
                var paramName = baseParam.HasValue ? baseParam.Value.Name.ExtractText() : string.Empty;
                var shortStat = AbbreviateStat(paramName);
                var color = GetStatColor(shortStat);

                for (var grade = 0; grade < matRow.Item.Count; grade++)
                {
                    var itemRef = matRow.Item[grade];
                    if (itemRef.RowId == 0)
                        continue;

                    if (!itemSheet.TryGetRow(itemRef.RowId, out var itemRow))
                        continue;

                    var fullName = itemRow.Name.ExtractText();
                    if (string.IsNullOrWhiteSpace(fullName))
                        continue;

                    var statValue = grade < matRow.Value.Count ? matRow.Value[grade] : 0;
                    var roman = ToRoman(grade + 1);
                    var compact = statValue > 0 ? $"{shortStat} {roman} (+{statValue})" : $"{shortStat} {roman}";

                    materiaIndex[itemRef.RowId] = new ResolvedMateriaInfo(
                        ItemId: itemRef.RowId,
                        FullName: fullName,
                        CompactName: compact,
                        StatShortName: shortStat,
                        StatValue: statValue,
                        IconId: itemRow.Icon,
                        Color: color);
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to build Lumina materia index");
        }
    }

    private static string InferAcquisitionHint(string name, Item row)
    {
        if (name.StartsWith("Augmented ", StringComparison.OrdinalIgnoreCase))
            return "Augmented";
        if (name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase))
            return "Ultimate";
        if (row.CanBeHq && !row.IsUntradable)
            return "Crafted (HQ)";
        if (row.Rarity == 4) // Relic / purple rarity in FFXIV
            return "Relic";
        if (row.Rarity == 3 && !row.IsUntradable)
            return "Crafted";
        if (row.Rarity == 3)
            return "Raid / Seasonal";
        if (row.Rarity == 2)
            return "Dungeon / Raid";

        return string.Empty;
    }

    public static string AbbreviateStat(string statName) => statName.Trim().ToLowerInvariant() switch
    {
        "critical hit" or "crit" => "Crit",
        "direct hit rate" or "direct hit" or "dhit" => "DH",
        "determination" or "det" => "Det",
        "skill speed" or "skillspeed" => "SkS",
        "spell speed" or "spellspeed" => "SpS",
        "tenacity" => "Ten",
        "piety" => "Pie",
        "strength" => "STR",
        "dexterity" => "DEX",
        "vitality" => "VIT",
        "intelligence" => "INT",
        "mind" => "MND",
        "craftsmanship" => "Craft",
        "control" => "Ctrl",
        "cp" => "CP",
        "gathering" => "Gath",
        "perception" => "Perc",
        "gp" => "GP",
        _ => string.IsNullOrWhiteSpace(statName) ? "Stat" : statName,
    };

    private static Vector4 GetStatColor(string shortStat) => shortStat switch
    {
        "Crit" => new Vector4(0.95f, 0.42f, 0.42f, 1.0f),
        "DH" => new Vector4(0.95f, 0.62f, 0.34f, 1.0f),
        "Det" => new Vector4(0.94f, 0.80f, 0.36f, 1.0f),
        "SkS" or "SpS" => new Vector4(0.75f, 0.52f, 0.96f, 1.0f),
        "Ten" => new Vector4(0.45f, 0.72f, 0.98f, 1.0f),
        "Pie" => new Vector4(0.46f, 0.88f, 0.64f, 1.0f),
        _ => new Vector4(0.84f, 0.84f, 0.84f, 1.0f),
    };

    /// <summary>
    /// General Roman numeral converter so Grade XIII, XIV, XV+ materia format cleanly across expansions.
    /// </summary>
    public static string ToRoman(int number)
    {
        if (number <= 0 || number > 3999)
            return number.ToString(CultureInfo.InvariantCulture);

        ReadOnlySpan<(int Value, string Symbol)> numerals =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"),
            (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
            (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        ];

        var sb = new System.Text.StringBuilder();
        var rem = number;
        foreach (var (val, sym) in numerals)
        {
            while (rem >= val)
            {
                sb.Append(sym);
                rem -= val;
            }
        }

        return sb.ToString();
    }
}
