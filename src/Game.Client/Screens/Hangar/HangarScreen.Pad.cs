using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Ui;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

// Building with a pad. The cross walks over the shelf, the bars and the lists, and just as well from part to part of the craft. With a part in the hand
// it walks from one place where that fits to the next. The left stick moves the hand freely, for everything that has no fixed place.
internal sealed partial class HangarScreen
{
    private const float HandSpeed = 760, Reach = 26; private const double TurnSpeed = 420, SlideSpeed = .9, ZoomNotches = 6, LegendAfter = .3;

    /// <summary>Somewhere in the hall that a step can lead to: a part that can be picked up, or a place for what is in the hand.</summary>
    private readonly record struct HallSpot(string Name, Vec3d At, string? Node = null, SnapPort? Joint = null)
    { internal uint Id { get { uint hash = 2166136261; foreach (char c in Name) hash = (hash ^ c) * 16777619; return hash | 1; } } }

    private readonly List<HallSpot> _spots = []; private Vector2 _hand; private bool _press, _another, _holding, _entered; private double _shoulder, _edge;

    private bool WithPad => _services.Pad.InUse && _services.Ui.ScriptedPointer is null;
    /// <summary>Where the player points: the mouse, or what stands for it with a pad.</summary>
    private Vector2 Pointing => WithPad ? _hand : _services.Ui.Pointer;
    private HallSpot? Aim { get { if (Focus.On && Focus.Loose is null) foreach (var s in _spots) if (s.Id == Focus.Current) return s; return null; } }
    /// <summary>In the hall rather than on a shelf or a list.</summary>
    private bool InHall => Bench.Held is not null || Focus.Loose is not null || Aim is not null;
    public bool PadScrolls => Overlays.Any || _menu is not null;
    public void PadLost() { Panel.Dismiss(); if (!Overlays.Any) Overlays.Push(new HangarMenuOverlay(this)); }

    public void PadDown(PadPress press)
    {
        if (Overlays.PadDown(press) || Panel.PadDown(press)) return;
        bool plain = press.Layer == PadLayer.None, cross = press.Button is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;
        if (_menu is not null) { if (press is { Button: PadButton.East, Repeat: false }) _menu = null; else if (plain) Focus.Take(press); return; }
        if (press.Button is PadButton.LeftBumper or PadButton.RightBumper)
        { if (press.Tap && Bench.Held is null) { Shelf.Turn(press.Button == PadButton.RightBumper ? 1 : -1); Play(HangarCue.Adjust); } return; }
        if (press.Stick) { if (!InHall) Focus.Take(press); return; }
        if (cross && plain) { Focus.Take(press); return; }
        if (press.Repeat && !cross) return;
        switch (press.Chord)
        {
            case { Button: PadButton.South, Layer: PadLayer.Right }: if (Bench.Held is null && Bench.Hovered is { } node) OpenMenu(node); return;
            case { Button: PadButton.South }: if (InHall) { _press = true; _another = !plain; } else if (plain) Focus.Take(press); return;
            case { Button: PadButton.East, Layer: PadLayer.None }: Escape(); return;
            case { Button: PadButton.Start, Layer: PadLayer.None }: Overlays.Push(new HangarMenuOverlay(this)); return;
            case { Button: PadButton.Start, Layer: PadLayer.Right }: if (Design.Parts.Count > 0) Launch(); return;
        }
        if (_services.Pad.Map.ActionFor(press.Chord, PadPlace.Hangar) is { } info) Do(info.Action);
    }

