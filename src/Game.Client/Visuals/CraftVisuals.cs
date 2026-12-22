using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

/// <summary>Presentation state of one part. The defaults are a cold, folded, unlit part.</summary>
/// <param name="Deploy">0 stowed to 1 deployed, for anything with moving pieces.</param>
/// <param name="EngineHeat">0..1 nozzle temperature.</param>
/// <param name="SkinHeat">0..1 aerodynamic heating of the hull.</param>
/// <param name="Cabin">Brightness behind the windows and of lamps.</param>
/// <param name="Variant">Picks among liveries so stacked tanks do not repeat.</param>
internal readonly record struct PartPresentation(double Deploy, float EngineHeat = 0, float SkinHeat = 0, float Cabin = 0, int Variant = 0);

/// <summary>Vehicle meshes, exhaust and thruster jets.</summary>
internal sealed class CraftVisuals(GameServices services) : IDisposable
{
    private readonly record struct GpuSection(Mesh Mesh, SurfaceMaterial Material, string? Skin, int Node, SectionGlow Glow);
    private sealed class GpuModel(PartModel source) { internal readonly PartModel Source = source; internal GpuSection[]? Stowed, Deployed, Moving; }
    private sealed class EngineState { internal float Throttle, Heat, Spark, Expansion; internal double Floor; internal EngineReadout Last; internal bool Seen; }
    private sealed class CraftState { internal float SkinHeat; internal readonly Dictionary<string, EngineState> Engines = new(StringComparer.Ordinal); internal readonly Dictionary<string, double> Open = new(StringComparer.Ordinal); }

