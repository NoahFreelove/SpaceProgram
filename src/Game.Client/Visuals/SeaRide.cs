using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>
/// Hulls that go up and down with the sea. For the simulation a sea is flat and a hull in it lies still; here every hull is drawn a little
/// beside that place, moved by the same waves that are drawn around it. Nothing of it ever gets back into the flight.
/// </summary>
/// <remarks>Whatever draws a craft, or a label on one, asks <see cref="FlightView.RenderPosition"/> and <see cref="FlightView.RenderAttitude"/>, which ask here.</remarks>
internal sealed class SeaRide
{
    private static readonly ConditionalWeakTable<FlightSession, SeaRide> Rides = [];
    internal static SeaRide Of(FlightSession session) => Rides.GetValue(session, _ => new());

    /// <summary>Seconds in which a hull that has come down begins to move with the water, and in which one that leaves it stops.</summary>
    private const double Catching = 1.6, Leaving = .8;
    /// <summary>Hulls closer than the first are moved as one body, farther than the second each for itself, metres.</summary>
    private const double Together = .4, Apart = 3.5;
    /// <summary>A hull leans less than the water under it.</summary>
    private const double Lean = .85;
    /// <summary>Height over the water at which one that comes down begins to follow it, metres.</summary>
    private const double Near = 6;
    /// <summary>From here on nobody sees it, metres.</summary>
    private const double Far = 3000;

    /// <summary>A small turn about a point, and how far that point moves. Metres and radians, body axes.</summary>
    private struct Motion { internal Vec3d Turn, About, Shift; }
    private sealed class Hull
    {
        internal Vessel Vessel = null!; internal double Share, Fresh, Settled; internal long Seen;
        internal Motion Motion; internal bool Moves; internal Vec3d Low, High, Center, Along; internal double Radius, Weight, Follows;
        internal Vec3d Shift; internal QuatD Turn = QuatD.Identity;
    }
    private readonly ConditionalWeakTable<Vessel, Hull> _known = []; private readonly List<Hull> _near = []; private double[] _ties = [];
    private SeaSwell? _swell; private (string Name, OceanAppearance Look) _of; private BodyGround? _ground; private CelestialBody? _body, _live; private StruckWorld? _struck; private Vec3d _middle; private QuatD _axes = QuatD.Identity; private double _left = 1, _time = double.NaN, _stand, _calm = -1; private long _frame;

    /// <summary>Share of their height that waves are drawn with, and the seconds of game time from one picture to the next.</summary>
    internal double Waves { get; private set; } = 1;
    internal double Pace { get; private set; } = 1 / 60.0;

    /// <summary>Waves lie down while time is in a hurry: at ten times the usual speed they would only shake the picture.</summary>
    internal static double WavesAt(long warp) => Math.Clamp(1 - Math.Log10(Math.Max(1, warp)) / 1.7, 0, 1);
    /// <summary>On a world, m/s².</summary>
    internal static double GravityOf(CelestialBody body) => body.GravitationalParameter / (body.Radius * body.Radius);

