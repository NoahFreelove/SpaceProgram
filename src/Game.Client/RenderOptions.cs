using System;
using System.Linq;
using Game.Rendering;

namespace Game.Client;

/// <summary>Command-line choices about how the landscape is drawn, mainly for narrowing down driver trouble.</summary>
/// <param name="With">Parts to draw although integrated graphics go without them by default.</param>
/// <param name="Careful">Cut GPU work into small pieces on any GPU.</param>
internal sealed record RenderOptions(LandscapeFeatures With = LandscapeFeatures.None, LandscapeFeatures Without = LandscapeFeatures.None, bool Careful = false, bool TimeDraws = false, bool SystemGpu = false)
{
    /// <summary>Reads names such as "scatter,tree-shadows".</summary>
    internal static bool TryParse(string list, out LandscapeFeatures features)
    {
        features = LandscapeFeatures.None;
        foreach (string name in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string plain = name.Replace("-", "", StringComparison.Ordinal); var match = Enum.GetNames<LandscapeFeatures>().FirstOrDefault(n => n.Equals(plain, StringComparison.OrdinalIgnoreCase));
            if (match is null) return false; features |= Enum.Parse<LandscapeFeatures>(match);
        }
        return features != LandscapeFeatures.None;
    }
}
