using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Craft;

/// <summary>Parts the player is holding: a new one, a copy, or a branch taken off the craft.</summary>
/// <param name="Parts">The branch, first part first. The first part has no parent.</param>
/// <param name="Before">The craft before the branch was taken off it; null for new parts and copies.</param>
public sealed record HeldBranch(IReadOnlyList<DesignPart> Parts, CraftDesign? Before = null)
{
    public DesignPart First => Parts[0];
    /// <summary>The same parts described from another end, or as they are when that end already comes first.</summary>
    internal HeldBranch From(string id) => id == First.Id ? this : this with { Parts = DesignCompiler.Reroot(Parts, id) ?? Parts };
}

// Taking parts off, holding them and putting them down again. However long the player carries a branch about,
// the whole trip is one step to undo, and cancelling it leaves no trace in the history.
public sealed partial class CraftEditor
{
    private CraftDesign[] _redoBeforeLift = [];

    /// <summary>A new part from the catalogue, ready to be put down. Null when it is not installed.</summary>
    public HeldBranch? Take(string partId) => _parts.Find(partId) is null ? null : new([new(partId, partId)]);

    /// <summary>A copy of a part and everything attached to it. The craft is not changed.</summary>
    public HeldBranch? Copy(string id) => Design.Find(id) is null ? null : new(Loose(Design.Branch(id)));

    /// <summary>Takes a part and everything attached to it off the craft and into the hand.</summary>
    public HeldBranch? Lift(string id)
    {
        if (Design.Find(id) is null) return null;
        var before = Design; var branch = Loose(Design.Branch(id)); var redo = _redo.ToArray();
        Remove(id); _redoBeforeLift = redo;
        return new(branch, before);
    }

    /// <summary>Undoes a <see cref="Lift"/> as though it had never happened. False when nothing was lifted, or the craft has changed since.</summary>
    public bool PutBack(HeldBranch held)
    {
        if (!StillOff(held)) return false;
        Set(held.Before!); _undo.RemoveAt(_undo.Count - 1); _redo.AddRange(_redoBeforeLift); _redoBeforeLift = [];
        return true;
    }

    /// <summary>The held branch turned round so that the end which would touch the craft comes first: its upper end to
    /// hang below something, its lower end to stand on it, and the part it was picked up by to go on a side.</summary>
    public HeldBranch Facing(HeldBranch held, DesignSocket at)
    {
        if (at == DesignSocket.Side) return held;
        var towards = at == DesignSocket.Bottom ? DesignSocket.Top : DesignSocket.Bottom; string end = held.First.Id;
        while (held.Parts.FirstOrDefault(p => p.Parent == end && p.At == towards) is { } next) end = next.Id;
        return held.From(end);
    }

    private HeldBranch Facing(HeldBranch held, Placement where) => where.Parent is null ? held : Facing(held, where.At);

    /// <summary>Why the held branch cannot go somewhere, or null when it can. Cheap enough to call while dragging.</summary>
    public string? Check(HeldBranch held, Placement where)
    {
        var facing = Facing(held, where).Parts; string part = facing[0].Part;
        if (where.Parent is null && Design.Parts.Count == 0 && _parts.Find(part) is { } first && PartDimensions.IsSurfacePart(first))
            return $"{first.Name} needs something to hold on to. Start with a capsule, a probe core or a tank.";
        return Check(part, where) ?? TooMany(facing, where, held.Before is { } before ? Built(before.Parts) : 0);
    }

    /// <summary>The craft as it would be with the held branch put down, for showing what the numbers would become.</summary>
    public CraftDesign? Preview(HeldBranch held, Placement where) =>
        Check(held, where) is null ? StillOff(held) ? Rejoined(held, where) : Joined(Facing(held, where).Parts, where, out _) : null;

    /// <summary>Puts the held branch down. A branch that came off this craft keeps its names and its stages.</summary>
    public EditResult SetDown(HeldBranch held, Placement where)
    {
        if (Check(held, where) is { } why) return Refuse(why);
        if (!StillOff(held)) return Attach(Facing(held, where).Parts, where);
        // Turned round, it hangs from its other end, which is not the part it was picked up by.
        var design = Rejoined(held, where); string id = Facing(held, where).First.Id;
        if (design.Parts.ToHashSet().SetEquals(held.Before!.Parts)) { PutBack(held); return new(true, "", id); }
        _redo.Clear(); _redoBeforeLift = []; Set(design);
        return new(true, "", id);
    }

    private bool StillOff(HeldBranch held) => held.Before is not null && _undo.Count > 0 && ReferenceEquals(_undo[^1], held.Before);

    private CraftDesign Rejoined(HeldBranch held, Placement where)
    {
        var branch = Facing(held, where).Parts; var placed = branch.ToDictionary(p => p.Id, StringComparer.Ordinal);
        placed[branch[0].Id] = Placed(branch[0], where);
        return held.Before! with { Parts = held.Before.Parts.Select(p => placed.GetValueOrDefault(p.Id, p)).ToArray() };
    }

    private static IReadOnlyList<DesignPart> Loose(IReadOnlyList<DesignPart> branch) =>
        branch.Select((p, i) => i == 0 ? p with { Parent = null, At = DesignSocket.Bottom, Angle = 0, Height = 0, Symmetry = 1 } : p).ToArray();
}