    /// <summary>Works out where the hulls are for one picture. Call before anything asks where a craft is drawn.</summary>
    /// <param name="rises">Whether the sea that is drawn really stands up in waves. Over one that only looks like it, hulls hardly move.</param>
    /// <param name="struck">The world below as it is drawn, if another one has come down on it: its sea is there until the fire comes.</param>
    internal void Update(FlightSession session, in Vec3d eye, double alpha, bool rises, Func<CelestialBody, PlanetAppearance> looks, StruckWorld? struck = null)
    {
        double time = FlightView.TimeAt(session, alpha), passed = double.IsNaN(_time) ? 0 : Math.Clamp(time - _time, 0, 5), wanted = WavesAt(session.AppliedWarp); _time = time; _frame++;
        _calm = _calm < 0 ? wanted : _calm + Math.Clamp(wanted - _calm, -.04, .04); Waves = _calm; Pace = session.AppliedWarp / 60.0;
        var body = _live = session.Vessel.Parent; _struck = struck; var look = struck?.Look ?? looks(body); _middle = struck?.Centre ?? body.AbsolutePosition(time); _axes = struck?.Axes ?? body.Rotation?.OrientationAt(time) ?? QuatD.Identity; if (struck is { } drawn) body = drawn.Body; foreach (var hull in _near) { hull.Shift = Vec3d.Zero; hull.Turn = QuatD.Identity; } _near.Clear(); _swell = null; _body = null;
        if (look.Ocean is not { } sea || body.SeaLevelAltitude is not { } level) return;
        if (_of.Name != body.Name || !ReferenceEquals(_of.Look, sea)) { _of = (body.Name, sea); _fitting = new(body.Name, sea, body.Radius + level, GravityOf(body)); _ground = null; }
        Vec3d toEye = ToBody(eye - _middle); double radius = body.Radius + level; _left = struck?.Fire?.WavesLeft(toEye.Normalized(), toEye.Length - radius, radius) ?? 1; _stand = SceneRenderer.WavesStand(toEye.Length - radius) * (rises ? 1 : .25); _body = body; if (_stand <= 0 && toEye.Length - radius > 60000) return;
        _swell = _fitting; _swell!.Set(toEye.Normalized(), time, Waves, Pace); _ground = struck is { } s ? s.Ground : BodyGround.Of(body, look, session.World, _ground);

        foreach (var craft in session.Crafts.Each())
        {
            var vessel = session.VesselOf(craft); if (vessel.Parent != _live || craft.Condition == HullCondition.Destroyed) continue; bool first = !_known.TryGetValue(vessel, out var hull); if (first) _known.Add(vessel, hull = new() { Vessel = vessel });
            // One that was in the water before anybody looked has been moving all along.
            if (first && (craft.Afloat || vessel.Mode == VesselMode.Landed && !(vessel.GroundContactPoints.Count > 1 && DryAt(vessel, time)))) hull!.Share = hull.Settled = 1; if (!first && craft.Afloat && hull!.Settled == 0) hull.Fresh = 1;
            double turn = craft.Afloat || first ? passed / Catching : -passed / Leaving; hull!.Share = Math.Clamp(hull.Share + turn, 0, 1); hull.Settled = Math.Clamp(hull.Settled + turn, 0, 1); hull.Fresh *= Math.Exp(-passed / 9); hull.Seen = _frame;
            var (position, attitude) = Still(session, vessel, alpha); if ((position - eye).Length > Far) continue; Vec3d at = ToBody(position - _middle); if (at.Length - radius > 60 && hull.Share == 0) continue;
            Vec3d axis = ToBody(attitude.Rotate(Vec3d.UnitY)); hull.Low = at + axis * (craft.Loadout.LowestMeters - vessel.CenterOfMass.Y); hull.High = at + axis * (craft.Loadout.HeightMeters - vessel.CenterOfMass.Y); hull.Radius = craft.Loadout.RadiusMeters; hull.Center = at;
            Vec3d up = at.Normalized(), lying = axis - up * Vec3d.Dot(axis, up); hull.Along = lying * ((craft.Loadout.HeightMeters - craft.Loadout.LowestMeters) / 2);
            // Coming down, it meets the water where it is drawn, and only then begins to lean with it.
            if (!craft.Afloat && vessel.Mode != VesselMode.Landed) hull.Share = Math.Max(hull.Share, Math.Clamp(1 - (Math.Min(hull.Low.Length, hull.High.Length) - hull.Radius - radius) / Near, 0, 1));
            hull.Weight = hull.Share; hull.Moves = hull.Share > 0; hull.Motion = hull.Moves ? OnWater(hull, up, radius) : default; hull.Motion.Turn *= hull.Settled; _near.Add(hull);
        }
        Couple(); foreach (var hull in _near) Apply(hull);
    }
    private SeaSwell? _fitting;
    /// <summary>Whether there is land or ice below a craft.</summary>
    private bool DryAt(Vessel vessel, double time) { Vec3d at = ToBody(vessel.AbsolutePosition(time) - _middle).Normalized(); return _ground is not { } ground || ground.Sample(at, 0) is var here && (here.Height >= (_body!.SeaLevelAltitude ?? 0) || here.Temperature < _of.Look.FreezesBelow); }

