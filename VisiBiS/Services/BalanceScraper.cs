using System.Net;
using System.Text.RegularExpressions;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// Parses The Balance (thebalanceffxiv.com) job Best-in-Slot guide pages to extract
/// curated gearset sections and their underlying XIVGear / Etro links.
/// </summary>
public static partial class BalanceScraper
{
    [GeneratedRegex(
        @"<h(?<level>[234])[^>]*>(?<heading>.*?)</h\k<level>>|(?<url>https?://(?:www\.)?(?:xivgear\.app|etro\.gg)[^\s""'<>]+)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadingOrLinkRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();

    public static List<BisCatalogEntry> ParseBisPageHtml(string html, JobInfo job)
    {
        var entries = new List<BisCatalogEntry>();
        var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(html))
            return entries;

        // Trim out footer navigation if present
        var footerIdx = html.IndexOf("footer-header", StringComparison.OrdinalIgnoreCase);
        var content = footerIdx > 0 ? html[..footerIdx] : html;

        var currentHeading = $"{job.Name} BiS";
        var counter = 0;

        foreach (Match match in HeadingOrLinkRegex().Matches(content))
        {
            var headingGroup = match.Groups["heading"];
            if (headingGroup.Success)
            {
                var cleaned = CleanHtmlText(headingGroup.Value);
                if (!string.IsNullOrWhiteSpace(cleaned) &&
                    !cleaned.Equals("Combat Jobs", StringComparison.OrdinalIgnoreCase))
                {
                    currentHeading = cleaned;
                }

                continue;
            }

            var urlGroup = match.Groups["url"];
            if (!urlGroup.Success)
                continue;

            var parsedLink = BisLinkParser.TryParseUrl(urlGroup.Value);
            if (parsedLink == null)
                continue;

            var dedupeKey = BisLinkParser.GetDeduplicationKey(parsedLink);
            if (!seenLinks.Add(dedupeKey))
                continue;

            counter++;
            var tierCategory = ClassifyBalanceEntry(currentHeading, parsedLink);
            var title = BuildEntryTitle(currentHeading, parsedLink, entries);

            entries.Add(new BisCatalogEntry
            {
                Id = $"balance:{job.XivGearSlug}:{counter}:{dedupeKey}",
                JobAbbreviation = job.Abbreviation,
                TierCategory = tierCategory,
                Title = title,
                Source = BisSourceKind.TheBalance,
                Link = parsedLink,
                SourcePageUrl = job.BalanceBisUrl,
            });
        }

        return entries;
    }

    private static string ClassifyBalanceEntry(string heading, BisLinkReference link)
    {
        var lowerHeading = heading.ToLowerInvariant();
        var lowerId = link.Identifier.ToLowerInvariant();

        if (lowerId.Contains("/ultimate/") ||
            lowerHeading.Contains("ultimate") ||
            lowerHeading.Contains("fru") ||
            lowerHeading.Contains("futures rewritten") ||
            lowerHeading.Contains("omega protocol") ||
            lowerHeading.Contains("dragonsong") ||
            lowerHeading.Contains("alexander") ||
            lowerHeading.Contains("weapon's refrain") ||
            lowerHeading.Contains("unending coil") ||
            lowerHeading.Contains("ucob") ||
            lowerHeading.Contains("uwu") ||
            lowerHeading.Contains("tea") ||
            lowerHeading.Contains("dsr") ||
            lowerHeading.Contains("top") ||
            lowerHeading.Contains("dmu"))
        {
            return "Ultimate";
        }

        if (lowerId.Contains("/criterion/") || lowerHeading.Contains("criterion") || lowerHeading.Contains("aloalo"))
            return "Criterion";

        if (lowerId.Contains("/prog") ||
            lowerHeading.Contains("prog") ||
            lowerHeading.Contains("week 1") ||
            lowerHeading.Contains("week1") ||
            lowerHeading.Contains("crafted") ||
            lowerHeading.Contains("pre-savage"))
        {
            return "Progression";
        }

        if (lowerId.Contains("/archive/"))
            return "Archive";

        return "Current Savage";
    }

    private static string BuildEntryTitle(
        string heading,
        BisLinkReference link,
        List<BisCatalogEntry> existing)
    {
        var baseTitle = heading;

        // If the link explicitly points to a specific Ultimate or Criterion path, enrich generic headings
        if (link.Provider == BisLinkProvider.XivGearStaticPath)
        {
            var segments = link.Identifier.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 3 && segments[1].Equals("ultimate", StringComparison.OrdinalIgnoreCase))
            {
                var ultTag = segments[2].ToUpperInvariant();
                if (!baseTitle.Contains(ultTag, StringComparison.OrdinalIgnoreCase))
                    baseTitle = $"{ultTag} Ultimate BiS";
            }
            else if (segments.Length >= 3 && segments[1].Equals("criterion", StringComparison.OrdinalIgnoreCase))
            {
                var critTag = segments[2];
                if (!baseTitle.Contains(critTag, StringComparison.OrdinalIgnoreCase))
                    baseTitle = $"Criterion ({char.ToUpperInvariant(critTag[0])}{critTag[1..]}) BiS";
            }
            else if (segments.Length >= 2 && segments[1].Equals("prog", StringComparison.OrdinalIgnoreCase) &&
                     !baseTitle.Contains("prog", StringComparison.OrdinalIgnoreCase))
            {
                baseTitle = $"{baseTitle} (Prog)";
            }
        }

        // Disambiguate if multiple links sit under the same heading
        var duplicates = existing.Count(e => e.Title.Equals(baseTitle, StringComparison.OrdinalIgnoreCase));
        return duplicates > 0 ? $"{baseTitle} ({duplicates + 1})" : baseTitle;
    }

    private static string CleanHtmlText(string raw)
    {
        var stripped = HtmlTagRegex().Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(stripped);
        return MultiWhitespaceRegex().Replace(decoded, " ").Trim();
    }
}
