using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

// What stands in the hall: poses of the craft, of the held parts, and the small movements that make placing feel solid.
internal sealed partial class HangarBench
{
    private const double SettleSeconds = .45;
    private readonly Dictionary<string, (double Age, Vec3d From)> _settling = new(StringComparer.Ordinal);
    private (Vec3d Position, QuatD Orientation)? _floating;
    private double _lift;
    private (Placement Where, CraftDesign Design, CraftStats? Stats)? _preview;

    /// <summary>Every installed part, symmetry copies included.</summary>
    internal IReadOnlyList<PlacedPart> Placed { get; private set; } = [];
    /// <summary>How far the craft hangs above its resting height, metres. It is hoisted to make room for something to go underneath.</summary>
    internal double Lift { get => _lift; private set => _lift = value; }
    internal double TopOfCraft => Placed.Count == 0 ? 0 : Placed.Max(p => p.Position.Y + PartDimensions.Height(p.Part));
    internal double RadiusOfCraft => Placed.Count == 0 ? 0 : Placed.Max(p => Math.Sqrt(p.Middle.X * p.Middle.X + p.Middle.Z * p.Middle.Z) + PartBounds.Reach(p.Part) * (PartBounds.IsBox(p.Part) ? 1 : 0) + (PartBounds.IsBox(p.Part) ? 0 : PartDimensions.Radius(p.Part)));
    private double Ceiling => TopOfCraft + 4;

    /// <summary>Reads the poses again after an edit. Parts that were there before do not move; the hoist then lowers the craft.</summary>
    private void Rebuild()
    {
        var before = Placed; var next = HeldModel.PlacedParts(Editor.Compiled); _preview = null;
        if (next.Count > 0 && before.Count > 0)
        {
            var known = before.ToDictionary(p => p.Instance, StringComparer.Ordinal);
            foreach (var p in next) if (known.TryGetValue(p.Instance, out var old)) { Lift = old.Position.Y - p.Position.Y; break; }
        }
        var lift = Vec3d.UnitY * Lift; Placed = next.Select(p => p with { Position = p.Position + lift }).ToArray();
        if (Hovered is not null && Editor.Design.Find(Hovered) is null) Hovered = null;
        ListPorts();
    }

    /// <summary>Room wanted below the craft: enough for the held stack to be offered up from underneath.</summary>
    private double Clearance()
    {
        if (Held is null || !Ports.Any(p => p.Socket == DesignSocket.Bottom && p.Refusal is null)) return 0;
        // Only the lowest joint needs the space; one further up already has it.
        var low = Ports.Where(p => p.Socket == DesignSocket.Bottom && p.Refusal is null).MinBy(p => p.Position.Y)!;
        return Math.Max(0, 2 * Model(DesignSocket.Bottom).Reach(DesignSocket.Bottom) + .3 - (low.Position.Y - Lift));
    }

    private void Rise(double seconds)
    {
        foreach (var (node, s) in _settling.ToArray()) if (s.Age + seconds > SettleSeconds) _settling.Remove(node); else _settling[node] = s with { Age = s.Age + seconds };
        if (Placed.Count == 0) { Lift = 0; return; }
        double target = Clearance(), step = (target - Lift) * (1 - Math.Exp(-seconds * 11)); if (Math.Abs(target - Lift) < 1e-4) step = target - Lift;
        if (step == 0) return;
        var up = Vec3d.UnitY * step; Lift += step; Placed = Placed.Select(p => p with { Position = p.Position + up }).ToArray();
        Ports = Ports.Select(p => p with { Position = p.Position + up }).ToArray();
    }

