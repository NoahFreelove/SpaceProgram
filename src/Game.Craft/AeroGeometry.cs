using System;
using System.Collections.Generic;
using Engine.Core;

namespace Game.Craft;

/// <summary>
/// Incompressible aerodynamic summary of a craft's layout: which faces meet the air, how much drag each
/// direction makes and where the forces act. Computed once per layout; used by the hangar for its stability
/// readout and by flight for forces and heating.
/// </summary>
/// <remarks>Slender-body bookkeeping, not CFD: exposed faces carry a form drag coefficient, cylinders carry
/// crossflow drag, every widening of the hull carries lift slope 2·ΔA, and fins carry their own. A docked craft that lies
/// across the axis counts as an upright cylinder of the same length and frontal area.</remarks>
public sealed class AeroGeometry
{
    private const double SkinFriction = .0025, BaseDrag = .13, CylinderDrag = .9;

    /// <summary>Cd·A nose first and tail first, m².</summary>
    public double ForwardArea { get; }
    public double BackwardArea { get; }
    /// <summary>Cd·A broadside, m².</summary>
    public double CrossflowArea { get; }
    /// <summary>dCN/dα·S against sideslip along body X and Z, m² per radian.</summary>
    public double LiftSlopeX { get; }
    public double LiftSlopeZ { get; }
    public Vec3d AxialCenter { get; }
    public Vec3d CrossflowCenter { get; }
    /// <summary>Where the restoring (or overturning) side force acts at small angles.</summary>
    public Vec3d LiftCenter { get; }
    public double RollDamping { get; }
    /// <summary>Σ over steerable fins of slope·area·deflection, m²: times dynamic pressure and arm gives torque.</summary>
    public double ControlArea { get; }
    public double ControlHeight { get; }
    public double ControlRollMoment { get; }
    public double Length { get; }
    public double MaxRadius { get; }

    private readonly double[] _top, _bottom; private readonly bool[] _enclosed;
    private readonly double _slope0, _slope1, _slope2; // Σ slope·yⁿ, for damping about any centre of mass
    private readonly CraftAssembly _craft;

