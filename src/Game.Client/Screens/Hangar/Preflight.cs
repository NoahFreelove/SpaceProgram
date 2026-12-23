using System.Collections.Generic;
using System.Linq;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>What somebody should read before the doors open.</summary>
/// <param name="Blocks">It cannot go like this. Everything else is the player's decision.</param>
internal sealed record PreflightNote(string Text, bool Blocks, string? PartId = null);

/// <summary>Decides whether a craft may roll out, and what to say about it.</summary>
internal static class Preflight
{
    // Remarks worth stopping for. The other ones are visible in the hangar all the time and would only be in the way here.
    private static readonly string[] Serious = ["no-parachute", "unstable"];

    /// <summary>Notes in the order they matter; empty when there is nothing to think about.</summary>
    internal static IReadOnlyList<PreflightNote> Check(CraftDesign design, CompiledDesign compiled, CraftStats? stats, IPartSource parts, HangarRequest request)
    {
        var notes = new List<PreflightNote>();
        foreach (var issue in compiled.Issues.Where(i => i.Severity == IssueSeverity.Error)) notes.Add(new(issue.Message, true, issue.PartId));
        foreach (var group in design.Parts.GroupBy(p => p.Part))
        {
            if (parts.Find(group.Key) is not { } part || request.Allows(part) is not { Available: false } answer) continue;
            notes.Add(new($"{part.Name}: {answer.Why ?? "not available yet."}", true, group.First().Id));
        }
        if (request.Funds is { } funds && request.CostOf(stats) > funds)
            notes.Add(new($"This craft costs {PartFacts.Money(request.CostOf(stats))} and there is {PartFacts.Money(funds)} to spend.", true));
        // The sandbox has not said yet where it flies, and the weight is another one elsewhere. The start screen has a word about that.
        foreach (var issue in compiled.Issues.Where(i => (i.Severity == IssueSeverity.Warning || Serious.Contains(i.Code)) && (i.Code != "too-heavy" || request.Launch is not null)).OrderByDescending(i => i.Severity))
            notes.Add(new(issue.Message, false, issue.PartId));
        return notes;
    }
}
