using System.Net;
using System.Text.RegularExpressions;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Extracts and normalizes gearset links for XIVGear and Etro from URLs, HTML, or pasted text.
/// </summary>
public static partial class BisLinkParser
{
    [GeneratedRegex(@"https?://(?:www\.)?(?:xivgear\.app|staticbis\.xivgear\.app|api\.xivgear\.app|etro\.gg)[^\s""'<>)\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex GearUrlRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex UuidRegex();

    public static BisLinkReference? TryParseUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return null;

        var decoded = WebUtility.HtmlDecode(rawUrl.Trim()).TrimEnd('.', ',', ';');
        if (!Uri.TryCreate(decoded, UriKind.Absolute, out var uri))
            return null;

        var host = uri.Host.ToLowerInvariant();
        if (host is "xivgear.app" or "www.xivgear.app")
            return ParseXivGearAppUri(uri, decoded);

        if (host == "staticbis.xivgear.app")
        {
            var path = uri.AbsolutePath.Trim('/');
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                path = path[..^5];

            if (!string.IsNullOrWhiteSpace(path) && !path.StartsWith('_'))
                return new BisLinkReference(BisLinkProvider.XivGearStaticPath, path, null, decoded);
        }

        if (host == "api.xivgear.app")
        {
            var path = uri.AbsolutePath.Trim('/');
            if (path.StartsWith("shortlink/", StringComparison.OrdinalIgnoreCase))
            {
                var id = path["shortlink/".Length..].Trim('/');
                if (!string.IsNullOrWhiteSpace(id))
                    return new BisLinkReference(BisLinkProvider.XivGearShortlink, id, null, decoded);
            }
            else if (path.StartsWith("fulldata/bis/", StringComparison.OrdinalIgnoreCase))
            {
                var bisPath = path["fulldata/bis/".Length..].Trim('/');
                if (!string.IsNullOrWhiteSpace(bisPath))
                    return new BisLinkReference(BisLinkProvider.XivGearStaticPath, bisPath, null, decoded);
            }
            else if (path.StartsWith("fulldata/", StringComparison.OrdinalIgnoreCase))
            {
                var id = path["fulldata/".Length..].Trim('/');
                if (UuidRegex().IsMatch(id))
                    return new BisLinkReference(BisLinkProvider.XivGearShortlink, id, null, decoded);
            }
        }

        if (host is "etro.gg" or "www.etro.gg")
            return ParseEtroUri(uri, decoded);

        return null;
    }

    public static List<BisLinkReference> ExtractAllLinks(string textOrHtml)
    {
        var results = new List<BisLinkReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(textOrHtml))
            return results;

        foreach (Match match in GearUrlRegex().Matches(textOrHtml))
        {
            var parsed = TryParseUrl(match.Value);
            if (parsed == null)
                continue;

            var key = GetDeduplicationKey(parsed);
            if (seen.Add(key))
                results.Add(parsed);
        }

        return results;
    }

    public static string GetDeduplicationKey(BisLinkReference link) =>
        $"{link.Provider}:{link.Identifier.ToLowerInvariant()}:{link.OnlySetIndex?.ToString() ?? "all"}";

    public static string BuildBrowserUrl(BisLinkReference link) => link.Provider switch
    {
        BisLinkProvider.XivGearStaticPath => link.OnlySetIndex.HasValue
            ? $"https://xivgear.app/?page=bis|{link.Identifier.Replace('/', '|')}&onlySetIndex={link.OnlySetIndex.Value}"
            : $"https://xivgear.app/?page=bis|{link.Identifier.Replace('/', '|')}",
        BisLinkProvider.XivGearShortlink => link.OnlySetIndex.HasValue
            ? $"https://xivgear.app/?page=sl|{link.Identifier}&onlySetIndex={link.OnlySetIndex.Value}"
            : $"https://xivgear.app/?page=sl|{link.Identifier}",
        BisLinkProvider.EtroGearset => $"https://etro.gg/gearset/{link.Identifier}",
        _ => link.OriginalUrl,
    };

    private static BisLinkReference? ParseXivGearAppUri(Uri uri, string originalUrl)
    {
        // Supports (each optionally prefixed with "embed" and with an onlySetIndex parameter):
        //   https://xivgear.app/?page=bis|war|current
        //   https://xivgear.app/bis/war/current
        //   https://xivgear.app/#/bis/war/current
        var query = ParseQueryString(uri.Query);
        string[] parts;
        if (query.TryGetValue("page", out var pageValue) && !string.IsNullOrWhiteSpace(pageValue))
        {
            parts = pageValue.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        else if (uri.Fragment.StartsWith("#/", StringComparison.Ordinal))
        {
            var route = uri.Fragment[1..];
            var queryStart = route.IndexOf('?');
            if (queryStart >= 0)
            {
                foreach (var (key, value) in ParseQueryString(route[queryStart..]))
                    query.TryAdd(key, value);

                route = route[..queryStart];
            }

            parts = SplitRoute(route);
        }
        else
        {
            parts = SplitRoute(uri.AbsolutePath);
        }

        int? onlySetIndex = null;
        if (query.TryGetValue("onlySetIndex", out var idxStr) && int.TryParse(idxStr, out var idx) && idx >= 0)
            onlySetIndex = idx;

        if (parts.Length < 2)
            return null;

        var start = 0;
        if (parts[0].Equals("embed", StringComparison.OrdinalIgnoreCase))
            start = 1;

        if (start >= parts.Length - 1)
            return null;

        var kind = parts[start].ToLowerInvariant();
        if (kind == "sl")
        {
            var id = parts[start + 1];
            if (!string.IsNullOrWhiteSpace(id))
                return new BisLinkReference(BisLinkProvider.XivGearShortlink, id, onlySetIndex, originalUrl);
        }
        else if (kind == "bis")
        {
            var bisSegments = parts.Skip(start + 1).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
            if (bisSegments.Length >= 2)
            {
                var path = string.Join('/', bisSegments);
                return new BisLinkReference(BisLinkProvider.XivGearStaticPath, path, onlySetIndex, originalUrl);
            }
        }

        return null;
    }

    private static string[] SplitRoute(string route) =>
        Uri.UnescapeDataString(route).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static BisLinkReference? ParseEtroUri(Uri uri, string originalUrl)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length < 2)
            return null;

        // Supports:
        //   https://etro.gg/gearset/{uuid}
        //   https://etro.gg/embed/s/{uuid}
        //   https://etro.gg/api/gearsets/{uuid}/
        for (var i = 0; i < segments.Length; i++)
        {
            if (UuidRegex().IsMatch(segments[i]))
                return new BisLinkReference(BisLinkProvider.EtroGearset, segments[i], null, originalUrl);
        }

        return null;
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
            return result;

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = Uri.UnescapeDataString(pair[..eq]);
            var val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            result[key] = val;
        }

        return result;
    }
}
