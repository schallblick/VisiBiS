using System.Text;
using System.Text.Json;
using VisiBiS.Models;

namespace VisiBiS.Services;

public sealed record ShoppingListExportRow(
    uint ItemId,
    string Name,
    int Quantity,
    int GuaranteedSlots,
    int OvermeldSlots);

/// <summary>
/// Exports materia shopping lists into standard formats compatible with FFXIV Teamcraft,
/// spreadsheets, Discord, and third-party Dalamud shopping/wishlist/automation plugins.
/// </summary>
public static class ShoppingListExporter
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static List<ShoppingListExportRow> BuildExportRows(
        IEnumerable<MateriaSummaryItem> summary,
        ShoppingListScope scope,
        Func<uint, string> resolveName)
    {
        var rows = new List<ShoppingListExportRow>();
        foreach (var item in summary)
        {
            var qty = item.GetQuantityForScope(scope);
            if (qty <= 0)
                continue;

            rows.Add(new ShoppingListExportRow(
                ItemId: item.MateriaItemId,
                Name: resolveName(item.MateriaItemId),
                Quantity: qty,
                GuaranteedSlots: item.GuaranteedSlots,
                OvermeldSlots: item.OvermeldSlots));
        }

        return rows;
    }

    public static Dictionary<uint, uint> ToItemQuantityDictionary(IEnumerable<ShoppingListExportRow> rows)
    {
        var dict = new Dictionary<uint, uint>();
        foreach (var row in rows)
        {
            if (row.ItemId == 0 || row.Quantity <= 0)
                continue;

            dict[row.ItemId] = dict.GetValueOrDefault(row.ItemId) + (uint)row.Quantity;
        }

        return dict;
    }

    /// <summary>
    /// Builds an official FFXIV Teamcraft import URL:
    /// https://ffxivteamcraft.com/import/{Base64("itemId,null,qty;itemId,null,qty")}
    /// </summary>
    public static string ToTeamcraftImportUrl(IEnumerable<ShoppingListExportRow> rows)
    {
        var pairs = rows
            .Where(r => r.ItemId > 0 && r.Quantity > 0)
            .Select(r => $"{r.ItemId},null,{r.Quantity}")
            .ToList();

        if (pairs.Count == 0)
            return string.Empty;

        var raw = string.Join(';', pairs);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
        return $"https://ffxivteamcraft.com/import/{encoded}";
    }

    /// <summary>
    /// Clean human- & plugin-readable plain text list ("12x Savage Aim Materia XII").
    /// Compatible with Teamcraft text import, Discord, and clipboard-based list plugins.
    /// </summary>
    public static string ToPlainText(IEnumerable<ShoppingListExportRow> rows, string? listTitle = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(listTitle))
        {
            sb.AppendLine($"# {listTitle}");
        }

        foreach (var row in rows)
        {
            if (row.Quantity <= 0)
                continue;

            var omNote = row.OvermeldSlots > 0 ? $"  (includes {row.OvermeldSlots} overmeld slot{(row.OvermeldSlots == 1 ? string.Empty : "s")})" : string.Empty;
            sb.AppendLine($"{row.Quantity}x {row.Name}{omNote}");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Simple "Nx Item Name" format without headers or notes, ideal for pasting into
    /// automated list importers that expect strict "Quantity x ItemName" lines.
    /// </summary>
    public static string ToSimpleImportText(IEnumerable<ShoppingListExportRow> rows)
    {
        var lines = rows
            .Where(r => r.Quantity > 0)
            .Select(r => $"{r.Quantity}x {r.Name}");
        return string.Join(Environment.NewLine, lines);
    }

    public static string ToCsv(IEnumerable<ShoppingListExportRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ItemId,Name,Quantity,GuaranteedSlots,OvermeldSlots");
        foreach (var row in rows)
        {
            if (row.Quantity <= 0)
                continue;

            var escapedName = $"\"{row.Name.Replace("\"", "\"\"")}\"";
            sb.AppendLine($"{row.ItemId},{escapedName},{row.Quantity},{row.GuaranteedSlots},{row.OvermeldSlots}");
        }

        return sb.ToString().TrimEnd();
    }

    public static string ToJson(IEnumerable<ShoppingListExportRow> rows, string? setName = null, string? job = null)
    {
        var payload = new
        {
            source = "VisiBiS",
            job = job ?? string.Empty,
            setName = setName ?? string.Empty,
            exportedAtUtc = DateTimeOffset.UtcNow,
            items = rows.Where(r => r.Quantity > 0).ToList(),
        };

        return JsonSerializer.Serialize(payload, PrettyJsonOptions);
    }
}
