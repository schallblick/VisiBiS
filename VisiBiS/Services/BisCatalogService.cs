using System.Collections.Concurrent;
using Dalamud.Plugin.Services;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Asynchronous BiS catalog & sheet loader supporting The Balance, XIVGear Static BiS,
/// XIVGear Shortlinks, and Etro gearsets with in-memory + disk caching.
/// All network I/O executes strictly off the game framework thread.
/// </summary>
public sealed class BisCatalogService : IDisposable
{
    private const string StaticBisIndexUrl = "https://staticbis.xivgear.app/_index.json";

    private readonly BisHttpClient http;
    private readonly DiskCacheService cache;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly CancellationTokenSource lifetimeCts = new();

    private readonly ConcurrentDictionary<string, List<BisCatalogEntry>> catalogMemoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, BisSheet> sheetMemoryCache = new(StringComparer.OrdinalIgnoreCase);
    private List<BisCatalogEntry>? staticIndexEntries;
    private readonly SemaphoreSlim staticIndexLock = new(1, 1);

    public BisCatalogService(
        BisHttpClient http,
        DiskCacheService cache,
        Configuration config,
        IPluginLog log)
    {
        this.http = http;
        this.cache = cache;
        this.config = config;
        this.log = log;
    }

    private TimeSpan CacheTtl => TimeSpan.FromHours(Math.Clamp(config.CacheDurationHours, 1, 168));

    public async Task<List<BisCatalogEntry>> GetCatalogForJobAsync(
        JobInfo job,
        BisSourceKind source,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token, cancellationToken);
        var ct = linkedCts.Token;