    private readonly Dictionary<PartDefinition, GpuModel> _models = [];
    private readonly Dictionary<PartShape, GpuModel> _shapes = [];
    private readonly Dictionary<string, Texture2D> _skins = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, int), string> _skinNames = [];
    private readonly Dictionary<string, CraftState> _states = new(StringComparer.Ordinal);

    /// <summary>Forgets smoothing state, e.g. after loading a save.</summary>
    internal void Reset() => _states.Clear();

    // ---- drawing parts ----------------------------------------------------

    /// <summary>Draws a vehicle anywhere: flight, hangar or menu backdrop.</summary>
    internal void DrawLoadout(CraftLoadout loadout, in Vec3d origin, in QuatD orientation, bool gearDeployed) =>
        DrawLoadout(loadout, origin, orientation, new PartPresentation(gearDeployed ? 1 : 0));

    internal void DrawLoadout(CraftLoadout loadout, in Vec3d origin, in QuatD orientation, in PartPresentation state)
    {
        for (int i = 0; i < loadout.Parts.Count; i++)
        {
            var part = loadout.Parts[i];
            DrawPart(part.Definition, new WorldTransform(origin + orientation.Rotate(part.Pose.Position), orientation * part.Pose.Orientation, 1), state with { Variant = Variant(loadout, i) });
        }
    }
    internal void DrawPart(PartDefinition part, in WorldTransform transform, bool gearDeployed) => DrawPart(part, transform, new PartPresentation(gearDeployed ? 1 : 0));

    internal void DrawPart(PartDefinition part, in WorldTransform transform, in PartPresentation state)
    {
        if (!_models.TryGetValue(part, out var model)) _models[part] = model = new(PartModels.Create(part));
        DrawModel(model, transform, state);
    }

    /// <summary>Draws a model that has no catalogue entry, for tools and galleries.</summary>
    internal void DrawShape(PartShape shape, in WorldTransform transform, in PartPresentation state)
    {
        if (!_shapes.TryGetValue(shape, out var model)) _shapes[shape] = model = new(PartModels.Create(shape));
        DrawModel(model, transform, state);
    }

    private void DrawModel(GpuModel model, in WorldTransform transform, in PartPresentation state)
    {
        bool moving = model.Source.Nodes.Count > 0 && state.Deploy is > 0 and < 1;
        // Resting poses are baked; only parts in motion pay for one draw per piece.
        var sections = moving ? model.Moving ??= Upload(model.Source)
            : state.Deploy >= 1 && model.Source.Nodes.Count > 0 ? model.Deployed ??= Upload(model.Source.Flatten(1)) : model.Stowed ??= Upload(model.Source.Flatten(0));
        foreach (ref readonly var section in sections.AsSpan())
        {
            var place = transform;
            if (section.Node > 0)
            {
                var (p, q, scale) = model.Source.Nodes[section.Node - 1](state.Deploy); if (scale <= 0) continue;
                place = new(transform.Position + transform.Rotation.Rotate(p) * transform.UniformScale, transform.Rotation * q, transform.UniformScale * scale);
            }
            var material = section.Material;
            if (section.Skin is { } skin) material = material with { Albedo = Skin(skin, state.Variant) };
            float heat = state.SkinHeat + state.EngineHeat * (section.Glow == SectionGlow.Nozzle ? 1 : section.Skin is "bell:vacuum" ? .42f : section.Skin is "bell:regen" ? .07f : 0);
            if (heat > .004f) material = material with { Heat = Math.Min(heat, 1) };
            if (section.Glow is SectionGlow.Window && state.Cabin > 0) material = material with { Emissive = new Vector3(1.7f, 1.15f, .62f) * state.Cabin };
            else if (section.Glow is SectionGlow.Lamp && state.Cabin > 0) material = material with { Emissive = new Vector3(7, 6.6f, 5.8f) * state.Cabin };
            services.Renderer.DrawMesh(section.Mesh, material, place);
        }
    }

    /// <summary>How many identical parts sit above this one in the list.</summary>
    private static int Variant(CraftLoadout loadout, int index)
    { int n = 0; for (int i = 0; i < index; i++) if (ReferenceEquals(loadout.Parts[i].Definition, loadout.Parts[index].Definition)) n++; return n % 3; }

    private static bool HasPart(CraftLoadout loadout, string id)
    { for (int i = 0; i < loadout.Parts.Count; i++) if (loadout.Parts[i].Id == id) return true; return false; }

    private GpuSection[] Upload(PartModel model) => model.Sections.Select(s => new GpuSection(services.Renderer.CreateMesh(s.Mesh), s.Material, s.Skin, s.Node, s.Glow)).ToArray();
    private Texture2D Skin(string name, int variant)
    {
        if (!_skinNames.TryGetValue((name, variant), out string? key)) _skinNames[(name, variant)] = key = name.Replace("{v}", variant.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        if (!_skins.TryGetValue(key, out var texture)) _skins[key] = texture = services.Renderer.CreateTexture(PartSkins.Create(key));
        return texture;
    }

    // ---- flight -------------------------------------------------------------

    /// <summary>Advances purely visual transients (nozzle heat, ignition flash, gear travel) by simulated seconds.</summary>
    internal void Update(FlightSession session, double dt)
    {
        float step = (float)dt;
        foreach (var craft in session.Crafts.Each())
        {
            if (!_states.TryGetValue(craft.VesselName, out var state)) _states[craft.VesselName] = state = new();
            for (int i = 0; i < craft.Loadout.Parts.Count; i++)
            {
                var part = craft.Loadout.Parts[i]; var (open, seconds) = Opening(session, craft, i); bool known = state.Open.TryGetValue(part.Id, out double shown);
                if (!known || shown != open) state.Open[part.Id] = known && seconds > 0 && dt < 5 ? shown + Math.Clamp(open - shown, -dt / seconds, dt / seconds) : open;
            }
            float flux = craft == session.Active ? (float)EffectLight.HeatLevel(session.Telemetry.HeatFlux) : 0;
            state.SkinHeat += (flux - state.SkinHeat) * (1 - MathF.Exp(-step * (flux > state.SkinHeat ? .9f : .35f)));
            foreach (var engine in state.Engines.Values) engine.Seen = false;
            foreach (var readout in craft.Engines.Each())
            {
                if (!state.Engines.TryGetValue(readout.Part.Id, out var engine)) state.Engines[readout.Part.Id] = engine = new();
                if (engine.Throttle < .02f && readout.Throttle > 0) engine.Spark = 1;
                engine.Seen = true; engine.Last = readout;
            }
            foreach (var engine in state.Engines.Values)
            {
                float target = engine.Seen ? (float)engine.Last.Throttle : 0;
                engine.Throttle += (target - engine.Throttle) * (1 - MathF.Exp(-step * (target > engine.Throttle ? 9 : 14)));
                if (target == 0 && engine.Throttle < .01f) engine.Throttle = 0;
                engine.Spark *= MathF.Exp(-step * 4.5f);
                engine.Heat += (target - engine.Heat) * (1 - MathF.Exp(-step * (target > engine.Heat ? .8f : .16f)));
            }
        }
    }

    /// <summary>How far open a part is according to the simulation, and how long the model takes to get there; 0 seconds follows at once.</summary>
    private static (double Open, double Seconds) Opening(FlightSession session, FlightCraft craft, int index) => craft.Loadout.Parts[index].Definition.Kind switch
    {
        PartKind.LandingGear => (craft.GearDeployed ? 1 : 0, 2.2),
        _ => (0, 0),
    };

    /// <summary>0..1 throttle actually shown for an engine, including spool-up and tail-off.</summary>
    internal float ShownThrottle(string vessel, string part) => _states.TryGetValue(vessel, out var s) && s.Engines.TryGetValue(part, out var e) ? e.Throttle : 0;

    internal void Draw(FlightSession session, FlightCraft craft, FlightCamera camera, double alpha)
    {
        var vessel = session.VesselOf(craft);
        Vec3d position = FlightView.RenderPosition(session, vessel, alpha);
        if (craft.Condition == HullCondition.Destroyed || (position - camera.Position).Length > craft.Loadout.HeightMeters * 10000) return;
        double time = session.Clock.CurrentSeconds; var body = vessel.Parent;
        QuatD orientation = vessel.ParentRelativeAttitude(time).Orientation;
        Vec3d origin = position - orientation.Rotate(vessel.CenterOfMass), relative = position - body.AbsolutePosition(time);
        _states.TryGetValue(craft.VesselName, out var state);
        float daylight = EffectLight.Daylight(session, body, relative, time), cabin = craft.IsDebris ? 0 : Math.Max(session.Controls.Lights ? 1 : 0, (1 - daylight) * .8f);
        double pressure = body.Atmosphere is { } air ? air.DensityAt(relative.Length - body.Radius) / 1.225 : 0;
        var look = new PartPresentation(0, 0, 0, cabin);
        Vec3d wind = craft == session.Active && session.Telemetry.SurfaceSpeed > 1 ? orientation.Conjugate().Rotate(session.Telemetry.SurfaceVelocity).Normalized() : Vec3d.UnitY;
        double low = double.MaxValue, high = double.MinValue;
        foreach (var part in craft.Loadout.Parts.Each()) { double along = Vec3d.Dot(part.Pose.Position, wind); low = Math.Min(low, along); high = Math.Max(high, along); }
        for (int i = 0; i < craft.Loadout.Parts.Count; i++)
        {
            var part = craft.Loadout.Parts[i]; float heat = 0, skin = 0;
            if (state is not null && state.Engines.TryGetValue(part.Id, out var engine)) heat = engine.Heat;
            // Windward parts take the brunt; the ones in the wake stay dark.
            if (state is { SkinHeat: > .01f }) skin = state.SkinHeat * (float)Math.Pow(high - low < .1 ? 1 : (Vec3d.Dot(part.Pose.Position, wind) - low) / (high - low), 1.6) * .5f;
            DrawPart(part.Definition, new WorldTransform(origin + orientation.Rotate(part.Pose.Position), orientation * part.Pose.Orientation, 1), look with { Deploy = state is not null && state.Open.TryGetValue(part.Id, out double open) ? open : Opening(session, craft, i).Open, EngineHeat = heat, SkinHeat = skin, Variant = Variant(craft.Loadout, i) });
        }
        if (state is not null) DrawExhaust(session, craft, state, origin, orientation, pressure, body, relative, time);
        if (!craft.IsDebris && session.Controls.Rcs) DrawThrusters(session, craft, vessel, origin, orientation);
        if (!craft.IsDebris && session.Controls.Lights) DrawRunningLights(craft, origin, orientation, time);
    }

    internal static PlumeStyle StyleOf(PartDefinition engine) => engine.Kind.ToString() == "SolidBooster" ? PlumeStyle.Solid : engine.Role switch
    {
        EngineRole.Vacuum => PlumeStyle.Hydrolox,
        EngineRole.HeavyLift => PlumeStyle.Kerolox with { Soot = .34f, Length = 48, Core = new(13f, 6.6f, 2.4f) },
        _ => PlumeStyle.Kerolox,
    };

    /// <summary>Plume widening from ambient pressure: each factor of ten less air opens it by a quarter.</summary>
    internal static float ExpansionAt(double pressureAtm) => (float)Math.Clamp(-Math.Log10(Math.Max(pressureAtm, 1e-9)) / 4, 0, 1);

    private void DrawExhaust(FlightSession session, FlightCraft craft, CraftState state, in Vec3d origin, in QuatD orientation, double pressure, CelestialBody body, in Vec3d relative, double time)
    {
        foreach (var engine in state.Engines.Values)
        {
            // A dropped stage takes its engines, and their state, out of this loadout.
            if (engine.Throttle <= .004f || !engine.Seen && !HasPart(craft.Loadout, engine.Last.Part.Id)) continue;
            Vec3d nozzle = origin + orientation.Rotate(engine.Last.Position), exhaust = -orientation.Rotate(engine.Last.Direction);
            Vec3d local = nozzle - body.AbsolutePosition(time); double drop = -Vec3d.Dot(exhaust, local.Normalized()), floor = 0;
            if (drop > .3 && relative.Length - body.Radius < 20000)
            {
                Vec3d direction = (body.Rotation?.ToBodyFixed(local, time) ?? local).Normalized();
                double gap = (local.Length - body.SurfaceRadiusAt(direction) + LaunchComplexVisuals.TrenchDepthAt(session.World, body.Name, direction, body.Radius)) / drop;
                if (gap is > 0 and < 60) floor = Math.Max(gap, .3);
            }
            var style = StyleOf(engine.Last.Part.Definition) with { Ignition = engine.Spark, Floor = (float)floor };
            DrawEngine(engine.Last.Part.Definition, nozzle, orientation, exhaust, engine.Throttle, ExpansionAt(pressure), style, engine.Last.Part.Id.GetHashCode(StringComparison.Ordinal));
        }
    }

    /// <summary>One plume per bell of an engine part whose origin is at <paramref name="origin"/>.</summary>
    internal void DrawEngine(PartDefinition part, in Vec3d origin, in QuatD orientation, in Vec3d exhaust, float throttle, float expansion, in PlumeStyle style, int seed)
    {
        if (part.Kind != PartKind.Engine)
        { services.Renderer.DrawPlume(new PlumeInstance(origin, exhaust, (float)(PartRules.Diameter(part.Bottom) * .32), throttle, expansion, style.Core, seed), style); return; }
        var bells = EngineLayout.Of(part);
        for (int i = 0; i < bells.Count; i++)
            services.Renderer.DrawPlume(new PlumeInstance(origin + orientation.Rotate(new Vec3d(bells[i].X, 0, bells[i].Z)), exhaust, (float)bells[i].ExitRadius * .94f, throttle, expansion, style.Core, seed + i * 131), style);
        if (bells.Count == 1) return;
        // A cluster's jets merge a little way down into one broad flame.
        double spread = 0; foreach (var bell in bells) spread = Math.Max(spread, Math.Sqrt(bell.X * bell.X + bell.Z * bell.Z) + bell.ExitRadius);
        if (style.Floor > 0 && style.Floor < spread * 3) return;
        var merged = style with { Core = style.Core * .42f, Edge = style.Edge * .55f, Diamonds = 0, Length = 19, Soot = style.Soot * .5f, Floor = style.Floor > 0 ? style.Floor - (float)(spread * 1.6) : 0 };
        services.Renderer.DrawPlume(new PlumeInstance(origin + exhaust * (spread * 1.6), exhaust, (float)(spread * .72), throttle, expansion, merged.Core, seed + 977), merged);
    }

    /// <summary>Attitude jets that would actually produce the commanded torque or translation.</summary>
    private void DrawThrusters(FlightSession session, FlightCraft craft, Vessel vessel, in Vec3d origin, in QuatD orientation)
    {
        Vec3d push = session.Controls.Translate, torque = vessel.ControlTorque;
        double inertia = vessel.Inertia is { } tensor ? Math.Max(tensor.Ixx, tensor.Izz) : 1;
        bool turning = torque.Length / inertia > .004, moving = push.Length > .05; if (!turning && !moving) return;
        if (turning) torque = torque.Normalized();
        foreach (var part in craft.Loadout.Parts.Each())
        {
            string kind = part.Definition.Kind.ToString(); if (kind is not ("Command" or "Rcs")) continue;
            double d = PartRules.Diameter(part.Definition.Bottom), h = PartDimensions.Height(part.Definition), y = kind == "Rcs" ? h / 2 : .205 * h;
            for (int i = 0; i < 4; i++)
            {
                double a = Math.PI / 4 + i * Math.PI / 2; Vec3d radial = new(Math.Cos(a), 0, Math.Sin(a)), side = new(-Math.Sin(a), 0, Math.Cos(a));
                Vec3d at = part.Pose.Position + part.Pose.Orientation.Rotate(radial * (d * .5) + Vec3d.UnitY * y), arm = at - vessel.CenterOfMass;
                for (int j = 0; j < 4; j++)
                {
                    Vec3d jet = part.Pose.Orientation.Rotate(j switch { 0 => Vec3d.UnitY, 1 => -Vec3d.UnitY, 2 => side, _ => -side }), effect = Vec3d.Cross(arm, -jet);
                    bool fires = moving && Vec3d.Dot(-jet, push) > .4 || turning && effect.Length > .05 && Vec3d.Dot(effect.Normalized(), torque) > .55;
                    if (!fires) continue;
                    Vec3d direction = orientation.Rotate((jet + part.Pose.Orientation.Rotate(radial) * .2).Normalized());
                    services.Renderer.DrawPlume(new PlumeInstance(origin + orientation.Rotate(at + jet * (.05 * d)), direction, (float)Math.Min(.05, .035 * d), .8f, .8f, Vector3.One, i * 7 + j), PlumeStyle.ColdGas with { Length = 26 });
                }
            }
        }
    }

    private void DrawRunningLights(FlightCraft craft, in Vec3d origin, in QuatD orientation, double time)
    {
        double height = craft.Loadout.HeightMeters; var top = craft.Loadout.Parts[0]; double r = PartRules.Diameter(top.Definition.Bottom) / 2, y = top.Pose.Position.Y;
        void Lamp(Vec3d at, Vector3 color, float size)
        { services.Renderer.DrawSprite(new Sprite(at, size, new Vector4(color, 1), 5, 0, SpriteShape.Flare), SpriteBlend.Additive); }
        Lamp(origin + orientation.Rotate(new Vec3d(r * 1.03, y, 0)), new(.2f, 3.2f, .6f), .35f); Lamp(origin + orientation.Rotate(new Vec3d(-r * 1.03, y, 0)), new(3.6f, .2f, .12f), .35f);
        double phase = time / 1.2 - Math.Floor(time / 1.2); if (phase < .08) Lamp(origin + orientation.Rotate(new Vec3d(0, height + .05, 0)), new(8, 8, 9), 1.2f);
    }

    public void Dispose()
    {
        foreach (var model in _models.Values.Concat(_shapes.Values))
            foreach (var set in new[] { model.Stowed, model.Deployed, model.Moving })
                if (set is not null) foreach (var section in set) section.Mesh.Dispose();
        foreach (var skin in _skins.Values) skin.Dispose();
        _models.Clear(); _shapes.Clear(); _skins.Clear();
    }
}