    /// <summary>What the thumbs mean, told the way a mouse would.</summary>
    private HangarPointer ReadPadPointer(double seconds)
    {
        var pad = _services.Pad; if (Overlays.Any || _menu is not null || Panel.Carrying || Typing.On) { _press = false; _shoulder = 0; return new(_hand, OverPanel: true); }
        _shoulder = pad.Layer == PadLayer.None ? 0 : _shoulder + seconds; LookWithPad(pad, seconds);
        var push = pad.Layer == PadLayer.None && InHall ? pad.Main : Vector2.Zero;
        if (push != Vector2.Zero)
        {
            var (min, max) = Hall; Vector2 free = (Focus.Loose ?? _hand) + new Vector2(push.X, -push.Y) * HandSpeed * (float)seconds; _hand = Vector2.Clamp(free, min, max); Focus.Loose = _hand;
            // Pushing on against the edge leads back to the lists.
            _edge = Bench.Held is null && MathF.Abs(free.X - _hand.X) > 0 && MathF.Abs(push.X) > .6f ? _edge + seconds : 0;
            if (_edge > .22) { _edge = 0; Focus.Take(new(push.X > 0 ? PadButton.Right : PadButton.Left)); }
        }
        else if (Focus.Loose is { } loose) _hand = loose;
        else if (Aim is { } aim && Bench.Lens.TryProject(aim.At, out var at)) { _hand = at; KeepAimInView(at, seconds); }
        bool hall = InHall, left = _press && hall; _press &= pad.Held(PadButton.South);
        return new(_hand, left, Shift: _another, OverPanel: !hall, On: Bench.Held is null ? Aim?.Node : null, Joint: Aim?.Joint);
    }

    /// <summary>The part of the window that shows the craft.</summary>
    private (Vector2 Min, Vector2 Max) Hall
    { get { var screen = _services.Ui.Size; return (new(Margin + ShelfPanel.Width + 14, BarHeight + 14), new(screen.X - Margin - CraftPanel.Width - 14, screen.Y - Margin - StripHeight - 40)); } }

    private void LookWithPad(PadInput pad, double seconds)
    {
        var view = pad.View; if (view != Vector2.Zero)
        {
            if (pad.Layer == PadLayer.Left) Bench.Slide(view.Y * SlideSpeed * seconds * Math.Max(3, Bench.Camera.Distance * .7));
            else Bench.Camera.Turn(new Vector2(-view.X, view.Y) * (float)(TurnSpeed * _services.Settings.PadCameraSpeed * seconds), 1, _services.Settings.PadInvertCamera);
        }
        if (pad.Layer == PadLayer.None && pad.Triggers is var pull and not 0) Bench.Zoom(pull * (float)(ZoomNotches * seconds), InHall && Aim is { } aim ? aim.At.Y : null);
    }
    /// <summary>A step may lead past the edge of the view, which then comes along.</summary>
    private void KeepAimInView(Vector2 at, double seconds)
    {
        var (min, max) = Hall; float over = at.Y < min.Y + 30 ? min.Y + 30 - at.Y : at.Y > max.Y - 30 ? max.Y - 30 - at.Y : 0;
        if (over != 0) Bench.Slide(over / Bench.Lens.UnitsPerMetre(Aim!.Value.At) * Math.Min(1, seconds * 9));
    }

    // ---- places to go ---------------------------------------------------------

    /// <summary>Tells the focus what there is in the hall. Comes after the panels, because a part in the hand leaves nothing else to choose.</summary>
    private void OfferHall()
    {
        _spots.Clear(); bool holding = Bench.Held is not null; if (!WithPad) { _holding = holding; return; }
        if (Overlays.Any || _menu is not null || Panel.Choosing) return;
        if (Panel.Carrying) { Focus.Allowed = false; return; }
        if (!_entered) { _entered = true; Shelf.Enter(); }
        var lens = Bench.Lens; if (Bench.Held is { } held) { Focus.Scope("in-hand", true); ListPlaces(held, lens); }
        else foreach (var part in Nearest(Bench.Placed, lens)) _spots.Add(new("part-" + part.Node, part.Middle, part.Node));
        foreach (var spot in _spots) if (lens.TryProject(spot.At, out var at)) Focus.Thing(spot.Name, spot.Id, at, Reach);
        if (holding && !_holding) Start(Bench.Held!, lens);
        _holding = holding;
    }
    /// <summary>One of each, and of copies around the middle the one in front.</summary>
    private static IEnumerable<PlacedPart> Nearest(IEnumerable<PlacedPart> parts, HangarLens lens) =>
        parts.GroupBy(p => p.Node).Select(copies => copies.MinBy(p => (p.Middle - lens.Position).Length));

