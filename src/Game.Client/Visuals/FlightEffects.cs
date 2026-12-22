using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Smoke, fire, dust, plasma and debris around the flight. Cosmetic only: reads the
/// session, never changes it, and runs on the simulation clock so captures repeat.</summary>
internal sealed class FlightEffects(GameServices services, CraftVisuals craftVisuals) : IDisposable
{
    internal const int MaxParticles = 6000, MaxDebris = 48;
    /// <summary>Radiance of white steam in full sun, matched to the clouds behind it.</summary>
    private const float SteamBrightness = 1.75f;
    private struct Debris { internal Vec3d Position, Velocity, Axis; internal double Angle, Spin, Size, Floor; internal float Age, Life, Heat; internal int Model; internal bool Resting; }

    private readonly ParticlePool _pool = new(MaxParticles);
    private readonly Debris[] _debris = new Debris[MaxDebris];
    private readonly Dictionary<string, Vec3d> _trail = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private bool _acquainted;
    private (Mesh Mesh, SurfaceMaterial Material)[]? _debrisModels;
    private int _debrisCount;
    private CelestialBody? _body;
    private double _time = double.NaN, _owed, _smoulder;
    private Vec3d _smoulderAt; private double _smoulderSize;
    private string? _flown;
    private float _launchCarry, _vapour, _plasma, _steam, _steamCarry, _drive, _fire;
    private readonly SmokeGlow[] _glows = new SmokeGlow[12];
    private (Vec3d Pad, Vec3d East, double Ground, float Scale) _trench;

    internal int ParticleCount => _pool.Count;
    internal int DebrisCount => _debrisCount;

    internal void Clear() { _known.Clear(); _acquainted = false; _pool.Clear(); _debrisCount = 0; _trail.Clear(); _smoulder = 0; _vapour = _plasma = _steam = _drive = _fire = 0; }

    // ---- frames ---------------------------------------------------------