    /// <summary>What the water does to a hull that has it for itself.</summary>
    private Motion OnWater(Hull hull, in Vec3d up, double radius)
    {
        Vec3d middle = (hull.Low + hull.High) * .5, at = middle.Normalized() * radius; double length = hull.Along.Length; var here = _swell!.At(at, hull.Radius); Vec3d shift = here.Shift, slope = here.Slope;
        if (length > hull.Radius)
        {
            // A long one lies across several waves and takes the mean of them.
            Vec3d along = hull.Along / length; double off = length * .72; var one = _swell.At(at + along * off, hull.Radius); var two = _swell.At(at - along * off, hull.Radius); shift = here.Shift * .4 + (one.Shift + two.Shift) * .3;
            slope += along * (Vec3d.Dot(one.Shift - two.Shift, up) / (2 * off) - Vec3d.Dot(slope, along));
        }
        double share = _stand * _left * Shallow(at / radius); return new() { Turn = Vec3d.Cross(slope, up) * (Lean * share), About = at, Shift = shift * share };
    }
    /// <summary>How much of the waves is left where the water is shallow or about to freeze. The renderer does the same.</summary>
    private double Shallow(in Vec3d direction)
    {
        if (_ground is null || _body is null) return 1; var ground = _ground.Sample(direction, 0); double depth = (_body.SeaLevelAltitude ?? 0) - ground.Height; return _swell!.Shoal(SeaSwell.Thawed(depth, ground.Temperature, _of.Look.FreezesBelow));
    }

    /// <summary>Hulls that touch move as one body, so that they never reach into each other; between that and two that are well apart there is every step.</summary>
    private void Couple()
    {
        int n = _near.Count; if (_ties.Length < n * n) _ties = new double[n * n * 2];
        for (int i = 0; i < n; i++) for (int j = 0; j <= i; j++) { double gap = i == j ? 0 : Gap(_near[i], _near[j]), t = Math.Clamp((Apart - gap) / (Apart - Together), 0, 1); _ties[i * n + j] = _ties[j * n + i] = t * t * (3 - 2 * t); }
        // One that lies on a floating one goes with it, and so does what lies on that.
        for (int pass = 0; pass < 3; pass++) for (int i = 0; i < n; i++)
        {
            var hull = _near[i]; if (hull.Share > 0) continue; double most = 0; for (int j = 0; j < n; j++) if (j != i && hull.Vessel.RestsOn.Contains(_near[j].Vessel)) most = Math.Max(most, _near[j].Weight); hull.Weight = Math.Max(hull.Weight, most); if (most > 0) for (int j = 0; j < n; j++) if (hull.Vessel.RestsOn.Contains(_near[j].Vessel)) _ties[i * n + j] = _ties[j * n + i] = 1;
        }
        for (int i = 0; i < n; i++) { double most = 0; for (int j = 0; j < n; j++) most = Math.Max(most, _ties[i * n + j] * _near[j].Weight); _near[i].Follows = most; }
        if (n < 2) return; Span<Motion> next = n <= 64 ? stackalloc Motion[n] : new Motion[n]; Span<bool> moves = n <= 64 ? stackalloc bool[n] : new bool[n];
        for (int round = 0; round < 40; round++)
        {
            for (int i = 0; i < n; i++)
            {
                double sum = 0; Motion m = default; for (int j = 0; j < n; j++) { double w = _near[j].Moves ? _ties[i * n + j] * _near[j].Weight : 0; if (w <= 0) continue; sum += w; m.Turn += _near[j].Motion.Turn * w; m.About += _near[j].Motion.About * w; }
                moves[i] = sum > 0; if (sum <= 0) continue; m.Turn /= sum; m.About /= sum; for (int j = 0; j < n; j++) { double w = _near[j].Moves ? _ties[i * n + j] * _near[j].Weight : 0; if (w > 0) { ref var o = ref _near[j].Motion; m.Shift += (o.Shift + Vec3d.Cross(o.Turn, m.About - o.About)) * w; } }
                m.Shift /= sum; next[i] = m;
            }
            for (int i = 0; i < n; i++) if (moves[i]) { _near[i].Motion = next[i]; _near[i].Moves = true; }
        }
    }
    private void Apply(Hull hull)
    {
        if (!hull.Moves || hull.Follows <= 0) return; var m = hull.Motion; Vec3d turn = m.Turn * hull.Follows; double angle = turn.Length; var spin = angle < 1e-9 ? QuatD.Identity : QuatD.FromAxisAngle(turn / angle, angle);
        hull.Shift = FromBody(m.About + spin.Rotate(hull.Center - m.About) - hull.Center + m.Shift * hull.Follows); Vec3d axis = FromBody(turn); hull.Turn = angle < 1e-9 ? QuatD.Identity : QuatD.FromAxisAngle(axis / angle, angle);
    }