    private void Settle(string node, Vec3d from) => _settling[node] = (0, from);
    /// <summary>Offset of a part that has just been fixed on: a quick spring into place. <paramref name="glow"/> fades from 1.</summary>
    internal Vec3d Settling(PlacedPart part, out float glow)
    {
        glow = 0; if (_settling.Count == 0) return Vec3d.Zero;
        for (var p = Editor.Design.Find(part.Node); p is not null; p = Editor.Design.Find(p.Parent))
            if (_settling.TryGetValue(p.Id, out var s))
            {
                double size = Math.Min(.16, .05 + .02 * PartBounds.Reach(part.Part)); glow = (float)Math.Pow(1 - s.Age / SettleSeconds, 2);
                Vec3d axis = s.From == Vec3d.UnitX ? part.Orientation.Rotate(s.From) : s.From;
                return axis * (size * Math.Exp(-s.Age * 13) * Math.Cos(s.Age * 34));
            }
        return Vec3d.Zero;
    }

    // ---- what is held ----------------------------------------------------

    /// <summary>Held parts where they should be drawn now. Copies made by symmetry are included once it has a place.</summary>
    internal IReadOnlyList<PlacedPart> HeldParts { get; private set; } = [];

    private void Follow(in HangarPointer pointer, in HangarLens lens, double seconds)
    {
        if (Held is null) { HeldParts = []; return; }
        var model = Model(Snap.Where?.At ?? DesignSocket.Side); IReadOnlyList<PartPose> joints = Snap.Where is { } where ? model.Joints(Placed, where, Snap.Instance) : [];
        var (position, orientation) = joints.Count > 0 ? (joints[0].Position, joints[0].Orientation) : Floating(model, pointer.At, lens);
        double k = 1 - Math.Exp(-seconds * (joints.Count > 0 ? 34 : 26));
        if (_floating is { } now) { position = Vec3d.Lerp(now.Position, position, k); orientation = QuatD.Slerp(now.Orientation, orientation, k); }
        _floating = (position, orientation);
        HeldParts = model.At(position, orientation).Concat(joints.Skip(1).SelectMany(j => model.At(j.Position, j.Orientation))).ToArray();
    }

    /// <summary>Loose parts hang from the pointer, in front of the craft so that they never disappear into it.</summary>
    private (Vec3d Position, QuatD Orientation) Floating(HeldModel model, Vector2 at, in HangarLens lens)
    {
        double front = Math.Min(RadiusOfCraft + model.Radius + .3, Camera.Distance * .45);
        Vec3d flat = (lens.Forward with { Y = 0 }).Normalized(), plane = Vec3d.UnitY * Camera.Height - flat * front;
        Vec3d centre = PartPicking.OnFacingPlane(lens.Through(at), plane, lens.Forward);
        // Things that hang on a wall show their profile rather than their back.
        var turn = PartBounds.IsBox(model.First) ? QuatD.FromAxisAngle(Vec3d.UnitY, Math.Atan2(-(lens.Right.Z - flat.Z * .7), lens.Right.X - flat.X * .7)) : QuatD.Identity;
        centre = centre with { Y = Math.Max(centre.Y, (model.High - model.Low) / 2 + .02) };
        return (centre - turn.Rotate(model.Middle), turn);
    }

    /// <summary>What the numbers would become if the held parts were put down here; null when there is nothing to foresee.</summary>
    internal CraftStats? Foreseen
    {
        get
        {
            if (Held is null || !Snap.Fits) return null;
            // Turning a part around its parent changes nothing worth recomputing.
            var where = Snap.Where! with { Angle = 0, Height = Math.Round(Snap.Where!.Height, 1) };
            if (_preview is not { } known || known.Where != where || !ReferenceEquals(known.Design, Editor.Design))
                _preview = known = (where, Editor.Design, Editor.Preview(Held, Snap.Where!) is { } design && DesignCompiler.Compile(design, _parts, Editor.SurfaceGravity).Assembly is { } craft ? CraftEditor.Measure(craft, Editor.SurfaceGravity) : null);
            return known.Stats;
        }
    }

    // ---- view --------------------------------------------------------------

    /// <summary>Shows the whole craft.</summary>
    internal void FrameAll()
    {
        if (Placed.Count == 0) Camera.Frame(0, 4.4, 2, Screen);
        else Camera.Frame(0, TopOfCraft - Lift, Math.Max(1, RadiusOfCraft), Screen);
    }
}