    private static QuatD Orientation(CelestialBody body, double time) => body.Rotation?.OrientationAt(time) ?? QuatD.Identity;
    /// <summary>Parent-relative position to the frame of the turning body.</summary>
    private Vec3d ToAir(in Vec3d relative) => _body!.Rotation?.ToBodyFixed(relative, _time) ?? relative;
    private Vec3d AirVelocity(in Vec3d relative, in Vec3d velocity)
    { Vec3d v = velocity - Vec3d.Cross(_body!.Rotation?.AngularVelocity ?? Vec3d.Zero, relative); return _body.Rotation is null ? v : Orientation(_body, _time).Conjugate().Rotate(v); }
    private static Vec3d Side(in Vec3d up) { Vec3d side = Vec3d.Cross(up, Math.Abs(up.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX); return side.Normalized(); }

    /// <summary>Steady breeze that freshens and veers with height, so trails shear the way real ones do.</summary>
    internal static Vec3d Wind(in Vec3d airPosition, double altitude)
    {
        Vec3d up = airPosition.Normalized(), a = Side(up), b = Vec3d.Cross(up, a); double turn = .6 + altitude / 3200, speed = 2.2 + Math.Min(altitude, 14000) * .0019;
        return a * (Math.Cos(turn) * speed) + b * (Math.Sin(turn) * speed);
    }

    // ---- update -----------------------------------------------------------

    /// <summary>Advances to the session's clock. Call once per simulation tick or frame; extra calls are free.</summary>
    internal void Update(FlightSession session)
    {
        var vessel = session.Vessel; double now = session.Clock.CurrentSeconds, dt = now - _time;
        // Shock and vapour are eased towards the craft being flown; another craft must not inherit them.
        if (_flown != session.Active.VesselName) { _flown = session.Active.VesselName; _vapour = _plasma = 0; }
        if (_body != vessel.Parent || !(dt >= 0) || dt > 4) { if (_body is not null) Clear(); _body = vessel.Parent; _time = now; craftVisuals.Update(session, 0); return; }
        Advance(now); dt = _owed; _owed = 0; if (dt == 0) return;
        double step = Math.Min(dt, .25); // under warp the smoke moves on faster than it spreads
        craftVisuals.Update(session, step);
        foreach (var craft in session.Crafts.Each()) if (craft.Engines.Count > 0) Exhaust(session, craft, step);
        Partings(session); Billow(step); Aerodynamics(session, step); Smoulder(step);
    }

    /// <summary>Anything that has just come off leaves gas and sparks where it was attached.</summary>
    private void Partings(FlightSession session)
    {
        foreach (var craft in session.Crafts.Each())
        {
            if (!_known.Add(craft.VesselName) || !_acquainted) continue; var vessel = session.VesselOf(craft); if (vessel.Parent != _body) continue;
            // A piece is rooted at the part that was cut, so the joint is one of its ends or its mounting face.
            var root = craft.Loadout.Parts[0]; var state = vessel.ParentRelativeState(_time); QuatD attitude = vessel.ParentRelativeAttitude(_time).Orientation, mount = attitude * root.Pose.Orientation; double height = PartDimensions.Height(root.Definition), radius = PartDimensions.Radius(root.Definition);
            Vec3d foot = state.Position + attitude.Rotate(root.Pose.Position - vessel.CenterOfMass), up = mount.Rotate(Vec3d.UnitY), main = session.VesselOf(session.Active).ParentRelativeState(_time).Position;
            bool side = root.Definition.Kind == PartKind.RadialDecoupler || PartDimensions.IsSurfacePart(root.Definition);
            Vec3d joint = side ? foot + up * (height / 2) : (foot - main).LengthSquared < (foot + up * height - main).LengthSquared ? foot : foot + up * height;
            if (root.Definition.IsSeparator) Separation(state.Velocity, joint, side ? mount.Rotate(Vec3d.UnitX) : up, side ? radius * .45 : radius, side ? 22 : 64); else Sparks(joint, state.Velocity, 60, radius * .8);
        }
        _acquainted = true;
    }

    /// <summary>Moves what already exists up to <paramref name="now"/>. Emission must follow it: anything born first would
    /// be carried a whole extra tick, which at orbital speed is tens of metres ahead of the craft.</summary>
    private void Advance(double now)
    {
        double dt = now - _time; if (!(dt > 0) || dt > 4) return;
        _pool.Step(dt, _body!.GravitationalParameter); StepDebris(dt); _time = now; _owed += dt;
    }

    private void Exhaust(FlightSession session, FlightCraft craft, double dt)
    {
        var vessel = session.VesselOf(craft); if (vessel.Parent != _body) return;
        var state = vessel.ParentRelativeState(_time); QuatD orientation = vessel.ParentRelativeAttitude(_time).Orientation;
        Vec3d origin = state.Position - orientation.Rotate(vessel.CenterOfMass), airVelocity = AirVelocity(state.Position, state.Velocity);
        double altitude = state.Position.Length - _body!.Radius, density = _body.Atmosphere?.DensityAt(altitude) ?? 0;
        foreach (var engine in craft.Engines.Each())
        {
            var style = CraftVisuals.StyleOf(engine.Part.Definition); float throttle = (float)engine.Throttle; if (throttle <= 0) continue;
            Vec3d nozzle = ToAir(origin + orientation.Rotate(engine.Position)), jet = AirDirection(-orientation.Rotate(engine.Direction));
            double diameter = PartRules.Diameter(engine.Part.Definition.Bottom), power = Math.Clamp(Math.Sqrt(engine.ThrustNewtons / 4e5), .3, 3.2);
            Ground(session, nozzle, jet, airVelocity, power, density, dt);
            if (density < .0015 || diameter <= 0) continue;

            // Exhaust trail: puffs a set distance apart, each wide enough to close the gap to the next.
            double sooty = style.Soot > .7f ? .85 : style.Soot > .1f ? .60 : .30, thick = Math.Clamp(Math.Sqrt(density / 1.225), 0, 1), spacing = Math.Max(diameter * .75, airVelocity.Length * .030);
            Vec3d tail = nozzle + jet * (diameter * (3 + 4 * throttle)); if (!_trail.TryGetValue(engine.Part.Id, out var last) || (last - tail).Length > 400) { _trail[engine.Part.Id] = tail; continue; }
            Vec3d gap = tail - last; int puffs = Math.Min((int)(gap.Length / spacing), 12); if (puffs == 0) continue; Vec3d stride = gap.Normalized() * spacing; _trail[engine.Part.Id] = last + stride * puffs;
            for (int i = 1; i <= puffs; i++)
            {
                float size = (float)(diameter * .55 + spacing * .5) * _pool.Range(.8f, 1.2f); Vec3d at = last + stride * (i - _pool.Next() * .5);
                float alpha = (float)(sooty * thick * (.35 + .65 * throttle)) * _pool.Range(.75f, 1), grey = _pool.Range(.90f, 1);
                Vector4 tint = style.Soot > .7f ? new(.92f * grey, .90f * grey, .86f * grey, alpha) : style.Soot > .1f ? new(.80f * grey, .77f * grey, .74f * grey, alpha) : new(.88f * grey, .91f * grey, .95f * grey, alpha);
                _pool.Add(new() { Position = at, Velocity = airVelocity * .05 + jet * _pool.Range(3, 10) + _pool.Direction() * 1.8, Wind = Wind(at, altitude), Drag = .9f, Turbulence = 1.1f, Start = tint, End = tint with { W = alpha * .42f },
                    Life = _pool.Range(17, 28), StartSize = size, EndSize = size * 2.4f + 8, Rotation = _pool.Next() * 40, FadeIn = .0015f, Shape = SpriteShape.Smoke });
            }
        }
    }
    private Vec3d AirDirection(in Vec3d inertial) => _body!.Rotation is null ? inertial : Orientation(_body, _time).Conjugate().Rotate(inertial);

    /// <summary>Exhaust striking the ground: steam out of the flame trench on the pad, a dust ring elsewhere.</summary>
    private void Ground(FlightSession session, in Vec3d nozzle, in Vec3d jet, in Vec3d velocity, double power, double density, double dt)
    {
        Vec3d up = nozzle.Normalized(); double ground = _body!.SurfaceRadiusAt(up), height = nozzle.Length - ground, reach = 34 * power, steep = -Vec3d.Dot(jet, up); Vec3d below = (nozzle + jet * (Math.Max(height, 0) / Math.Max(steep, .25))).Normalized();
        var site = LaunchComplexVisuals.NearestSite(session.World, _body.Name, below, _body.Radius, out Vec3d east, out double distance); bool pad = site is not null && distance < 14 && density > .02; if (pad) reach *= 2.6;
        if (height > reach || height < -5 || steep < .25) return;
        float strength = (float)(Math.Pow(1 - Math.Max(0, height) / reach, 1.4) * steep); bool air = density > .02;
        Vec3d hit = below * ground;
        float scale = (float)power;
        if (pad) { _steam = 1; _drive = Math.Max(_drive, strength); _trench = (site!.BodyFixedDirection, east, ground, MathF.Max(scale, 1)); return; }
        Vector3 dust = air ? new(.60f, .50f, .37f) : new(.46f, .45f, .43f); Vec3d side = Side(up), other = Vec3d.Cross(up, side);
        _launchCarry += (float)(dt * 95 * strength);
        for (; _launchCarry >= 1; _launchCarry--)
        {
            double a = _pool.Next() * Math.PI * 2; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a); float speed = _pool.Range(10, 30) * MathF.Sqrt(scale);
            if (air) _pool.Add(new() { Position = hit + out_ * (1.5 * scale) + up * .4, Velocity = out_ * speed + up * _pool.Range(.5f, 3), Wind = Wind(hit, 0), Drag = 1.05f, Lift = .5f, Turbulence = 1.8f, Floor = ground + .3, Start = new(dust * 1.1f, .55f * strength), End = new(dust, .24f * strength),
                Life = _pool.Range(3, 6.5f), StartSize = 1.1f * scale, EndSize = _pool.Range(5, 10) * scale, Rotation = _pool.Next() * 40, FadeIn = .05f, Shape = SpriteShape.Smoke });
            // No air: grains fly flat, straight and fast, and fall without billowing.
            else _pool.Add(new() { Position = hit + out_ * (1.2 * scale), Velocity = out_ * (speed * 2.4) + up * _pool.Range(1, 6), Lift = -(float)(_body.GravitationalParameter / (ground * ground)), Floor = ground, Start = new(dust, .34f * strength), End = new(dust, .1f * strength),
                Life = _pool.Range(1.2f, 2.6f), StartSize = .7f * scale, EndSize = _pool.Range(2, 4) * scale, Rotation = _pool.Next() * 40, FadeIn = .04f, Shape = SpriteShape.Smoke });
        }
    }