    /// <summary>Closest distance between two hulls, each taken for a capsule: a little less than it is.</summary>
    private static double Gap(Hull a, Hull b)
    {
        static double Nearest(in Vec3d point, in Vec3d from, in Vec3d to) { Vec3d line = to - from; double l = line.LengthSquared; return l < 1e-9 ? 0 : Math.Clamp(Vec3d.Dot(point - from, line) / l, 0, 1); }
        Vec3d p = (a.Low + a.High) * .5, q = p; for (int i = 0; i < 12; i++) { q = b.Low + (b.High - b.Low) * Nearest(p, b.Low, b.High); p = a.Low + (a.High - a.Low) * Nearest(q, a.Low, a.High); }
        return (p - q).Length - a.Radius - b.Radius;
    }

    /// <summary>Where the simulation has a craft at the moment that is drawn.</summary>
    private static (Vec3d Position, QuatD Attitude) Still(FlightSession session, Vessel vessel, double alpha) => (FlightView.SteadyPosition(session, vessel, alpha), FlightView.SteadyAttitude(session, vessel, alpha));
    /// <summary>To the axes of the ground that is drawn, and back.</summary>
    private Vec3d ToBody(in Vec3d v) => _axes.Conjugate().Rotate(v);
    private Vec3d FromBody(in Vec3d v) => _axes.Rotate(v);

    // ---- what others ask --------------------------------------------------

