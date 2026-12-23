using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>Something happened that deserves a sound.</summary>
internal enum HangarCue { Pick, Snap, Place, Reject, Discard, PutBack, Undo, Adjust }

/// <summary>The mouse for one frame, in design units. Tests and capture scenes make these up.</summary>
/// <param name="OverPanel">On the interface rather than in the hall.</param>
/// <param name="OverBin">On the part of the interface that takes parts back.</param>
/// <param name="On">The very part that is meant, whatever stands in front of it. A pad walks from part to part.</param>
/// <param name="Joint">The same for a place to put one.</param>
internal readonly record struct HangarPointer(Vector2 At, bool Left = false, bool Right = false, bool Middle = false, float Wheel = 0,
    bool Shift = false, bool Alt = false, bool OverPanel = false, bool OverBin = false,
    string? On = null, SnapPort? Joint = null);

/// <summary>
/// The assembly bench: a craft, a hand and a camera. It turns pointer movement into edits and knows nothing about
/// ImGui or OpenGL, so a rocket can be built from nothing by a script. Hall axes: metres, floor at y = 0, +Y up.
/// </summary>
/// <remarks>Files: this one follows the pointer; HangarBench.Craft keeps the poses of what is standing in the hall.</remarks>
internal sealed partial class HangarBench
{
    internal static readonly int[] Symmetries = [1, 2, 3, 4, 6, 8];
    private const float DragStart = 5;
    private enum Grip { None, Pressed, Turning, Sliding }

    private readonly IPartSource _parts; private readonly Ground? _home;
    private HangarPointer _last; private Grip _left, _right; private Vector2 _pressedAt; private string? _pressedOn;
    private bool _carriedByDrag, _startedOverBin; private (Placement Where, string? Instance, Vector2 At)? _pinned;
    private readonly Dictionary<DesignSocket, HeldModel> _models = [];

    /// <param name="home">Where craft are launched from; ordinary Terra when not given.</param>
    internal HangarBench(IPartSource parts, CraftDesign? design = null, Ground? home = null)
    {
        _parts = parts; _home = home; Editor = Edits(design); Rebuild(); FrameAll();
    }
    private CraftEditor Edits(CraftDesign? design) => _home is { } home ? new(_parts, design, home.Gravity, home.Air) : new(_parts, design);

    internal CraftEditor Editor { get; private set; }
    internal HangarCamera Camera { get; } = new();
    internal Vector2 Screen { get; set; } = new(1600, 900);
    internal HangarLens Lens => Camera.Lens(Screen);
    internal int Symmetry { get; set; } = 1;
    internal bool AngleSnap { get; set; } = true;
    internal float Sensitivity { get; set; } = 1;
    internal bool InvertCamera { get; set; }

    internal HeldBranch? Held { get; private set; }
    /// <summary>Whether what is held came off this craft rather than out of the catalogue.</summary>
    internal bool HoldingLifted => Held?.Before is not null;
    internal SnapResult Snap { get; private set; } = SnapResult.Nothing;
    internal IReadOnlyList<SnapPort> Ports { get; private set; } = [];
    /// <summary>Whether what is held would hang from a side separator, which has one face and brings what it holds along for each of its copies.</summary>
    internal bool OnSideSeparator => Snap.Where is { At: DesignSocket.Side, Parent: { } on } && Editor.Design.Find(on) is { } node && _parts.Find(node.Part)?.Kind == PartKind.RadialDecoupler;
    /// <summary>Node under the pointer while the hand is empty.</summary>
    internal string? Hovered { get; private set; }

    /// <summary>Length of the longest part put down last, metres.</summary>
    internal double LastPlacedSize { get; private set; }
    /// <summary>Its node.</summary>
    internal string? LastPlaced { get; private set; }

    internal event Action<HangarCue>? Cue;
    /// <summary>Something to tell the player in words. True for a complaint.</summary>
    internal event Action<string, bool>? Said;
    internal event Action<string>? MenuRequested;

    // ---- the pointer -----------------------------------------------------

