using System.Collections.Generic;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>A stage as it lies on the screen. The list is drawn like the rocket: the stage that fires first is at the bottom.</summary>
internal readonly record struct StageCard(int Index, float Top, float Bottom);

/// <summary>Where a dragged part or stage would land.</summary>
/// <param name="Between">True for a stage of its own in front of <paramref name="Index"/>, false for joining it.</param>
internal readonly record struct StageDrop(int Index, bool Between)
{
    private const float Edge = 9;

    /// <param name="cards">From the top of the screen down.</param>
    /// <param name="joins">Whether the dragged thing can join a stage; whole stages only go between others.</param>
    internal static StageDrop? Find(IReadOnlyList<StageCard> cards, float y, bool joins)
    {
        if (cards.Count == 0) return null;
        foreach (var card in cards)
        {
            float edge = joins ? Edge : (card.Bottom - card.Top) / 2;
            if (y < card.Top + edge) return new(card.Index + 1, true);
            if (y < card.Bottom - edge) return new(card.Index, false);
        }
        return new(0, true);
    }

    internal EditResult Apply(CraftEditor editor, string part) => Between ? editor.InsertStage(part, Index) : editor.MoveToStage(part, Index);
    /// <summary>Null when the stage would stay where it is.</summary>
    internal EditResult? Apply(CraftEditor editor, int stage)
    {
        int to = Index > stage ? Index - 1 : Index; return to == stage ? null : editor.MoveStage(stage, to);
    }
}