    /// <summary>How far a craft is drawn from where it is, world axes, and how it is turned.</summary>
    internal (Vec3d Shift, QuatD Turn) Moved(Vessel vessel) => _known.TryGetValue(vessel, out var hull) && hull.Seen == _frame ? (hull.Shift, hull.Turn) : (Vec3d.Zero, QuatD.Identity);
    /// <summary>Tells the renderer where hulls cross the surface, for the foam, the ripples and the mirror image around them.</summary>
    internal void Report(FlightSession session, SceneRenderer renderer, double alpha)
    {
        if (_swell is null || _stand <= 0 || _body is not { } body) return; double sea = body.Radius + (body.SeaLevelAltitude ?? 0); Vec3d middle = _middle;
        foreach (var craft in session.Crafts.Each())
        {
            var vessel = session.VesselOf(craft); if (!_known.TryGetValue(vessel, out var hull) || hull.Seen != _frame || craft.Condition == HullCondition.Destroyed) continue;
            Vec3d steady = FlightView.SteadyPosition(session, vessel, alpha), up = (steady - middle).Normalized(), position = steady + hull.Shift; if ((steady - middle).Length - sea > craft.Loadout.HeightMeters + 5) continue;
            // The water that this hull lies in goes up and down with it, so its own waterline is where the simulation has it.
            Vec3d top = hull.Turn.Rotate(up); QuatD turn = hull.Turn * FlightView.SteadyAttitude(session, vessel, alpha); double level = sea - (steady - middle).Length;
            if (Crossing(craft, vessel.CenterOfMass, turn, top, level) is not { } cut) continue; double depth = Shallow(ToBody(up)); if (depth <= 0) continue;
            renderer.AddHull(new(position + cut.Middle, cut.Along, (float)cut.HalfWidth, (float)Math.Clamp(.25 + .5 * hull.Fresh + .25 * _swell.Height, 0, 1)) { Up = top, Wet = (float)(.18 + .10 * _swell.Height + .5 * hull.Fresh) });
        }
    }
    /// <summary>The outline of a hull where the water cuts it: a line with a width. Metres from its centre of mass, world axes.</summary>
    private static (Vec3d Middle, Vec3d Along, double HalfWidth)? Crossing(FlightCraft craft, in Vec3d center, in QuatD turn, in Vec3d up, double level)
    {
        Vec3d axis = turn.Rotate(Vec3d.UnitY); double lean = Vec3d.Dot(axis, up), flat = Math.Sqrt(Math.Max(0, 1 - lean * lean)); Vec3d along = flat > .02 ? (axis - up * lean) / flat : Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(), across = Vec3d.Cross(up, along);
        double from = double.PositiveInfinity, to = double.NegativeInfinity, left = double.PositiveInfinity, right = double.NegativeInfinity;
        foreach (var part in craft.Loadout.Parts)
        {
            if (PartDimensions.IsSurfacePart(part.Definition)) continue; double height = PartDimensions.Height(part.Definition); int slices = Math.Clamp((int)Math.Ceiling(height / .35), 1, 40);
            for (int i = 0; i <= slices; i++)
            {
                double y = height * i / slices, r = PartDimensions.SkinRadius(part.Definition, y); Vec3d at = turn.Rotate(part.Pose.Position + part.Pose.Orientation.Rotate(Vec3d.UnitY * y) - center); double above = Vec3d.Dot(at, up) - level, slack = height / slices * Math.Abs(lean) / 2 + .01;
                // A disc that stands on edge is cut along a chord; one that lies flat is in the water with all of itself, or not at all.
                double reach = r * flat + slack; if (Math.Abs(above) > reach) continue; double off = flat > .3 ? Math.Clamp(above / flat, -r, r) : 0, half = Math.Sqrt(Math.Max(0, r * r - off * off)), x = Vec3d.Dot(at, along) + (flat > .3 ? -off * lean : 0), z = Vec3d.Dot(at, across), end = r * Math.Abs(lean);
                from = Math.Min(from, x - end); to = Math.Max(to, x + end); left = Math.Min(left, z - half); right = Math.Max(right, z + half);
            }
        }
        if (to <= from || right <= left) return null; double wide = (right - left) / 2, longest = Math.Max(0, (to - from) / 2 - wide); return (along * ((from + to) / 2) + across * ((left + right) / 2) + up * level, along * longest, Math.Min(wide, (to - from) / 2 + .05));
    }

    /// <summary>1 for a hull that has just come down into the water, 0 for one that has long been in it.</summary>
    internal double Fresh(Vessel vessel) => _known.TryGetValue(vessel, out var hull) ? hull.Fresh : 0;
    /// <summary>Height of the water as it is drawn above the flat sea, metres.</summary>
    /// <param name="direction">Unit, body-fixed.</param>
    internal double HeightAt(CelestialBody body, in Vec3d direction)
    {
        if (_swell is null || body != _live || _stand <= 0) return 0; if (_struck is { } struck) return Wave(struck.Here(direction)); return Wave(direction);
    }
    private double Wave(in Vec3d direction)
    {
        var body = _body!; Vec3d at = direction * (body.Radius + (body.SeaLevelAltitude ?? 0)); return Vec3d.Dot(_swell!.At(at, 0).Shift, direction) * _stand * _left * Shallow(direction);
    }
    /// <summary>Wind over the sea near the camera, m/s, and the height of its waves in metres; zero without a sea.</summary>
    internal (double Wind, double Height) Weather => _swell is { } s ? (s.Wind, s.Height * _stand * _left) : default;
    /// <summary>The world below the craft as it is drawn, if it is not as the simulation has it.</summary>
    internal StruckWorld? Struck(CelestialBody body) => body == _live && _struck is { Old: true } ? _struck : null;
}