/// <summary>Sunlight estimates for things the renderer does not light itself.</summary>
internal static class EffectLight
{
    /// <summary>0 in the planet's shadow, 1 in full day, with a soft twilight.</summary>
    internal static float Daylight(FlightSession session, CelestialBody body, in Vec3d relative, double time)
    {
        if (body.Parent is null) return 1;
        Vec3d sun = (session.System.Root.AbsolutePosition(time) - body.AbsolutePosition(time)).Normalized(); double along = Vec3d.Dot(relative, sun);
        if (along > body.Radius * .06) return 1;
        double clear = (relative - sun * along).Length / body.Radius - 1;
        double t = Math.Clamp(along > 0 ? .55 + .45 * along / (body.Radius * .06) : .55 + clear / .03, 0, 1); return (float)(t * t * (3 - 2 * t));
    }

    /// <summary>The single place effects submit point lights. Colour 1 matches full sunlight close to the lamp.</summary>
    internal static void Add(SceneRenderer renderer, in Vec3d position, Vector3 color, float reach) => renderer.AddLight(position, color, reach);

    /// <summary>Colour of sunlight at a point: white overhead, warm near the horizon, blue-grey after dusk.</summary>
    internal static Vector3 Sun(FlightSession session, CelestialBody body, in Vec3d relative, double time)
    {
        float day = Daylight(session, body, relative, time); if (body.Parent is null) return Vector3.One;
        double elevation = Vec3d.Dot(relative.Normalized(), (session.System.Root.AbsolutePosition(time) - body.AbsolutePosition(time)).Normalized());
        float low = body.Atmosphere is null ? 0 : (float)Math.Clamp(1 - elevation / .30, 0, 1);
        var color = Vector3.Lerp(Vector3.One, new Vector3(1.05f, .62f, .36f), low * low);
        return color * (.02f + .98f * day);
    }

    /// <summary>Maps the engine's heat-flux proxy to 0..1: a normal ascent stays near zero, an orbital entry saturates.</summary>
    internal static double HeatLevel(double flux) { double t = Math.Clamp((Math.Log10(Math.Max(flux, 1)) - 8.15) / .75, 0, 1); return t * t * (3 - 2 * t); }
}
