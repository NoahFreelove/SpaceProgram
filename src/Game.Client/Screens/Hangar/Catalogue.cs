using System;
using System.Collections.Generic;
using System.Linq;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

internal enum PartSort { Size, Name, Mass, Cost }

/// <summary>What the player is looking for. Null or empty members do not narrow anything.</summary>
internal sealed record CatalogueQuery(PartCategory? Category = null, PartSize? Size = null, string Search = "", string? Tag = null, PartSort Sort =
    PartSort.Size);

/// <summary>Finds parts on the shelf. Pure, so it can be tested without a window.</summary>
internal static class Catalogue
{
    internal static IReadOnlyList<PartDefinition> Find(IReadOnlyList<PartDefinition> parts, CatalogueQuery query)
    {
        var words = query.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = parts.Where(p => (query.Category is null || PartRules.CategoryOf(p) == query.Category)
            && (query.Size is not { } size || Touches(p, size)) && (query.Tag is null || PartFacts.Tags(p).Contains(query.Tag)))
            .Select(p => (Part: p, Score: Score(p, words))).Where(x => x.Score > 0);
        // While searching, the best match comes first; the chosen order only breaks ties.
        var ordered = found.OrderByDescending(x => x.Score); int index = 0; var place = parts.ToDictionary(p => p.Id, _ => index++, StringComparer.Ordinal);
        ordered = query.Sort switch
        {
            PartSort.Name => ordered.ThenBy(x => x.Part.Name, StringComparer.OrdinalIgnoreCase), PartSort.Mass => ordered
                .ThenBy(x => PartFacts.WetMass(x.Part)), PartSort.Cost => ordered.ThenBy(x => x.Part.Cost),
            _ => ordered.ThenBy(x => PartRules.CategoryOf(x.Part)).ThenBy(x => Family(x.Part)).ThenBy(x => PartFacts.Size(x.Part)),
        };
        return ordered.ThenBy(x => place[x.Part.Id]).Select(x => x.Part).ToArray();
    }

    /// <summary>Tags worth offering for a shelf: shared by some of its parts, but not all.</summary>
    internal static IReadOnlyList<string> Tags(IReadOnlyList<PartDefinition> shelf) =>
        shelf.SelectMany(PartFacts.Tags).GroupBy(t => t, StringComparer.Ordinal).Where(g => g.Count() < shelf.Count).OrderByDescending(g => g.Count())
            .Select(g => g.Key).ToArray();

    /// <summary>A part belongs to a size when either end has it. Parts for walls fit every size.</summary>
    internal static bool Touches(PartDefinition p, PartSize size) => PartDimensions.IsSurfacePart(p) && p.Kind != PartKind.Fins || p.Top == size
        || p.Bottom == size;

    /// <summary>Keeps kinds together on a mixed shelf, liquid engines before solid ones.</summary>
    private static int Family(PartDefinition p) => (int)p.Kind * 8 + (int)p.Role + (PartDimensions.IsSurfacePart(p) ? 4 : 0);

    /// <summary>0 when a word is found nowhere. Names count for more than descriptions, and beginnings for more than middles.</summary>
    private static int Score(PartDefinition p, string[] words)
    {
        if (words.Length == 0) return 1; int total = 0;
        foreach (string word in words)
        {
            int best = 0; void Look(string? text, int start, int inside)
            {
                for (int at = text?.IndexOf(word, StringComparison.OrdinalIgnoreCase) ?? -1; at >= 0; at =
                    text!.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
                    best = Math.Max(best, at == 0 || !char.IsLetterOrDigit(text![at - 1]) ? start : inside);
            }
            if (Enum.TryParse(word, true, out PartSize size) && Enum.IsDefined(size) && !char.IsDigit(word[0]))
            {
                if (p.Top == size || p.Bottom == size) best = 40;
            }
            else
            {
                Look(p.Name, 100, 60); Look(string.Join(' ', PartFacts.Tags(p)), 80, 0); Look(PartFacts.Synonyms(p), 80, 0);
                Look(PartFacts.Name(PartRules.CategoryOf(p)), 50, 0); Look(p.Manufacturer, 20, 0); if (word.Length > 2) Look(p.Description, 8, 0);
            }
            if (best == 0) return 0; total += best;
        }
        // Typing a name from its beginning means that part and not a longer relative of it.
        return total + (p.Name.StartsWith(string.Join(' ', words), StringComparison.OrdinalIgnoreCase) ? 30 : 0);
    }
}