    /// <summary>Exhaust and deluge steam rolling out of both ends of the flame trench, and for some seconds after liftoff.</summary>
    private void Billow(double dt)
    {
        _fire += ((_drive > 0 ? .3f + .7f * _drive : 0) - _fire) * (float)(1 - Math.Exp(-dt * (_drive > 0 ? 6 : 2.2)));
        if (_steam <= 0) return; float level = _drive > 0 ? .5f + .5f * _drive : _steam * _steam; if (_drive <= 0) _steam -= (float)(dt / 9); _drive = 0;
        var (pad, east, ground, scale) = _trench; Vec3d south = Vec3d.Cross(east, pad); float root = MathF.Sqrt(scale); _steamCarry += (float)(dt * 150 * level);
        for (; _steamCarry >= 1; _steamCarry--)
        {
            // The jet leaves each trench mouth flat and fast, then piles up on itself and rolls outward.
            double end = _pool.Next() < .5f ? -1 : 1; Vec3d mouth = pad * (ground - 2.5) + east * (end * (LaunchComplexVisuals.TrenchHalfLength - _pool.Range(1, 9))) + south * _pool.Range(-3.4f, 3.4f);
            float speed = _pool.Range(16, 58) * (.35f + .65f * level) * root, white = _pool.Range(.84f, 1f);
            _pool.Add(new() { Position = mouth, Velocity = east * (end * speed) + pad * (_pool.Range(2, 13) * root) + south * (_pool.Range(-15, 15) * (.4f + .6f * level)), Wind = Wind(mouth, 0), Drag = _pool.Range(.42f, .75f), Lift = .24f, Turbulence = 2.4f, Floor = ground + 1,
                Start = new(white, white * .99f, white * .97f, .95f * (.45f + .55f * level)), End = new(white * .95f, white * .95f, white * .95f, .46f), Life = _pool.Range(17, 30), StartSize = 2.6f * root, EndSize = _pool.Range(17, 34) * root, Rotation = _pool.Next() * 40, FadeIn = .012f, Shape = SpriteShape.Smoke });
            if (_pool.Next() < _fire * .14f) _pool.Add(new() { Position = mouth, Velocity = east * (end * speed * 1.2) + pad * _pool.Range(3, 12), Drag = 1.1f, Turbulence = 3, Floor = ground + 1, Start = new(7, 4.2f, 1.7f, .9f), End = new(1.2f, .35f, .08f, 0), Life = _pool.Range(.4f, 1.1f), StartSize = 2.2f * root, EndSize = 8 * root, Rotation = _pool.Next() * 40, FadeIn = .02f, Shape = SpriteShape.Smoke });
            if (_pool.Next() > .55f) continue;
            // What spills over the launch table hugs the concrete.
            double a = _pool.Next() * Math.PI * 2; Vec3d out_ = east * Math.Cos(a) + south * Math.Sin(a);
            _pool.Add(new() { Position = pad * (ground + .8) + out_ * (2.2 + scale), Velocity = out_ * (_pool.Range(9, 34) * (.35f + .65f * level)) + pad * _pool.Range(.5f, 3), Wind = Wind(mouth, 0), Drag = .72f, Lift = .22f, Turbulence = 1.7f, Floor = ground + .8,
                Start = new(white, white * .99f, white * .98f, .7f * level), End = new(white * .95f, white * .95f, white * .95f, .30f), Life = _pool.Range(9, 18), StartSize = 1.2f * root, EndSize = _pool.Range(9, 17) * root, Rotation = _pool.Next() * 40, FadeIn = .02f, Shape = SpriteShape.Smoke });
        }
    }

    /// <summary>Exhaust flames as seen by the smoke around them.</summary>
    private ReadOnlySpan<SmokeGlow> Glows(FlightSession session, double alpha, in Vec3d centre, in QuatD orientation)
    {
        int count = 0; double time = session.Clock.CurrentSeconds;
        foreach (var craft in session.Crafts.Each())
        {
            if (craft.Engines.Count == 0) continue; var vessel = session.VesselOf(craft); if (vessel.Parent != _body) continue; QuatD attitude = vessel.ParentRelativeAttitude(time).Orientation; Vec3d origin = FlightView.RenderPosition(session, vessel, alpha) - attitude.Rotate(vessel.CenterOfMass);
            foreach (var engine in craft.Engines.Each())
            {
                float throttle = craftVisuals.ShownThrottle(craft.VesselName, engine.Part.Id); if (throttle < .02f || count == _glows.Length - 2) continue; double d = PartRules.Diameter(engine.Part.Definition.Bottom); Vector3 core = CraftVisuals.StyleOf(engine.Part.Definition).Core;
                _glows[count++] = new(origin + attitude.Rotate(engine.Position - engine.Direction * (d * 4)), core * (throttle * 1.5f / Math.Max(core.X, core.Z)), (float)(6 + d * 7));
            }
        }
        if (_fire > .02f) foreach (int end in new ReadOnlySpan<int>([-1, 1]))
            _glows[count++] = new(centre + orientation.Rotate(_trench.Pad * (_trench.Ground - 1) + _trench.East * (end * (LaunchComplexVisuals.TrenchHalfLength - 2))), new Vector3(1.5f, .72f, .24f) * _fire, 20 * _trench.Scale);
        return _glows.AsSpan(0, count);
    }