        return source switch
        {
            BisSourceKind.TheBalance => await GetBalanceCatalogAsync(job, forceRefresh, ct).ConfigureAwait(false),
            BisSourceKind.XivGearStatic => await GetXivGearStaticCatalogAsync(job, forceRefresh, ct).ConfigureAwait(false),
            BisSourceKind.CustomImported => GetImportedCatalog(job),
            _ => [],
        };
    }

    public async Task<BisSheet> LoadSheetAsync(
        BisLinkReference link,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token, cancellationToken);
        var ct = linkedCts.Token;

        var dedupeKey = BisLinkParser.GetDeduplicationKey(link);
        if (!forceRefresh && sheetMemoryCache.TryGetValue(dedupeKey, out var cachedSheet))
            return cachedSheet;

        var sheet = link.Provider switch
        {
            BisLinkProvider.XivGearStaticPath => await FetchXivGearStaticSheetAsync(link, forceRefresh, ct).ConfigureAwait(false),
            BisLinkProvider.XivGearShortlink => await FetchXivGearShortlinkSheetAsync(link, forceRefresh, ct).ConfigureAwait(false),
            BisLinkProvider.EtroGearset => await FetchEtroSheetAsync(link, forceRefresh, ct).ConfigureAwait(false),
            _ => throw new NotSupportedException($"Unsupported BiS provider: {link.Provider}"),
        };

        sheetMemoryCache[dedupeKey] = sheet;
        return sheet;
    }

    public void ClearAllCaches()
    {
        catalogMemoryCache.Clear();
        sheetMemoryCache.Clear();
        staticIndexEntries = null;
        cache.ClearAll();
    }

    private async Task<List<BisCatalogEntry>> GetBalanceCatalogAsync(
        JobInfo job,
        bool forceRefresh,
        CancellationToken ct)
    {
        var key = $"balance:{job.XivGearSlug}";
        if (!forceRefresh && catalogMemoryCache.TryGetValue(key, out var mem))
            return mem;

        var (html, _) = await FetchWithCacheAsync(
            cacheKey: $"html:{job.BalanceBisUrl}",
            url: job.BalanceBisUrl,
            forceRefresh: forceRefresh,
            ct: ct).ConfigureAwait(false);

        var entries = BalanceScraper.ParseBisPageHtml(html, job);
        catalogMemoryCache[key] = entries;
        return entries;
    }

    private async Task<List<BisCatalogEntry>> GetXivGearStaticCatalogAsync(
        JobInfo job,
        bool forceRefresh,
        CancellationToken ct)
    {
        if (forceRefresh || staticIndexEntries == null)
        {
            await staticIndexLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (forceRefresh || staticIndexEntries == null)
                {
                    var (json, _) = await FetchWithCacheAsync(
                        cacheKey: $"json:{StaticBisIndexUrl}",
                        url: StaticBisIndexUrl,
                        forceRefresh: forceRefresh,
                        ct: ct).ConfigureAwait(false);

                    staticIndexEntries = XivGearParser.ParseStaticIndex(json);
                }
            }
            finally
            {
                staticIndexLock.Release();
            }
        }

        return staticIndexEntries
            .Where(e => e.JobAbbreviation.Equals(job.Abbreviation, StringComparison.OrdinalIgnoreCase))
            .Where(e => config.ShowArchivedTiers || !e.TierCategory.Equals("Archive", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => GetTierSortOrder(e.TierCategory))
            .ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<BisCatalogEntry> GetImportedCatalog(JobInfo job)
    {
        var list = new List<BisCatalogEntry>();
        foreach (var imported in config.ImportedEntries)
        {
            if (!string.IsNullOrWhiteSpace(imported.JobAbbreviation) &&
                !imported.JobAbbreviation.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&
                !imported.JobAbbreviation.Equals(job.Abbreviation, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parsedLink = BisLinkParser.TryParseUrl(imported.Url);
            if (parsedLink == null)
                continue;

            list.Add(new BisCatalogEntry
            {
                Id = $"imported:{imported.Id}",
                JobAbbreviation = string.IsNullOrWhiteSpace(imported.JobAbbreviation) ? job.Abbreviation : imported.JobAbbreviation,
                TierCategory = string.IsNullOrWhiteSpace(imported.TierCategory) ? "Imported" : imported.TierCategory,
                Title = string.IsNullOrWhiteSpace(imported.Label) ? parsedLink.Identifier : imported.Label,
                Source = BisSourceKind.CustomImported,
                Link = parsedLink,
                SourcePageUrl = BisLinkParser.BuildBrowserUrl(parsedLink),
            });
        }

        return list;
    }

    private async Task<BisSheet> FetchXivGearStaticSheetAsync(
        BisLinkReference link,
        bool forceRefresh,
        CancellationToken ct)
    {
        var fullDataUrl = $"https://api.xivgear.app/fulldata/bis/{link.Identifier}";
        var staticJsonUrl = $"https://staticbis.xivgear.app/{link.Identifier}.json";
        var browserUrl = BisLinkParser.BuildBrowserUrl(link);

        try
        {
            var (json, fromCache) = await FetchWithCacheAsync($"xivgear:fulldata:{link.Identifier}", fullDataUrl, forceRefresh, ct)
                .ConfigureAwait(false);
            return XivGearParser.ParseSheetJson(json, browserUrl, link.OnlySetIndex, fromCache);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Debug(ex, "XIVGear fulldata failed for {Path}; falling back to staticbis CDN", link.Identifier);
            var (json, fromCache) = await FetchWithCacheAsync($"xivgear:static:{link.Identifier}", staticJsonUrl, forceRefresh, ct)
                .ConfigureAwait(false);
            return XivGearParser.ParseSheetJson(json, browserUrl, link.OnlySetIndex, fromCache);
        }
    }

    private async Task<BisSheet> FetchXivGearShortlinkSheetAsync(
        BisLinkReference link,
        bool forceRefresh,
        CancellationToken ct)
    {
        var fullDataUrl = $"https://api.xivgear.app/fulldata/{link.Identifier}";
        var shortlinkUrl = $"https://api.xivgear.app/shortlink/{link.Identifier}";
        var browserUrl = BisLinkParser.BuildBrowserUrl(link);

        try
        {
            var (json, fromCache) = await FetchWithCacheAsync($"xivgear:slfull:{link.Identifier}", fullDataUrl, forceRefresh, ct)
                .ConfigureAwait(false);
            return XivGearParser.ParseSheetJson(json, browserUrl, link.OnlySetIndex, fromCache);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Debug(ex, "XIVGear fulldata shortlink failed for {Id}; falling back to shortlink API", link.Identifier);
            var (json, fromCache) = await FetchWithCacheAsync($"xivgear:sl:{link.Identifier}", shortlinkUrl, forceRefresh, ct)
                .ConfigureAwait(false);
            return XivGearParser.ParseSheetJson(json, browserUrl, link.OnlySetIndex, fromCache);
        }
    }

    private async Task<BisSheet> FetchEtroSheetAsync(
        BisLinkReference link,
        bool forceRefresh,
        CancellationToken ct)
    {
        var apiUrl = $"https://etro.gg/api/gearsets/{link.Identifier}/";
        var browserUrl = BisLinkParser.BuildBrowserUrl(link);

        var (json, fromCache) = await FetchWithCacheAsync($"etro:gearset:{link.Identifier}", apiUrl, forceRefresh, ct)
            .ConfigureAwait(false);

        uint? foodItemId = null;
        string? foodName = null;
        var etroFoodId = EtroParser.ExtractEtroFoodApiId(json);
        if (etroFoodId.HasValue && etroFoodId.Value > 0)
        {
            try
            {
                var foodUrl = $"https://etro.gg/api/food/{etroFoodId.Value}/";
                var (foodJson, _) = await FetchWithCacheAsync($"etro:food:{etroFoodId.Value}", foodUrl, forceRefresh: false, ct)
                    .ConfigureAwait(false);
                (foodItemId, foodName) = EtroParser.ParseEtroFoodJson(foodJson);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.Debug(ex, "Failed to resolve Etro food ID {FoodId}", etroFoodId.Value);
            }
        }

        return EtroParser.ParseGearsetJson(json, browserUrl, foodName, foodItemId, fromCache);
    }

    private async Task<(string Content, bool FromCache)> FetchWithCacheAsync(
        string cacheKey,
        string url,
        bool forceRefresh,
        CancellationToken ct)
    {
        var cached = cache.TryRead(cacheKey, CacheTtl);
        if (!forceRefresh && cached is { IsExpired: false })
            return (cached.Content, true);

        try
        {
            var fresh = await http.GetStringAsync(url, ct).ConfigureAwait(false);
            cache.Write(cacheKey, fresh);
            return (fresh, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cached != null)
        {
            log.Warning(ex, "Live fetch failed for {Url}; using stale cached copy", url);
            return (cached.Content, true);
        }
    }

    public static int GetTierSortOrder(string tierCategory) => tierCategory switch
    {
        "Current Savage" => 0,
        "Progression" => 1,
        "Ultimate" => 2,
        "Criterion" => 3,
        "Baseline / Crafted" => 4,
        "Imported" => 5,
        "Other Tiers" => 6,
        "Archive" => 7,
        _ => 8,
    };

    public void Dispose()
    {
        lifetimeCts.Cancel();
        lifetimeCts.Dispose();
        staticIndexLock.Dispose();
    }
}