    private void ListPlaces(HeldBranch held, in HangarLens lens)
    {
        if (Bench.Placed.Count == 0) { _spots.Add(new("floor", Vec3d.UnitY * Math.Max(1.2, Bench.Camera.Height))); return; }
        var eye = lens.Position;
        foreach (var port in Bench.Ports.Where(p => p.Refusal is null).GroupBy(p => (p.Node, p.Socket)).Select(copies => copies.MinBy(p => (p.Position - eye).Length)!))
            _spots.Add(new($"joint-{port.Node}-{port.Socket}", port.Position, Joint: port));
        if (_services.Parts.Find(held.First.Part) is not { } part || !PartRules.CanMountOnSide(part)) return;
        // On a wall: flush with either end and in the middle, on the side that faces the player. Turning the view carries it around.
        Vec3d towards = (-lens.Forward with { Y = 0 }).Normalized(); double tall = PartDimensions.Height(part);
        foreach (var body in Nearest(Bench.Placed, lens))
        {
            if (body.Part.Kind == PartKind.RadialDecoupler || Bench.Editor.Check(held, new(body.Node, DesignSocket.Side)) is not null) continue;
            double height = PartDimensions.Height(body.Part); double[] notches = height - tall > .6 ? [tall / 2, height / 2, height - tall / 2] : [height / 2];
            for (int i = 0; i < notches.Length; i++) _spots.Add(new($"side-{body.Node}-{i}", body.Position + Vec3d.UnitY * notches[i] + towards * PartDimensions.Radius(body.Part)));
        }
    }

    /// <summary>Where a part that has just been taken up most likely wants to go.</summary>
    private void Start(HeldBranch held, in HangarLens lens)
    {
        if (held.Before?.Find(held.First.Id) is { Parent: { } parent } was)
        {
            // Off the craft: it stays where it was, so that putting it down again changes nothing.
            if (was.At == DesignSocket.Side || _spots.All(s => s.Name != $"joint-{parent}-{was.At}")) { Focus.Loose = _hand; Focus.Hold(); return; }
            Focus.Want($"joint-{parent}-{was.At}"); return;
        }
        if (Natural(held) is { } spot) { Focus.Want(spot.Name); if (lens.TryProject(spot.At, out var at)) _hand = at; }
        else { var (min, max) = Hall; _hand = (min + max) / 2; Focus.Loose = _hand; Focus.Hold(); }
    }
    private HallSpot? Natural(HeldBranch held)
    {
        if (_spots.Count == 0 || _services.Parts.Find(held.First.Part) is not { } part) return null;
        double Low(HallSpot s) => s.At.Y; string last = Bench.LastPlaced ?? "";
        var joints = _spots.Where(s => s.Joint is not null).ToArray(); bool upward = PartRules.CategoryOf(part) is PartCategory.Command or PartCategory.Recovery or PartCategory.Aerodynamics;
        if (joints.FirstOrDefault(s => s.Joint!.Node == last && s.Joint.Socket == DesignSocket.Side) is { Joint: not null } separator) return separator;
        var ends = joints.Where(s => s.Joint!.Socket == (upward ? DesignSocket.Top : DesignSocket.Bottom)).ToArray(); if (ends.Length == 0) ends = joints;
        if (ends.Length > 0) return ends.FirstOrDefault(s => s.Joint!.Node == last) is { Joint: not null } next ? next : upward ? ends.MaxBy(Low) : ends.MinBy(Low);
        var walls = _spots.Where(s => s.Name.StartsWith("side-", StringComparison.Ordinal)).ToArray(); if (walls.Length == 0) return _spots[0];
        if (part.Kind is PartKind.Fins or PartKind.LandingLeg) return walls.MinBy(Low);
        if (part.Kind is PartKind.Parachute or PartKind.Rcs) return walls.MaxBy(Low);
        var near = walls.Where(s => s.Name.StartsWith($"side-{last}-", StringComparison.Ordinal)).DefaultIfEmpty(walls[0]).ToArray(); return near[near.Length / 2];
    }