    private void Aerodynamics(FlightSession session, double dt)
    {
        var t = session.Telemetry; bool intact = session.Active.Condition != HullCondition.Destroyed;
        float vapour = intact && t.AirDensity > .18 ? (float)(Math.Exp(-Math.Pow((t.Mach - 1.0) / .055, 2)) * Math.Clamp((t.AirDensity - .18) / .5, 0, 1)) : 0;
        _vapour += (vapour - _vapour) * (float)(1 - Math.Exp(-dt * 7)); _plasma += ((intact ? (float)EffectLight.HeatLevel(t.HeatFlux, t.SurfaceSpeed) : 0) - _plasma) * (float)(1 - Math.Exp(-dt * 3));
        if (_plasma < .12f) return;
        // Ablated embers streaming back in the wake.
        Vec3d back = -AirVelocity(t.Position, t.Velocity).Normalized(), at = ToAir(t.Position); double r = session.Active.Loadout.RadiusMeters; Vec3d side = Side(back), other = Vec3d.Cross(back, side);
        for (int i = 0; i < 2; i++)
        {
            if (_pool.Next() > _plasma) continue; double a = _pool.Next() * Math.PI * 2; Vec3d ring = (side * Math.Cos(a) + other * Math.Sin(a)) * (r * _pool.Range(.6f, 1.3f));
            _pool.Add(new() { Position = at + ring + back * (session.Active.Loadout.HeightMeters * _pool.Range(-.35f, .5f)), Velocity = -back * (t.SurfaceSpeed - _pool.Range(4, 22)) + ring * _pool.Range(1, 5) + _pool.Direction() * 5, Drag = _pool.Range(.012f, .05f), Turbulence = 26, Start = new(6, 2.4f, .7f, .9f), End = new(2, .3f, .05f, 0), Life = _pool.Range(.3f, .9f), StartSize = .032f, EndSize = .010f, Streak = .022f, Blend = SpriteBlend.Additive });
        }
    }

    private void Smoulder(double dt)
    {
        if (_smoulder <= 0) return; _smoulder -= dt; float left = (float)Math.Min(1, _smoulder / 12); if (_body!.Atmosphere is null) return; _launchCarry += (float)(dt * 11);
        for (; _launchCarry >= 1; _launchCarry--)
        {
            Vec3d up = _smoulderAt.Normalized(); float size = (float)_smoulderSize;
            _pool.Add(new() { Position = _smoulderAt + _pool.Direction() * (size * .6) + up * .5, Velocity = up * _pool.Range(3, 6) + _pool.Direction(), Wind = Wind(_smoulderAt, 60) * 1.6, Drag = .25f, Lift = .7f, Turbulence = 1.1f, Floor = _smoulderAt.Length, Start = new(.07f, .065f, .06f, .62f * left), End = new(.20f, .20f, .20f, .2f * left),
                Life = _pool.Range(6, 10), StartSize = size * .45f, EndSize = size * 2.4f, Rotation = _pool.Next() * 40, FadeIn = .05f, Shape = SpriteShape.Smoke });
            if (_pool.Next() < .6f * left) _pool.Add(new() { Position = _smoulderAt + _pool.Direction() * (size * .5), Velocity = up * _pool.Range(2, 4), Drag = .6f, Turbulence = 2, Start = new(5, 1.8f, .4f, .8f), End = new(1.4f, .2f, .04f, .2f), Life = _pool.Range(.4f, .9f), StartSize = size * .28f, EndSize = size * .1f, Rotation = _pool.Next() * 40, FadeIn = .1f, Shape = SpriteShape.Smoke, Blend = SpriteBlend.Additive });
        }
    }

    // ---- events -----------------------------------------------------------

    /// <summary>Starts one-shot effects. Safe to call for any event.</summary>
    internal void On(FlightEvent e, FlightSession session)
    {
        if (_body is null || _body != session.Vessel.Parent) { _body = session.Vessel.Parent; _time = session.Clock.CurrentSeconds; }
        else Advance(session.Clock.CurrentSeconds);
        FlightCraft? craft = null; foreach (var c in session.Crafts.Each()) if (c.VesselName == e.Subject) craft = c;
        if (craft is null || session.VesselOf(craft).Parent != _body) return;
        var vessel = session.VesselOf(craft); var state = vessel.ParentRelativeState(session.Clock.CurrentSeconds); QuatD orientation = vessel.ParentRelativeAttitude(session.Clock.CurrentSeconds).Orientation; double radius = craft.Loadout.RadiusMeters;
        switch (e.Kind)
        {
            case FlightEventKind.Destroyed: Explosion(state, Math.Clamp(1.2 + .35 * Math.Pow(vessel.MassKg / 1000, .42) + craft.Loadout.FuelKg * 1e-4, 1.2, 9), radius); break;
            case FlightEventKind.Touchdown when craft.Condition != HullCondition.Destroyed: Touchdown(state, e.Magnitude, radius); break;
            case FlightEventKind.Splashdown: Splash(state, e.Magnitude, radius); break;
            case FlightEventKind.FairingJettisoned when Site() is { } part: Separation(state.Velocity, state.Position + At(part, PartDimensions.Height(part.Definition)), orientation.Rotate(Vec3d.UnitY), PartDimensions.Radius(part.Definition), 40); break;
            case FlightEventKind.PartFailed or FlightEventKind.Damaged or FlightEventKind.StructuralFailure: Sparks(state.Position + (Site() is { } hurt ? At(hurt, 0) : Vec3d.Zero), state.Velocity, 50, radius * .7); break;
            case FlightEventKind.ParachuteDeployed when Site() is { } pack && craft.Loadout.Status[pack.Index].Phase == PartPhase.Reefed: Puff(state, At(pack, PartDimensions.Height(pack.Definition)), 10, .5f); break;
            case FlightEventKind.ChuteTorn when Site() is { } torn: Shreds(state, At(torn, 0), orientation.Rotate(Vec3d.UnitY)); break;
        }
        InstalledPart? Site() => e.Data is { } id && craft.Loadout.Has(id) ? craft.Loadout[id] : null;
        Vec3d At(InstalledPart part, double height) => orientation.Rotate(part.Pose.Position + part.Pose.Orientation.Rotate(Vec3d.UnitY * height) - vessel.CenterOfMass);
    }