    internal void Update(in HangarPointer pointer, double seconds)
    {
        var lens = Lens; Vector2 moved = pointer.At - _last.At; bool pressed = pointer.Left && !_last.Left, released = !pointer.Left && _last.Left;
        if (!pointer.OverBin) _startedOverBin = false;
        if (pressed) Press(pointer, lens);
        if (_left == Grip.Pressed && Vector2.Distance(pointer.At, _pressedAt) > DragStart) StartDrag(pointer);
        if (_left == Grip.Turning) Camera.Turn(moved, Sensitivity, InvertCamera);
        if (released) Release(pointer);
        LookAround(pointer, moved, lens);
        KeepInView(); Camera.Update(seconds, Screen); Rise(seconds);
        lens = Lens; Find(pointer, lens); Follow(pointer, lens, seconds);
        _last = pointer;
    }

    private void Press(in HangarPointer pointer, in HangarLens lens)
    {
        _left = Grip.None; if (pointer.OverPanel && !(Held is not null && pointer.OverBin)) return;
        if (Held is not null) { _carriedByDrag = false; Find(pointer, lens); PutDown(pointer); return; }
        _pressedAt = pointer.At; _pressedOn = pointer.On ?? Pick(pointer.At, lens); _left = _pressedOn is null ? Grip.Turning : Grip.Pressed;
    }
    private void StartDrag(in HangarPointer pointer)
    {
        _left = Grip.None; PickUp(_pressedOn!, pointer.Shift || pointer.Alt); _carriedByDrag = Held is not null;
    }
    private void Release(in HangarPointer pointer)
    {
        var grip = _left; _left = Grip.None;
        if (grip == Grip.Pressed) PickUp(_pressedOn!, pointer.Shift || pointer.Alt);
        // Letting go of a drag puts the part down where it fits; anywhere else it stays in the hand.
        else if (_carriedByDrag && Held is not null && (Snap.Fits || pointer.OverBin && !_startedOverBin)) PutDown(pointer);
        _carriedByDrag = _startedOverBin = false;
    }

    private void LookAround(in HangarPointer pointer, Vector2 moved, in HangarLens lens)
    {
        bool turning = pointer.Right || pointer.Middle, started = turning && !(_last.Right || _last.Middle);
        if (started) { _right = pointer.OverPanel ? Grip.None : pointer.Middle || pointer.Shift ? Grip.Sliding : Grip.Pressed; _pressedAt = pointer.At; }
        if (_right == Grip.Pressed && turning && Vector2.Distance(pointer.At, _pressedAt) > DragStart) _right = Grip.Turning;
        if (_right == Grip.Turning) Camera.Turn(moved, Sensitivity, InvertCamera);
        if (_right == Grip.Sliding) Slide(moved.Y / lens.UnitsPerMetre(Vec3d.UnitY * Camera.Height));
        if (!turning && _right != Grip.None) { if (_right == Grip.Pressed) RightClick(pointer, lens); _right = Grip.None; }
        if (pointer.Wheel == 0 || pointer.OverPanel) return;
        if (pointer.Shift) { Slide(pointer.Wheel * Camera.Distance * .08); return; }
        Camera.Zoom(pointer.Wheel, PartPicking.OnFacingPlane(lens.Through(pointer.At), Vec3d.UnitY * Camera.Height, lens.Forward).Y, Ceiling);
        _viewChosen = !ShowsAll;
    }
    private void RightClick(in HangarPointer pointer, in HangarLens lens)
    {
        if (Held is not null) { Cancel(); return; }
        if (Pick(pointer.At, lens) is { } node) MenuRequested?.Invoke(node);
    }

    /// <summary>Node of the nearest part under a point of the window.</summary>
    internal string? Pick(Vector2 at, in HangarLens lens)
    {
        var view = lens; return PartPicking.Nearest(Placed, lens.Through(at), p => 4 / view.UnitsPerMetre(p))?.Part.Node;
    }

    // ---- the hand --------------------------------------------------------

    /// <summary>Takes a new part from the catalogue. The button may still be down, so that it can also be dragged out.</summary>
    internal void Take(string partId)
    {
        if (Held is not null) Cancel();
        if (Editor.Take(partId) is not { } held) return;
        Hold(held); _carriedByDrag = _startedOverBin = true; Cue?.Invoke(HangarCue.Pick);
    }

    /// <summary>Takes a part off the craft with everything attached to it, or a copy of the same.</summary>
    internal void PickUp(string node, bool copy = false)
    {
        if (Held is not null) return;
        if (Editor.Design.Find(node) is { Symmetry: > 1 } part) Symmetry = part.Symmetry;
        if ((copy ? Editor.Copy(node) : Editor.Lift(node)) is not { } held) return;
        if (!copy) Rebuild();
        Hold(held); Cue?.Invoke(HangarCue.Pick);
    }

