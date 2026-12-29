using System.Numerics;

namespace VisiBiS.Models;

public enum JobRole
{
    Tank,
    Healer,
    MeleeDps,
    PhysicalRanged,
    MagicalRanged,
}

public sealed record JobInfo(
    uint ClassJobId,
    string Abbreviation,
    string Name,
    JobRole Role,
    string BalanceRoleSlug,
    string BalanceJobSlug,
    string XivGearSlug)
{
    /// <summary>
    /// FFXIV framed class/job icon ID (62100 + ClassJob RowId).
    /// </summary>
    public uint IconId => 62100u + ClassJobId;

    public string BalanceBisUrl =>
        $"https://www.thebalanceffxiv.com/jobs/{BalanceRoleSlug}/{BalanceJobSlug}/best-in-slot/";

    public Vector4 RoleColor => Role switch
    {
        JobRole.Tank => new Vector4(0.32f, 0.56f, 0.92f, 1.0f),
        JobRole.Healer => new Vector4(0.34f, 0.78f, 0.45f, 1.0f),
        JobRole.MeleeDps => new Vector4(0.86f, 0.34f, 0.34f, 1.0f),
        JobRole.PhysicalRanged => new Vector4(0.86f, 0.56f, 0.30f, 1.0f),
        JobRole.MagicalRanged => new Vector4(0.72f, 0.44f, 0.88f, 1.0f),
        _ => new Vector4(0.80f, 0.80f, 0.80f, 1.0f),
    };

    public static string GetRoleDisplayName(JobRole role) => role switch
    {
        JobRole.Tank => "Tanks",
        JobRole.Healer => "Healers",
        JobRole.MeleeDps => "Melee DPS",
        JobRole.PhysicalRanged => "Physical Ranged",
        JobRole.MagicalRanged => "Magical Ranged",
        _ => "Other",
    };

    public static string GetBalanceRoleSlug(JobRole role) => role switch
    {
        JobRole.Tank => "tanks",
        JobRole.Healer => "healers",
        JobRole.MeleeDps => "melee",
        JobRole.PhysicalRanged => "ranged",
        JobRole.MagicalRanged => "casters",
        _ => "other",
    };

    public static string ToKebabSlug(string englishName)
    {
        if (string.IsNullOrWhiteSpace(englishName))
            return string.Empty;

        var chars = englishName.Trim().ToLowerInvariant().ToCharArray();
        var sb = new System.Text.StringBuilder(chars.Length);
        var lastWasDash = false;
        foreach (var ch in chars)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        return sb.ToString().TrimEnd('-');
    }

    private static readonly JobInfo[] DefaultCombatJobs =
    [
        // Tanks
        new(19, "PLD", "Paladin", JobRole.Tank, "tanks", "paladin", "pld"),
        new(21, "WAR", "Warrior", JobRole.Tank, "tanks", "warrior", "war"),
        new(32, "DRK", "Dark Knight", JobRole.Tank, "tanks", "dark-knight", "drk"),
        new(37, "GNB", "Gunbreaker", JobRole.Tank, "tanks", "gunbreaker", "gnb"),

        // Healers
        new(24, "WHM", "White Mage", JobRole.Healer, "healers", "white-mage", "whm"),
        new(28, "SCH", "Scholar", JobRole.Healer, "healers", "scholar", "sch"),
        new(33, "AST", "Astrologian", JobRole.Healer, "healers", "astrologian", "ast"),
        new(40, "SGE", "Sage", JobRole.Healer, "healers", "sage", "sge"),

        // Melee DPS
        new(20, "MNK", "Monk", JobRole.MeleeDps, "melee", "monk", "mnk"),
        new(22, "DRG", "Dragoon", JobRole.MeleeDps, "melee", "dragoon", "drg"),
        new(30, "NIN", "Ninja", JobRole.MeleeDps, "melee", "ninja", "nin"),
        new(34, "SAM", "Samurai", JobRole.MeleeDps, "melee", "samurai", "sam"),
        new(39, "RPR", "Reaper", JobRole.MeleeDps, "melee", "reaper", "rpr"),
        new(41, "VPR", "Viper", JobRole.MeleeDps, "melee", "viper", "vpr"),

        // Physical Ranged DPS
        new(23, "BRD", "Bard", JobRole.PhysicalRanged, "ranged", "bard", "brd"),
        new(31, "MCH", "Machinist", JobRole.PhysicalRanged, "ranged", "machinist", "mch"),
        new(38, "DNC", "Dancer", JobRole.PhysicalRanged, "ranged", "dancer", "dnc"),

        // Magical Ranged DPS
        new(25, "BLM", "Black Mage", JobRole.MagicalRanged, "casters", "black-mage", "blm"),
        new(27, "SMN", "Summoner", JobRole.MagicalRanged, "casters", "summoner", "smn"),
        new(35, "RDM", "Red Mage", JobRole.MagicalRanged, "casters", "red-mage", "rdm"),
        new(42, "PCT", "Pictomancer", JobRole.MagicalRanged, "casters", "pictomancer", "pct"),
    ];

    private static volatile IReadOnlyList<JobInfo> allCombatJobs = DefaultCombatJobs;
    private static volatile Dictionary<uint, JobInfo> byClassJobId = BuildClassJobMap(DefaultCombatJobs, null);
    private static volatile Dictionary<string, JobInfo> byAbbreviation = BuildAbbrevMap(DefaultCombatJobs);

    public static IReadOnlyList<JobInfo> AllCombatJobs => allCombatJobs;

    /// <summary>
    /// Merges combat jobs discovered dynamically from Lumina's ClassJob sheet (e.g., Evercold 8.0's
    /// Bastion &amp; Zephyr or future expansion jobs) with the known built-in defaults.
    /// </summary>
    public static void RegisterDiscoveredJobs(
        IEnumerable<JobInfo> discoveredJobs,
        IReadOnlyDictionary<uint, uint>? baseClassToJobMap = null)
    {
        var merged = new Dictionary<uint, JobInfo>();
        foreach (var known in DefaultCombatJobs)
            merged[known.ClassJobId] = known;

        foreach (var job in discoveredJobs)
        {
            if (job.ClassJobId == 0 || string.IsNullOrWhiteSpace(job.Abbreviation))
                continue;

            // Keep curated slugs for pre-existing jobs; add brand-new expansion jobs automatically!
            merged.TryAdd(job.ClassJobId, job);
        }

        var ordered = merged.Values
            .OrderBy(j => j.Role)
            .ThenBy(j => j.ClassJobId)
            .ToArray();

        allCombatJobs = ordered;
        byClassJobId = BuildClassJobMap(ordered, baseClassToJobMap);
        byAbbreviation = BuildAbbrevMap(ordered);
    }

    private static Dictionary<uint, JobInfo> BuildClassJobMap(
        IEnumerable<JobInfo> jobs,
        IReadOnlyDictionary<uint, uint>? dynamicBaseClassMap)
    {
        var map = jobs.ToDictionary(j => j.ClassJobId);

        // Static ARR base class fallbacks
        void TryAlias(uint baseId, uint jobId)
        {
            if (map.TryGetValue(jobId, out var target))
                map.TryAdd(baseId, target);
        }

        TryAlias(1, 19);  // GLA -> PLD
        TryAlias(2, 20);  // PGL -> MNK
        TryAlias(3, 21);  // MRD -> WAR
        TryAlias(4, 22);  // LNC -> DRG
        TryAlias(5, 23);  // ARC -> BRD
        TryAlias(6, 24);  // CNJ -> WHM
        TryAlias(7, 25);  // THM -> BLM
        TryAlias(26, 27); // ACN -> SMN
        TryAlias(29, 30); // ROG -> NIN

        if (dynamicBaseClassMap != null)
        {
            foreach (var (baseId, jobId) in dynamicBaseClassMap)
                TryAlias(baseId, jobId);
        }

        return map;
    }

    private static Dictionary<string, JobInfo> BuildAbbrevMap(IEnumerable<JobInfo> jobs) =>
        jobs.ToDictionary(j => j.Abbreviation, StringComparer.OrdinalIgnoreCase);

    public static JobInfo? FindByClassJobId(uint classJobId) =>
        byClassJobId.TryGetValue(classJobId, out var job) ? job : null;

    public static JobInfo? FindByAbbreviation(string? abbreviation) =>
        string.IsNullOrWhiteSpace(abbreviation)
            ? null
            : byAbbreviation.TryGetValue(abbreviation.Trim(), out var job) ? job : null;
}