    /// <param name="open">Fairings already jettisoned and folding parts that are open.</param>
    /// <param name="gone">Fins and other parts that no longer produce force.</param>
    public AeroGeometry(CraftAssembly craft, Func<int, bool>? open = null, Func<int, bool>? gone = null)
    {
        _craft = craft; int n = craft.Blueprint.Parts.Count;
        _top = new double[n]; _bottom = new double[n]; _enclosed = new bool[n];
        double Depth(int i) => open?.Invoke(i) == true ? PartDimensions.Depth(craft.DefinitionAt(i)) : PartDimensions.FoldedDepth(craft.DefinitionAt(i));
        double Radius(int i)
        {
            var d = craft.DefinitionAt(i); if (PartDimensions.IsSurfacePart(d)) return Depth(i) / 2;
            double r = PartDimensions.Radius(d); if (craft.IsUpright(i)) return r;
            double lean = craft.AxisOf(i).Y; return Math.Sqrt(lean * lean * r * r + (1 - lean * lean) * 2 * r * PartDimensions.Height(d) / Math.PI);
        }
        Vec3d Axis(int i) => craft.Poses[i].Position + (craft.IsUpright(i) ? Vec3d.Zero : craft.AxisOf(i) * (PartDimensions.Height(craft.DefinitionAt(i)) / 2)) + (PartDimensions.IsSurfacePart(craft.DefinitionAt(i)) ? craft.Poses[i].Orientation.Rotate(Vec3d.UnitX) * Radius(i) : Vec3d.Zero);
        double Low(int i) => craft.SpanOf(i).Low; double High(int i) => craft.SpanOf(i).High;
        double Tall(int i) => craft.IsUpright(i) ? PartDimensions.Height(craft.DefinitionAt(i)) : High(i) - Low(i);
        for (int f = 0; f < n; f++)
            if (craft.DefinitionAt(f).Fairing is { } shell && open?.Invoke(f) != true)
                for (int i = 0; i < n; i++) if (i != f && Within(f, i, shell.LengthMeters, 0)) _enclosed[i] = true;

        double forward = 0, backward = 0, cross = 0, roll = 0, slopeX = 0, slopeZ = 0, control = 0, controlY = 0, controlRoll = 0;
        Vec3d axial = Vec3d.Zero, crossAt = Vec3d.Zero, liftAt = Vec3d.Zero; double length = 0, widest = 0;
        void Lift(double slope, double y) { slopeX += slope; slopeZ += slope; liftAt += Vec3d.UnitY * (2 * slope * y); }
        for (int i = 0; i < n; i++)
        {
            var d = craft.DefinitionAt(i); double r = Radius(i), h = Tall(i), y = Low(i) + h / 2; Vec3d at = Axis(i) with { Y = y };
            length = Math.Max(length, High(i)); widest = Math.Max(widest, Math.Sqrt(at.X * at.X + at.Z * at.Z) + r);
            double above = 0, below = 0;
            for (int j = 0; j < n; j++)
            {
                if (j == i || PartDimensions.IsSurfacePart(craft.DefinitionAt(j)) || craft.DefinitionAt(j).Kind == PartKind.RadialDecoupler || _enclosed[j]) continue;
                double dx = Axis(j).X - at.X, dz = Axis(j).Z - at.Z, gap = Math.Sqrt(dx * dx + dz * dz), other = Radius(j);
                double cover = gap + r <= other + .02 ? 1 : gap < other ? Math.Min(1, other * other / (r * r)) : 0;
                if (cover == 0) continue;
                if (Low(j) >= High(i) - .01) above = Math.Max(above, cover);
                if (High(j) <= Low(i) + .01) below = Math.Max(below, cover);
            }
            bool closed = d.Fairing is not null && open?.Invoke(i) != true;
            _top[i] = _enclosed[i] ? 0 : 1 - (closed ? 0 : above); _bottom[i] = _enclosed[i] ? 0 : 1 - below;
            if (_enclosed[i] || gone?.Invoke(i) == true) continue;
            if (d.Kind == PartKind.RadialDecoupler) { double plate = .05 * 2 * r * h; forward += plate; backward += plate; axial += at * plate; continue; }

            if (PartDimensions.IsSurfacePart(d))
            {
                double plan = d.Fin?.AreaSquareMeters ?? Depth(i) * h * .7;
                double edge = d.Fin is null ? .5 * plan * .4 : .025 * plan;
                forward += edge; backward += edge; axial += at * edge;
                double broad = .6 * plan; cross += broad; crossAt += at * broad;
                if (d.Fin is not { } fin) continue;
                double slope = fin.LiftSlope * fin.AreaSquareMeters; Vec3d side = craft.Poses[i].Orientation.Rotate(Vec3d.UnitZ);
                double sx = slope * side.X * side.X, sz = slope * side.Z * side.Z;
                slopeX += sx; slopeZ += sz; liftAt += Vec3d.UnitY * ((sx + sz) * y);
                double arm = Math.Sqrt(at.X * at.X + at.Z * at.Z); roll += slope * arm * arm;
                double force = slope * fin.ControlRadians; control += force / 2; controlY += force / 2 * y; controlRoll += force * arm;
                continue;
            }

            double area = Math.PI * r * r, topR = PartRules.Diameter(d.Top) / 2, bottomR = PartRules.Diameter(d.Bottom) / 2;
            bool over = craft.AxisOf(i).Y < 0; if (over) (topR, bottomR) = (bottomR, topR);
            if (!craft.IsUpright(i) && Math.Abs(craft.AxisOf(i).Y) < .9) topR = bottomR = r;
            double topArea = Math.PI * topR * topR * _top[i], bottomArea = Math.PI * bottomR * bottomR * _bottom[i];
            double nose = d.TopDrag ?? d.Kind switch { PartKind.NoseCone => .1, PartKind.Command => .2, PartKind.Parachute => .18, _ => .85 };
            double tail = d.BottomDrag ?? d.Kind switch { PartKind.HeatShield => 1.3, PartKind.Command => 1.1, _ => .9 };
            if (over) (nose, tail) = (tail, nose);
            double ahead = topArea * nose + bottomArea * BaseDrag, behind = bottomArea * tail + topArea * BaseDrag;
            // Conical flanks: area seen by the flow, at a drag coefficient that falls with the slope.
            double flare = Math.PI * (bottomR * bottomR - topR * topR), steep = Math.Abs(bottomR - topR) / Math.Max(1e-9, Math.Sqrt((bottomR - topR) * (bottomR - topR) + h * h));
            if (flare > 0) { ahead += flare * steep * steep * 1.2; behind += flare * BaseDrag; } else if (flare < 0) { behind -= flare * steep * steep * 1.2; ahead -= flare * BaseDrag; }
            double skin = SkinFriction * Math.PI * 2 * r * h; ahead += skin; behind += skin;
            forward += ahead; backward += behind; axial += at * (ahead + behind) / 2;
            double broadside = CylinderDrag * 2 * r * h; cross += broadside; crossAt += at * broadside;
            Lift(2 * Math.Max(0, area - Math.PI * r * r * (1 - _top[i]) * Math.Min(1, topR * topR / (r * r))), y);
            if (closed)
            {
                double shell = d.Fairing!.LengthMeters, top = Low(i) + h + shell / 2, wide = PartDimensions.ShellRadius(d), face = Math.PI * wide * wide, wall = CylinderDrag * 2 * wide * shell;
                forward += face * .14 + (face - area) * BaseDrag - topArea * nose; cross += wall; crossAt += (at with { Y = top }) * wall;
                // The ogive's lift acts on the shell, ahead of the base it stands on; the taper back to the base takes some away.
                Lift(2 * face - 2 * area, top); liftAt += Vec3d.UnitY * (4 * area * (top - y)); widest = Math.Max(widest, wide); length = Math.Max(length, Low(i) + h + shell);
            }
        }
        ForwardArea = Math.Max(1e-3, forward); BackwardArea = Math.Max(1e-3, backward); CrossflowArea = Math.Max(1e-3, cross);
        LiftSlopeX = slopeX; LiftSlopeZ = slopeZ;
        AxialCenter = axial / Math.Max(1e-9, (forward + backward) / 2); CrossflowCenter = crossAt / Math.Max(1e-9, cross); LiftCenter = liftAt / Math.Max(1e-9, slopeX + slopeZ);
        RollDamping = roll + CrossflowArea * widest * widest * .05;
        ControlArea = control; ControlHeight = control > 0 ? controlY / control : 0; ControlRollMoment = controlRoll; Length = length; MaxRadius = widest;

        // Rate damping: lifting surfaces plus a share of the hull itself, so nothing tumbles for ever.
        for (int i = 0; i < n; i++)
        {
            if (_enclosed[i]) continue;
            var d = craft.DefinitionAt(i); double h = Tall(i), y = Low(i) + h / 2;
            double slope = d.Fin is { } fin && gone?.Invoke(i) != true ? fin.LiftSlope * fin.AreaSquareMeters / 2 : PartDimensions.IsSurfacePart(d) ? 0 : .35 * 2 * Radius(i) * h;
            _slope0 += slope; _slope1 += slope * y; _slope2 += slope * (y * y + h * h / 12);
        }
    }