    private void Hold(HeldBranch held)
    {
        Held = held; _models.Clear(); _pinned = null; _floating = null; Snap = SnapResult.Nothing; Hovered = null; ListPorts();
    }
    private void Release() { Held = null; _models.Clear(); _pinned = null; _floating = null; Snap = SnapResult.Nothing; _preview = null; ListPorts(); }

    private void PutDown(in HangarPointer pointer)
    {
        if (Held is not { } held) return;
        if (pointer.OverBin) { Discard(); return; }
        if (Snap.Fits)
        {
            var result = Editor.SetDown(held, Snap.Where!); if (!result.Ok) { Complain(result.Message); return; }
            var again = pointer.Shift && Snap.Where!.Parent is not null ? Editor.Copy(result.Id!) : null;
            Vec3d from = Snap.Where!.At switch { DesignSocket.Bottom => -Vec3d.UnitY, DesignSocket.Top => Vec3d.UnitY, _ => Vec3d.UnitX };
            Release(); Rebuild(); Settle(result.Id!, from); LastPlaced = result.Id; LastPlacedSize = held.Parts.Max(p => _parts.Find(p.Part) is { } part ? PartDimensions.Height(part) : 0);
            Cue?.Invoke(HangarCue.Place);
            if (again is not null) Hold(again);
        }
        else if (Snap.Refusal is { } why) Complain(why);
        else if (Editor.Design.Parts.Count == 0 || NearCraft(pointer.At))
            Complain("Nothing to attach to here. Bring it to a lit joint, or to the side of a tank.");
        else Discard();
    }
    private void Complain(string why) { Cue?.Invoke(HangarCue.Reject); Said?.Invoke(why, true); }

    /// <summary>Puts a lifted part back where it was, or a new one back on its shelf.</summary>
    internal void Cancel()
    {
        if (Held is not { } held) return;
        bool back = Editor.PutBack(held); Release(); if (back) Rebuild(); Cue?.Invoke(HangarCue.PutBack);
    }

    /// <summary>Throws away what is held or, with an empty hand, the part under the pointer.</summary>
    internal void Discard()
    {
        if (Held is null) { if (Hovered is null) return; if (Editor.Lift(Hovered) is not { } lifted) return; Held = lifted; Rebuild(); }
        var held = Held!;
        bool lost = held.Before is not null; string name = _parts.Find(held.First.Part)?.Name ?? held.First.Part; int more = held.Parts.Count - 1;
        Release();
        Cue?.Invoke(HangarCue.Discard);
        if (lost) Said?.Invoke($"{name}{(more > 0 ? $" and {more} more" : "")} removed. Undo brings {(more > 0 ? "them" : "it")} back.", false);
    }

    /// <summary>Takes a part and everything attached to it off the craft for good.</summary>
    internal void Remove(string node) { if (Held is not null) Cancel(); Hovered = node; Discard(); }

    /// <summary>Takes out what is not installed, so that the rest can be worked on.</summary>
    internal void TakeOutMissing()
    {
        int parts = Editor.Design.Parts.Count, gone = Editor.Missing.Count; if (!Edit(e => e.TakeOutMissing()).Ok) return; int more = parts - gone - Editor.Design.Parts.Count; FrameAll();
        Said?.Invoke($"{(gone == 1 ? "One part that is" : $"{gone} parts that are")} not installed taken out{(more > 0 ? $", and {more} more that fit nowhere without {(gone == 1 ? "it" : "them")}" : "")}. Undo brings {(gone + more == 1 ? "it" : "them")} back.", false);
    }

    internal void CycleSymmetry(int step) => SetSymmetry(Symmetries[(Array.IndexOf(Symmetries, Symmetry) + step + Symmetries.Length) % Symmetries.Length]);
    internal void SetSymmetry(int copies)
    {
        if (OnSideSeparator) { Complain("What hangs here is there as often as its separator. Choose copies of the separator instead."); return; }
        Symmetry = copies;
        if (_pinned is { } pin) _pinned = pin with { Where = pin.Where with { Symmetry = Symmetry } };
        Cue?.Invoke(HangarCue.Adjust);
    }