    // ---- words ---------------------------------------------------------------------

    private void DrawPadHints(Vector2 middle)
    {
        string S(PadButton b) => PadGlyphs.Of(b); var keys = _services.Keys; string left = S(PadButton.LeftBumper) + "+"; List<(string, string)> hints = [];
        if (Panel.Carrying) hints.AddRange([(PadGlyphs.Pad(StickWay.Along), "Move"), (S(PadButton.South), "Put it here"), (S(PadButton.East), "Leave it")]);
        else if (Bench.Held is not null)
        {
            bool side = Bench.Snap.Where is { At: DesignSocket.Side, Parent: not null };
            hints.AddRange([(S(PadButton.South), Bench.Snap.Fits ? "Attach" : "Put down"), (S(PadButton.East), Bench.HoldingLifted ? "Put it back" : "Never mind")]);
            if (_spots.Count > 1) hints.Add((PadGlyphs.Pad(), "Next place")); if (side) hints.Add((left + PadGlyphs.Pad(), "Adjust")); hints.Add((PadGlyphs.Main(), "Move"));
            if (side && !Bench.OnSideSeparator) hints.Add((keys.NameOf(GameAction.HangarSymmetry), "Copies"));
        }
        else if (Aim is not null || Focus.Loose is not null && Bench.Hovered is not null)
            hints.AddRange([(S(PadButton.South), "Pick up"), (left + S(PadButton.South), "Copy"), (S(PadButton.RightBumper) + "+" + S(PadButton.South), "More"), (PadGlyphs.View(), "Look")]);
        else if (Focus.Loose is not null) hints.AddRange([(PadGlyphs.Pad(), "Back to the lists"), (PadGlyphs.View(), "Look")]);
        else hints.AddRange([(S(PadButton.South), Focus.CurrentName?.StartsWith("card-", StringComparison.Ordinal) == true ? "Take" : "Choose"), (S(PadButton.LeftBumper) + S(PadButton.RightBumper), "Shelves"),
            (PadGlyphs.View(), "Look"), (S(PadButton.RightTrigger), "Closer"), (S(PadButton.Start), "Menu")]);
        var (min, max) = Hall; while (hints.Count > 2 && PadBar.Width(hints) > max.X - min.X) hints.RemoveAt(hints.Count - 1);
        PadBar.Draw(Canvas.Background, middle, hints);
    }

    private void DrawPadMarks(Vector2 screen)
    {
        if (!WithPad || Overlays.Any || _menu is not null) return;
        if (Focus.Loose is { } at) PadPointer.Draw(Canvas.Background, at, _press);
        if (_shoulder < LegendAfter) return;
        bool right = _services.Pad.Layer == PadLayer.Right, holding = Bench.Held is not null; string S(PadButton b) => PadGlyphs.Of(b);
        PadLegend.Draw(_services.Pad, PadPlace.Hangar, screen, (float)Math.Min(1, (_shoulder - LegendAfter) / .12), [], right ? "The craft" : "Fine work", b => (b, right) switch
        {
            (PadButton.South, false) => holding ? "Attach, keep one" : "Copy", (PadButton.South, true) => holding ? "" : "More", _ => null,
        }, right ? [(S(PadButton.Start), "Launch")] : [(PadGlyphs.View(StickWay.Along), "Move the view"), (S(PadButton.Start), PadLegend.Short(GameAction.HangarSave)), (S(PadButton.Back), PadLegend.Short(GameAction.HangarNew))]);
    }
}