    private bool Dense(in Vec3d position) => (_body!.Atmosphere?.DensityAt(position.Length - _body.Radius) ?? 0) > .02;

    /// <summary>Pyrotechnic joint letting go: a ring of gas and sparks around <paramref name="axis"/>.</summary>
    private void Separation(in Vec3d velocity, in Vec3d at, in Vec3d axis, double radius, int count)
    {
        Vec3d x = Side(axis), z = Vec3d.Cross(axis, x), stream = Vec3d.Cross(_body!.Rotation?.AngularVelocity ?? Vec3d.Zero, at); float r = (float)radius, drag = (float)(_body.Atmosphere?.DensityAt(at.Length - _body.Radius) ?? 0) * 2.5f;
        for (int i = 0; i < count; i++)
        {
            double a = Math.PI * 2 * (i + _pool.Next()) / count; Vec3d out_ = x * Math.Cos(a) + z * Math.Sin(a); Vec3d from = at + out_ * radius;
            // A flat, fast ring that thins almost at once.
            _pool.Add(new() { Space = ParticleSpace.Orbit, Position = from, Velocity = velocity + out_ * _pool.Range(5, 13) + axis * _pool.Range(-1.6f, 1.6f), Wind = stream, Drag = drag, Start = new(1.25f, 1.12f, .95f, .55f), End = new(.8f, .82f, .85f, .06f), Life = _pool.Range(.5f, 1.3f), StartSize = .14f * r + .08f, EndSize = 1.5f * r + .6f, Rotation = _pool.Next() * 40, FadeIn = .02f, Shape = SpriteShape.Smoke });
            if (i % 2 == 0) _pool.Add(new() { Space = ParticleSpace.Orbit, Position = from, Velocity = velocity + out_ * _pool.Range(8, 26) + axis * _pool.Range(-6, 6), Wind = stream, Drag = drag * .5f, Start = new(7, 3.6f, 1.2f, 1), End = new(2.4f, .5f, .08f, .6f), Life = _pool.Range(.35f, 1.1f), StartSize = .022f, EndSize = .012f, Streak = .035f, Blend = SpriteBlend.Additive });
        }
        _pool.Add(new() { Space = ParticleSpace.Orbit, Position = at, Velocity = velocity, Start = new(3.2f, 2.3f, 1.4f, .9f), End = new(.8f, .3f, .1f, 0), Life = .16f, StartSize = r * 3.4f, EndSize = r * 4.2f, FadeIn = .01f, Blend = SpriteBlend.Additive });
        for (int i = 0; i < count / 10; i++)
        { double a = Math.PI * 2 * (i + _pool.Next()) / (count / 10); Vec3d out_ = x * Math.Cos(a) + z * Math.Sin(a); Throw(at + out_ * radius, velocity + out_ * _pool.Range(3, 8) + axis * _pool.Range(-2, 2), .10 * radius + .05, 7, 0, false, 2); }
    }

    /// <summary>A canopy coming apart: cloth-coloured rags left behind in the airstream.</summary>
    private void Shreds(in OrbitalState state, in Vec3d offset, in Vec3d axis)
    {
        Vec3d at = ToAir(state.Position + offset), drift = AirVelocity(state.Position, state.Velocity), up = AirDirection(axis);
        for (int i = 0; i < 40; i++) _pool.Add(new() { Position = at + up * _pool.Range(3, 12) + _pool.Direction() * 2, Velocity = drift * .7 + _pool.Direction() * _pool.Range(3, 14), Wind = Wind(at, at.Length - _body!.Radius), Drag = 1.6f, Lift = -1.5f, Turbulence = 5,
            Start = i % 3 == 0 ? new(.8f, .8f, .78f, .95f) : new(.8f, .25f, .035f, .95f), End = i % 3 == 0 ? new(.8f, .8f, .78f, .8f) : new(.8f, .25f, .035f, .8f), Life = _pool.Range(2, 5), StartSize = _pool.Range(.15f, .5f), EndSize = _pool.Range(.12f, .4f), Rotation = _pool.Next() * 40, FadeIn = .01f, Shape = SpriteShape.Smoke });
    }