    /// <summary>Moves what is about to be placed by one notch around and along its parent; false when that means nothing here.
    /// The placement then holds still until the pointer moves away.</summary>
    internal bool Nudge(int around, int along)
    {
        if (Held is null || Snap.Where is not { At: DesignSocket.Side } where || Editor.Design.Find(where.Parent) is not { } parent
            || _parts.Find(parent.Part) is not { } body)
            return false;
        if (around != 0 && body.Kind == PartKind.RadialDecoupler) { Complain("What hangs here faces away from its separator. Move the separator to turn it."); return true; }
        double step = AngleSnap ? PartSnapping.AngleStep : 1, rise = AngleSnap ? PartSnapping.HeightStep : .02;
        double height = body.Kind == PartKind.RadialDecoupler ? where.Height + along * rise
            : Math.Clamp(where.Height + along * rise, 0, PartDimensions.Height(body));
        _pinned = (where with { Angle = (where.Angle + around * step + 360) % 360, Height = Math.Round(height, 4) }, Snap.Instance, _last.At);
        Cue?.Invoke(HangarCue.Adjust); return true;
    }

    internal bool Undo() => Step(held => Editor.PutBack(held) || Editor.Undo(), Editor.Undo);
    internal bool Redo() => Held is null && Step(_ => false, Editor.Redo);
    private bool Step(Func<HeldBranch, bool> holding, Func<bool> empty)
    {
        bool lifted = HoldingLifted, done = lifted ? holding(Held!) : empty(); if (!done) return false;
        if (lifted) Release(); Rebuild(); Cue?.Invoke(HangarCue.Undo); return true;
    }

    /// <summary>Runs an edit that did not come from the hand, such as one from the staging list.</summary>
    internal EditResult Edit(Func<CraftEditor, EditResult> edit)
    {
        if (Held is not null) Cancel();
        var result = edit(Editor); if (result.Ok) { Rebuild(); Cue?.Invoke(HangarCue.Adjust); } else Complain(result.Message);
        return result;
    }

    /// <summary>Starts work on another design, with a fresh history.</summary>
    internal void Load(CraftDesign design) { if (Held is not null) Release(); Editor = Edits(design); Placed = []; Lift = 0; Rebuild(); FrameAll(); }

    // ---- finding a place -------------------------------------------------

    /// <summary>Held parts as they would face a socket.</summary>
    private HeldModel Model(DesignSocket at)
    {
        if (Editor.Design.Parts.Count == 0) at = DesignSocket.Side;
        if (!_models.TryGetValue(at, out var model)) _models[at] = model = new(Editor.Facing(Held!, at), _parts);
        return model;
    }

    private void ListPorts()
    {
        Ports = []; if (Held is not { } held || Placed.Count == 0) return;
        var ports = new List<SnapPort>(); var lift = Vec3d.UnitY * Lift; var refusals = new Dictionary<(string, DesignSocket), string?>();
        string? Refusal(string node, DesignSocket socket) => refusals.TryGetValue((node, socket), out string? known) ? known
            : refusals[(node, socket)] = Editor.Check(held, new(node, socket));
        foreach (var p in Editor.OpenPorts())
            ports.Add(new(p.PartId, p.InstanceId, p.Socket, PartRules.Diameter(p.Size) / 2, p.Position + lift, p.Outward,
                Refusal(p.PartId, p.Socket)));
        foreach (var p in Placed)
            if (p.Part.Kind == PartKind.RadialDecoupler && !Editor.Design.Parts.Any(c => c.Parent == p.Node))
                ports.Add(new(p.Node, p.Instance, DesignSocket.Side, PartDimensions.Height(p.Part) / 2,
                    p.ToHall(new(.05, PartDimensions.Height(p.Part) / 2, 0)), p.Orientation.Rotate(Vec3d.UnitX), Refusal(p.Node, DesignSocket.Side)));
        Ports = ports;
    }

    private void Find(in HangarPointer pointer, in HangarLens lens)
    {
        if (Held is null)
        {
            Hovered = pointer.OverPanel || _left == Grip.Turning || _right is Grip.Turning or Grip.Sliding ? null : pointer.On ?? Pick(pointer.At, lens); return;
        }
        var before = Snap; Snap = pointer.OverPanel ? SnapResult.Nothing : Search(pointer.At, lens, pointer.Joint);
        if (Snap.Fits && (before.Where?.Parent, before.Where?.At, before.Instance, before.Fits) != (Snap.Where!.Parent, Snap.Where.At, Snap.Instance,
            true))
            Cue?.Invoke(HangarCue.Snap);
    }

