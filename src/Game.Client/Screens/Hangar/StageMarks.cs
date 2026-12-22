using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>One kind of thing a stage does and how many parts do it.</summary>
/// <param name="Kind">Stands for the act and picks the drawing: engine, booster, decoupler, side decoupler, fairing or parachute.</param>
internal readonly record struct StageMark(PartKind Kind, int Parts);

/// <summary>What a stage does, in the drawings, order and words of the flight display, so that a stage means the same on both screens.</summary>
internal static class StageMarks
{
    // What the flight display lists first.
    private static readonly PartKind[] Order =
        [PartKind.Decoupler, PartKind.RadialDecoupler, PartKind.SolidBooster, PartKind.Engine, PartKind.Fairing, PartKind.Parachute];

    /// <param name="items">Every part of the stage with its number of copies.</param>
    internal static IReadOnlyList<StageMark> Of(IEnumerable<(PartDefinition Part, int Copies)> items)
    {
        var acts = items.Where(i => i.Part.IsSeparator || i.Part.HasEngine || i.Part.Fairing is not null || i.Part.Parachute is not null).ToArray();
        // Boosters only get their own drawing when nothing else is lit with them.
        bool solids = acts.Where(i => i.Part.HasEngine).All(i => i.Part.IsSolid);
        PartKind Act(PartDefinition p) => p.Kind == PartKind.RadialDecoupler ? p.Kind : p.IsSeparator ? PartKind.Decoupler
            : p.HasEngine ? solids ? PartKind.SolidBooster : PartKind.Engine : p.Fairing is not null ? PartKind.Fairing : PartKind.Parachute;
        return acts.GroupBy(i => Act(i.Part)).Select(g => new StageMark(g.Key, g.Sum(i => i.Copies))).OrderBy(m => Array.IndexOf(Order, m.Kind)).ToArray();
    }

    /// <summary>What a pilot would call the press.</summary>
    internal static string Name(IReadOnlyList<StageMark> marks)
    {
        bool Does(params PartKind[] kinds) => marks.Any(m => kinds.Contains(m.Kind));
        return Does(PartKind.Decoupler) ? "Separate" : Does(PartKind.RadialDecoupler) ? "Release boosters"
            : Does(PartKind.Engine, PartKind.SolidBooster) ? "Ignition"
            : Does(PartKind.Fairing) ? "Jettison fairing" : Does(PartKind.Parachute) ? "Open parachutes" : "Empty";
    }

    /// <summary>Draws the marks from left to right and returns where they end.</summary>
    internal static float Draw(Canvas canvas, IReadOnlyList<StageMark> marks, Vector2 at, float end, uint ink, uint faint)
    {
        float x = at.X + 8;
        foreach (var mark in marks)
        {
            if (x > end - 8) break;
            PartIcons.Draw(canvas, mark.Kind, new(x, at.Y), 8, ink); x += 13;
            if (mark.Parts > 1) x = canvas.Text(Fonts.Small, new(x, at.Y), $"×{mark.Parts}", faint, new(0, .5f)) + 1;
            x += 14;
        }
        return x - 14;
    }
}