    /// <summary>Hitting water: a crown of spray, then mist drifting off.</summary>
    private void Splash(in OrbitalState state, double speed, double radius)
    {
        Vec3d at = ToAir(state.Position), up = at.Normalized(), side = Side(up), other = Vec3d.Cross(up, side); double sea = _body!.Radius + (_body.SeaLevelAltitude ?? 0); float force = (float)Math.Clamp(.5 + speed / 9, .6, 3), r = (float)radius, fall = -(float)(_body.GravitationalParameter / (sea * sea));
        int count = (int)(50 + 50 * force);
        for (int i = 0; i < count; i++)
        {
            double a = Math.PI * 2 * (i + _pool.Next()) / count; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a); Vec3d from = up * (sea + .1) + out_ * (radius * _pool.Range(.8f, 1.2f));
            _pool.Add(new() { Position = from, Velocity = out_ * (_pool.Range(1.5f, 5) * force) + up * (_pool.Range(3, 9) * force), Drag = .35f, Lift = fall, Floor = sea, Start = new(.86f, .92f, .95f, .62f), End = new(.8f, .88f, .92f, .10f), Life = _pool.Range(.8f, 1.5f) * MathF.Sqrt(force), StartSize = .16f * r + .08f, EndSize = (.7f + r) * MathF.Sqrt(force), Rotation = _pool.Next() * 40, FadeIn = .02f, Shape = SpriteShape.Smoke });
            if (i % 3 == 0) _pool.Add(new() { Position = from, Velocity = out_ * (_pool.Range(1, 3) * force) + up * _pool.Range(.3f, 1.2f), Wind = Wind(at, 0) * .6, Drag = 1, Lift = .1f, Turbulence = .8f, Floor = sea, Start = new(.9f, .93f, .95f, .34f), End = new(.9f, .93f, .95f, .06f), Life = _pool.Range(3, 7), StartSize = .5f + r * .5f, EndSize = 3 + r * 3 * force, Rotation = _pool.Next() * 40, FadeIn = .1f, Shape = SpriteShape.Smoke });
        }
    }

    private void Puff(in OrbitalState state, in Vec3d offset, int count, float size)
    { for (int i = 0; i < count; i++) _pool.Add(new() { Space = ParticleSpace.Orbit, Position = state.Position + offset, Velocity = state.Velocity + _pool.Direction() * _pool.Range(1, 5), Start = new(.9f, .9f, .9f, .5f), End = new(.8f, .8f, .8f, .1f), Life = _pool.Range(.6f, 1.4f), StartSize = size * .4f, EndSize = size * 3, Rotation = _pool.Next() * 40, FadeIn = .03f, Shape = SpriteShape.Smoke }); }

    private void Sparks(in Vec3d at, in Vec3d velocity, int count, double radius)
    { for (int i = 0; i < count; i++) { Vec3d d = _pool.Direction(); _pool.Add(new() { Space = ParticleSpace.Orbit, Position = at + d * radius, Velocity = velocity + d * _pool.Range(4, 18), Start = new(7, 3.4f, 1, 1), End = new(2, .4f, .06f, .5f), Life = _pool.Range(.4f, 1.3f), StartSize = .025f, EndSize = .01f, Streak = .035f, Blend = SpriteBlend.Additive }); } }

    private void Touchdown(in OrbitalState state, double speed, double radius)
    {
        Vec3d at = ToAir(state.Position), up = at.Normalized(), side = Side(up), other = Vec3d.Cross(up, side); double ground = _body!.SurfaceRadiusAt(up); bool air = Dense(state.Position); float force = (float)Math.Clamp(.35 + speed / 6, .4, 1.6);
        Vector3 dust = air ? new(.60f, .51f, .39f) : new(.46f, .45f, .43f); int count = (int)(26 + 34 * force);
        for (int i = 0; i < count; i++)
        {
            double a = Math.PI * 2 * (i + _pool.Next()) / count; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a);
            _pool.Add(new() { Position = up * (ground + .15) + out_ * (radius * _pool.Range(.7f, 1.6f)), Velocity = out_ * (_pool.Range(2.5f, 9) * force) + up * _pool.Range(.4f, 2.2f), Wind = air ? Wind(at, 0) * .5 : Vec3d.Zero, Drag = air ? 1.3f : 0, Lift = air ? .15f : -(float)(_body.GravitationalParameter / (ground * ground)), Turbulence = air ? 1 : 0, Floor = ground + .1,
                Start = new(dust, .5f), End = new(dust, .12f), Life = _pool.Range(1.6f, 4.2f), StartSize = .3f + .3f * (float)radius, EndSize = (1.3f + (float)radius * 1.5f) * force, Rotation = _pool.Next() * 40, FadeIn = .05f, Shape = SpriteShape.Smoke });
        }
    }

    private void Explosion(in OrbitalState state, double size, double radius)
    {
        Vec3d at = ToAir(state.Position), up = at.Normalized(), drift = AirVelocity(state.Position, state.Velocity); double ground = _body!.SurfaceRadiusAt(up), height = at.Length - ground; bool air = Dense(state.Position), low = height < size * 5; float s = (float)size;
        if (low) { drift = Vec3d.Zero; at = up * (ground + Math.Max(height * .4, 1)); }
        double floor = height < 3000 ? ground + .2 : 0; float gravity = -(float)(_body.GravitationalParameter / at.LengthSquared);
        _pool.Add(new() { Position = at, Velocity = drift, Start = new(26, 22, 16, 1), End = new(6, 2.6f, .8f, 0), Life = .28f, StartSize = s * 5.5f, EndSize = s * 7.5f, FadeIn = .01f, Shape = SpriteShape.Flare, Blend = SpriteBlend.Additive });
        _pool.Add(new() { Position = at, Velocity = drift, Start = new(9, 5.5f, 2.6f, 1), End = new(2, .5f, .1f, 0), Life = .5f, StartSize = s * 3.2f, EndSize = s * 4.6f, FadeIn = .01f, Blend = SpriteBlend.Additive });
        for (int i = 0; i < 70; i++)
        {
            Vec3d d = _pool.Direction(); if (low && Vec3d.Dot(d, up) < 0) d -= up * (Vec3d.Dot(d, up) * 1.6); float heat = _pool.Range(.7f, 1.25f), fast = _pool.Range(.25f, 1);
            _pool.Add(new() { Position = at + d * (size * .3), Velocity = drift + d * (size * 6.5 * fast) + up * (low ? size * 1.2 : 0), Wind = air ? Wind(at, Math.Max(0, height)) : drift, Drag = air ? 2.1f : .35f, Lift = air ? 2.6f : 0, Turbulence = s * .8f, Floor = floor, Start = new(9 * heat, 3.9f * heat, 1.05f * heat, .95f), End = air ? new(.05f, .045f, .04f, .55f) : new(.6f, .08f, .01f, 0),
                Life = _pool.Range(1.4f, 3.4f) * (.7f + .1f * s), StartSize = s * .42f, EndSize = s * _pool.Range(1.2f, 2.1f), Rotation = _pool.Next() * 40, FadeIn = .015f, Shape = SpriteShape.Smoke });
        }
        for (int i = 0; i < (air ? 46 : 0); i++)
        {
            Vec3d d = _pool.Direction(); if (low && Vec3d.Dot(d, up) < 0) d -= up * (Vec3d.Dot(d, up) * 1.8);
            _pool.Add(new() { Position = at + d * (size * .6), Velocity = drift * .5 + d * (size * 3.4 * _pool.Next()) + up * _pool.Range(1, 6), Wind = Wind(at, Math.Max(0, height)), Drag = .8f, Lift = 1.1f, Turbulence = 1.8f, Floor = floor, Start = new(.09f, .08f, .075f, 0.1f), End = new(.17f, .165f, .16f, .9f), Life = _pool.Range(5, 11), StartSize = s * .7f, EndSize = s * _pool.Range(2.4f, 4), Rotation = _pool.Next() * 40, FadeIn = .22f, Shape = SpriteShape.Smoke });
        }
        for (int i = 0; i < 130; i++)
        {
            Vec3d d = _pool.Direction(); if (low && Vec3d.Dot(d, up) < 0) d -= up * (Vec3d.Dot(d, up) * 2);
            _pool.Add(new() { Position = at, Velocity = drift + d * (size * _pool.Range(4, 21)), Drag = air ? .5f : 0, Lift = gravity, Floor = floor, Start = new(9, 4.6f, 1.4f, 1), End = new(2.4f, .45f, .06f, .7f), Life = _pool.Range(.8f, 3.2f), StartSize = .055f + .012f * s, EndSize = .02f, Streak = .045f, Blend = SpriteBlend.Additive });
        }
        if (low && air) for (int i = 0; i < 44; i++)
        {
            double a = Math.PI * 2 * (i + _pool.Next()) / 44; Vec3d side = Side(up), out_ = side * Math.Cos(a) + Vec3d.Cross(up, side) * Math.Sin(a);
            _pool.Add(new() { Position = up * (ground + .4) + out_ * size, Velocity = out_ * (size * _pool.Range(7, 10)), Drag = 1.9f, Lift = .2f, Turbulence = 1.4f, Floor = ground + .3, Start = new(.66f, .56f, .43f, .5f), End = new(.6f, .52f, .42f, .1f), Life = _pool.Range(2, 4.5f), StartSize = s * .4f, EndSize = s * 1.9f, Rotation = _pool.Next() * 40, FadeIn = .04f, Shape = SpriteShape.Smoke });
        }
        for (int i = 0; i < 26; i++)
        { Vec3d d = _pool.Direction(); if (low && Vec3d.Dot(d, up) < 0) d -= up * (Vec3d.Dot(d, up) * 1.7); Throw(at + d * (radius * .8), drift + d * (size * _pool.Range(2, 9)) + up * (low ? size * 1.5 : 0), _pool.Range(.10f, .34f) * (.6 + radius * .7), low ? 240 : 30, .9f, true, i % 3); }
        if (low && air) { _smoulder = 45; _smoulderAt = up * ground; _smoulderSize = Math.Max(1.2, radius * 1.3); }
    }

    // ---- tumbling debris ----------------------------------------------------

    private void Throw(in Vec3d position, in Vec3d velocity, double size, float life, float heat, bool airFrame, int model)
    {
        if (_debrisCount == MaxDebris) { Array.Copy(_debris, 1, _debris, 0, MaxDebris - 1); _debrisCount--; }
        Vec3d at = airFrame ? position : ToAir(position), v = airFrame ? velocity : AirVelocity(position, velocity);
        _debris[_debrisCount++] = new() { Position = at, Velocity = v, Axis = _pool.Direction(), Spin = _pool.Range(2, 14), Size = size, Life = life, Heat = heat, Model = model, Floor = at.Length - _body!.Radius < 60000 ? _body.SurfaceRadiusAt(at.Normalized()) : 0 };
    }

    private void StepDebris(double dt)
    {
        for (int i = 0; i < _debrisCount;)
        {
            ref var d = ref _debris[i]; d.Age += (float)dt; if (d.Age > d.Life) { _debris[i] = _debris[--_debrisCount]; continue; }
            d.Heat *= (float)Math.Exp(-dt * .5); i++; if (d.Resting) continue;
            double r = d.Position.Length; Vec3d up = d.Position / r; d.Velocity -= up * (_body!.GravitationalParameter / (r * r) * dt);
            // The frame turns with the body; over a few seconds only fast debris would notice.
            if (_body.Rotation is { } rotation) d.Velocity -= Vec3d.Cross(rotation.SpinAxis * rotation.AngularVelocity.Length, d.Velocity) * (2 * dt);
            double density = _body.Atmosphere?.DensityAt(r - _body.Radius) ?? 0; d.Velocity *= Math.Exp(-density * .06 * dt); d.Position += d.Velocity * dt; d.Angle += d.Spin * dt;
            if (d.Floor <= 0 || d.Position.Length > d.Floor + d.Size * .25) continue;
            d.Position = d.Position.Normalized() * (d.Floor + d.Size * .25); double sink = Vec3d.Dot(d.Velocity, up); d.Velocity = (d.Velocity - up * sink) * .55 - up * (sink * .28); d.Spin *= .5; if (d.Velocity.Length < 1.2) d.Resting = true;
        }
    }

    // ---- drawing --------------------------------------------------------------

    /// <param name="lead">Seconds to extrapolate past the last tick (negative when interpolating behind it).</param>
    internal void Draw(FlightSession session, FlightCamera camera, double alpha, double lead)
    {
        if (_body is null || _body != session.Vessel.Parent) return;
        double time = session.Clock.CurrentSeconds; Vec3d centre = _body.AbsolutePosition(time); QuatD orientation = Orientation(_body, time); Vec3d relative = session.Telemetry.Position;
        Vector3 sun = EffectLight.Sun(session, _body, relative, time);
        if (_pool.Count > 0) _pool.Draw(services.Renderer, centre, orientation, lead, sun * SteamBrightness, AirVelocity(relative, session.Telemetry.Velocity), session.Telemetry.Velocity, Glows(session, alpha, centre, orientation));
        if (_debrisCount > 0) DrawDebris(centre, orientation, lead);
        if (_vapour > .02f || _plasma > .02f) DrawShock(session, alpha, sun);
    }

    private void DrawShock(FlightSession session, double alpha, Vector3 sun)
    {
        var craft = session.Active; var vessel = session.Vessel; double time = session.Clock.CurrentSeconds; QuatD attitude = vessel.ParentRelativeAttitude(time).Orientation; Vec3d origin = FlightView.RenderPosition(session, vessel, alpha) - attitude.Rotate(vessel.CenterOfMass);
        if (session.Telemetry.SurfaceSpeed < 1) return; Vec3d flow = -session.Telemetry.SurfaceVelocity.Normalized(), axis = attitude.Rotate(Vec3d.UnitY); double height = craft.Loadout.HeightMeters, radius = craft.Loadout.RadiusMeters, along = Vec3d.Dot(axis, flow);
        // The end that meets the air first, and how broad the craft looks from there.
        Vec3d nose = origin + axis * (along < 0 ? height : 0); double broad = Math.Sqrt(1 - along * along), face = radius * (1 - broad) + Math.Min(height * .42, radius * 3) * broad;
        if (broad > .5) nose = origin + axis * (height / 2) - flow * radius;
        if (_plasma > .02f)
        {
            float level = _plasma; Vector3 core = Vector3.Lerp(new(3.4f, 1.1f, .35f), new(8.0f, 4.2f, 2.0f), level), edge = Vector3.Lerp(new(1.0f, .16f, .05f), new(2.4f, .46f, .16f), level);
            EffectLight.Add(services.Renderer, nose + flow * -(face * .4), core * (.30f * level), (float)(face * 7));
            services.Renderer.DrawPlasma(nose, flow, (float)face * 1.08f, (float)(height * Math.Abs(along) + radius * 2 * broad), level, core, edge, 17);
        }
        if (_vapour > .02f)
        {
            double y = 0, widest = 0; foreach (var part in craft.Loadout.Parts.Each()) { double d = Math.Max(PartRules.Diameter(part.Definition.Top), PartRules.Diameter(part.Definition.Bottom)), top = part.Pose.Position.Y + PartDimensions.Height(part.Definition); if (d > widest + .01 || d > widest - .01 && top > y) { widest = d; y = top; } }
            services.Renderer.DrawVapourCone(origin + axis * (y - radius * .5), flow, (float)radius, _vapour, sun * 1.6f, 29);
        }
    }

    private void DrawDebris(in Vec3d centre, in QuatD orientation, double lead)
    {
        _debrisModels ??= [Shard(0), Shard(1), Shard(2)];
        for (int i = 0; i < _debrisCount; i++)
        {
            ref readonly var d = ref _debris[i]; var (mesh, material) = _debrisModels[d.Model];
            services.Renderer.DrawMesh(mesh, material with { Heat = d.Heat }, new WorldTransform(centre + orientation.Rotate(d.Position + (d.Resting ? Vec3d.Zero : d.Velocity * lead)), orientation * QuatD.FromAxisAngle(d.Axis, d.Angle), d.Size));
        }
    }

    private (Mesh, SurfaceMaterial) Shard(int kind)
    {
        var kit = new MeshKit();
        if (kind == 0) { kit.Patch(_ => 2.2, -.9, .7, -.42, .5, .06, 4, 2, .5); kit.Patch(_ => 2.12, -.5, -.42, -.42, .5, .16, 4); kit.Frame = Matrix4x4.Identity; }
        else if (kind == 1) { kit.Rod(new(-1, -.2f, 0), new(1, .3f, .1f), .09, 8); kit.Rod(new(-.6f, .2f, .5f), new(.7f, -.3f, -.4f), .07, 8); kit.Box(-.25, .3, -.3, .2, -.3, .25); }
        else { kit.Beam(new(-.9f, 0, 0), new(.9f, .1f, 0), .16, .34); kit.Cylinder(-.1, .2, .16, 8); }
        if (kind == 0) { var mesh = kit.Build(); for (int i = 0; i < mesh.VertexCount; i++) mesh.Positions[i].X -= 2.2f; return (services.Renderer.CreateMesh(mesh), Finishes.White with { BaseColor = new(.34f, .33f, .32f, 1) }); }
        return (services.Renderer.CreateMesh(kit.Build()), kind == 1 ? Finishes.Soot : Finishes.Titanium);
    }

    public void Dispose() { if (_debrisModels is not null) foreach (var (mesh, _) in _debrisModels) mesh.Dispose(); }
}