    private bool Within(int fairing, int part, double shell, double margin)
    {
        var f = _craft.DefinitionAt(fairing); var d = _craft.DefinitionAt(part); Vec3d a = _craft.Poses[fairing].Position, b = _craft.Poses[part].Position;
        double floor = a.Y + PartDimensions.Height(f), middle = b.Y + PartDimensions.Height(d) / 2;
        if (middle < floor || middle > floor + shell) return false;
        double reach = PartDimensions.IsSurfacePart(d) ? PartDimensions.FoldedDepth(d) : PartDimensions.Radius(d), x = b.X - a.X, z = b.Z - a.Z;
        return Math.Sqrt(x * x + z * z) + reach <= PartDimensions.ShellRadius(f) + margin;
    }

    /// <summary>A part that belongs in a closed fairing but pokes out of it, or null.</summary>
    public int? Protruding(int fairing)
    {
        if (_craft.DefinitionAt(fairing).Fairing is not { } shell) return null;
        for (int i = 0; i < _enclosed.Length; i++)
            if (i != fairing && Within(fairing, i, shell.LengthMeters, 100) && !Within(fairing, i, shell.LengthMeters, 0)) return i;
        return null;
    }

    /// <summary>How far the centre of pressure trails the centre of mass, metres. Negative means it will try to swap ends.</summary>
    public double StabilityMargin(double centerOfMassHeight) => centerOfMassHeight - LiftCenter.Y;

    /// <summary>Σ slope·arm² about a centre of mass at the given height, m⁴.</summary>
    public double PitchDamping(double centerOfMassHeight) => Math.Max(0, _slope2 - 2 * centerOfMassHeight * _slope1 + centerOfMassHeight * centerOfMassHeight * _slope0);

    public bool IsEnclosed(int part) => _enclosed[part];

    /// <summary>Share of the free-stream heating a part receives when moving along a body-frame unit direction.</summary>
    public double Exposure(int part, in Vec3d direction)
    {
        if (_enclosed[part]) return 0;
        double end = direction.Y >= 0 ? _top[part] * direction.Y : -_bottom[part] * direction.Y;
        double side = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
        return Math.Min(1, end + .6 * side);
    }
}