    private SnapResult Search(Vector2 at, in HangarLens lens, SnapPort? joint = null)
    {
        var held = Held!; SnapResult Result(Placement where, string? instance) => new(where, Editor.Check(held, where), instance);
        if (Editor.Design.Parts.Count == 0) return Result(new(null), null);
        if (_pinned is { } pin) { if (Vector2.Distance(pin.At, at) < 14) return Result(pin.Where, pin.Instance); _pinned = null; }

        var first = _parts.Find(held.First.Part)!; bool stacks = PartRules.CanStack(first), hangs = PartRules.CanMountOnSide(first);
        var ray = lens.Through(at); var view = lens; double Reach(SnapPort p) => Model(p.Socket).Reach(p.Socket);
        var (port, distance) = PartSnapping.NearestPort(Ports, true, Reach, lens, at);
        if (joint is not null && Ports.FirstOrDefault(p => p.Instance == joint.Instance && p.Socket == joint.Socket) is { } meant)
            return meant.Socket != DesignSocket.Side ? Result(new(meant.Node, meant.Socket), meant.Instance) : OnSeparator(meant, ray, view, Result);
        float near = port is null ? 0 : (float)Math.Clamp(Model(port.Socket).Radius * lens.UnitsPerMetre(port.Position), 26, 90);
        // A tank fits both a joint and a wall; close to a joint the joint is what was meant.
        if (port is not null && distance < (hangs && stacks && port.Socket != DesignSocket.Side ? Math.Min(near, 34) : near + 14))
            return port.Socket != DesignSocket.Side ? Result(new(port.Node, port.Socket), port.Instance) : OnSeparator(port, ray, view, Result);

        if (hangs && PartSnapping.Wall(Placed, ray, PartDimensions.StandOff(first)
            + PartDimensions.FoldedDepth(first) * (PartBounds.IsBox(first) ? 1 : 0)
                + 24 / lens.UnitsPerMetre(Vec3d.UnitY * Camera.Height)) is { } wall)
            return Result(PartSnapping.OnWall(wall.Body, wall.Point, first, Symmetry, AngleSnap, Pull(view, wall.Point)), wall.Body.Instance);

        var (wrong, off) = PartSnapping.NearestPort(Ports, false, Reach, lens, at);
        if (wrong is not null && off < 30) return new(new(wrong.Node, wrong.Socket), wrong.Refusal, wrong.Instance);
        // Pointing at something that takes no side parts, or holding something that never hangs on a side.
        if (PartPicking.Nearest(Placed, ray)?.Part is { } body && Editor.Check(held, new(body.Node, DesignSocket.Side)) is { } why)
            return new(null, why, body.Instance);
        return SnapResult.Nothing;
    }
    private static double Pull(in HangarLens lens, in Vec3d at) => Math.Max(.06, 11 / lens.UnitsPerMetre(at));

    private SnapResult OnSeparator(SnapPort port, in Ray ray, in HangarLens lens, Func<Placement, string?, SnapResult> result)
    {
        var separator = Placed.First(p => p.Instance == port.Instance); var model = Model(DesignSocket.Side);
        Vec3d pointer = PartPicking.OnFacingPlane(ray, port.Position + port.Outward * model.Reach(DesignSocket.Side), lens.Forward);
        double floor = Placed.Where(p => !PartBounds.IsBox(p.Part)).Min(p => p.Position.Y);
        return result(PartSnapping.OnSeparator(separator, pointer, model.First, floor, AngleSnap, Pull(lens, pointer)), port.Instance);
    }

    /// <summary>Whether a point of the window is on the craft or a near miss, where letting go should not lose the part.</summary>
    internal bool NearCraft(Vector2 at)
    {
        var lens = Lens;
        foreach (var part in Placed)
        {
            if (!lens.TryProject(part.Position, out var a) || !lens.TryProject(part.ToHall(Vec3d.UnitY * PartDimensions.Height(part.Part)),
                out var b))
                continue;
            if (PartSnapping.DistanceToSegment(at, a, b) < 70 + PartBounds.Reach(part.Part) * .5 * lens.UnitsPerMetre(part.Position)) return true;
        }
        return false;
    }
}
