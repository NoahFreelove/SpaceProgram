using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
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
/// <param name="Broken">Crushed or burnt out: drawn charred.</param>
internal readonly record struct PartPresentation(double Deploy, float EngineHeat = 0, float SkinHeat = 0, float Cabin = 0, int Variant = 0, bool Broken = false);

/// <summary>Vehicle meshes, exhaust and thruster jets.</summary>
internal sealed class CraftVisuals(GameServices services) : IDisposable
{
    private readonly record struct GpuSection(Mesh Mesh, SurfaceMaterial Material, string? Skin, int Node, SectionGlow Glow);
    private sealed class GpuModel(PartModel source) { internal readonly PartModel Source = source; internal GpuSection[]? Stowed, Deployed, Moving; }
    private sealed class EngineState { internal float Throttle, Heat, Spark; internal EngineReadout Last; internal bool Seen; }
    private sealed class CraftState { internal readonly Dictionary<string, EngineState> Engines = new(StringComparer.Ordinal); internal readonly Dictionary<string, double> Open = new(StringComparer.Ordinal); }

    private readonly Dictionary<PartDefinition, GpuModel> _models = [];
    private readonly Dictionary<PartShape, GpuModel> _shapes = [];
    private readonly Dictionary<string, Texture2D> _skins = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, int), string> _skinNames = [];
    private readonly Dictionary<string, CraftState> _states = new(StringComparer.Ordinal);

    /// <summary>Last word on the look of every surface drawn while it is set: a tint for ghosts and highlights.</summary>
    internal Func<SurfaceMaterial, SurfaceMaterial>? Restyle { get; set; }

    /// <summary>Paint liveries on other threads. A part seen for the first time is then plain for a moment instead of
    /// holding up the frame.</summary>
    internal bool PaintsInBackground { get; init; }
    private readonly Dictionary<string, Task<TextureData>> _painting = new(StringComparer.Ordinal);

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
            var material = section.Material; if (state.Broken) { var c = material.BaseColor; material = material with { BaseColor = new(c.X * .22f, c.Y * .20f, c.Z * .19f, c.W), Roughness = .9f }; }
            if (section.Skin is { } skin) material = material with { Albedo = Skin(skin, state.Variant) };
            float heat = state.SkinHeat + state.EngineHeat * (section.Glow == SectionGlow.Nozzle ? 1 : section.Skin is "bell:vacuum" ? .42f : section.Skin is "bell:regen" ? .07f : 0);
            if (heat > .004f) material = material with { Heat = Math.Min(heat, 1) };
            if (section.Glow is SectionGlow.Window && state.Cabin > 0) material = material with { Emissive = new Vector3(1.7f, 1.15f, .62f) * state.Cabin };
            else if (section.Glow is SectionGlow.Lamp && state.Cabin > 0) material = material with { Emissive = new Vector3(7, 6.6f, 5.8f) * state.Cabin };
            services.Renderer.DrawMesh(section.Mesh, Restyle?.Invoke(material) ?? material, place);
        }
    }

    /// <summary>How many identical parts sit above this one in its own stack, so strapped-on boosters match each other.</summary>
    private static int Variant(CraftLoadout loadout, int index)
    {
        var part = loadout.Parts[index]; Vec3d at = part.Pose.Position; int n = 0;
        for (int i = 0; i < loadout.Parts.Count; i++)
        { var other = loadout.Parts[i]; if (!ReferenceEquals(other.Definition, part.Definition)) continue; Vec3d p = other.Pose.Position; if (p.Y > at.Y + .01 && Math.Abs(p.X - at.X) + Math.Abs(p.Z - at.Z) < .01) n++; }
        return n % 3;
    }

    private static bool HasPart(CraftLoadout loadout, string id)
    { for (int i = 0; i < loadout.Parts.Count; i++) if (loadout.Parts[i].Id == id) return true; return false; }

    private GpuSection[] Upload(PartModel model) => model.Sections.Select(s => new GpuSection(services.Renderer.CreateMesh(s.Mesh), s.Material, s.Skin, s.Node, s.Glow)).ToArray();
    private Texture2D? Skin(string name, int variant)
    {
        if (!_skinNames.TryGetValue((name, variant), out string? key)) _skinNames[(name, variant)] = key = name.Replace("{v}", variant.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        if (_skins.TryGetValue(key, out var texture)) return texture;
        if (!PaintsInBackground) return _skins[key] = services.Renderer.CreateTexture(PartSkins.Create(key));
        if (!_painting.TryGetValue(key, out var paint)) _painting[key] = paint = Task.Run(() => PartSkins.Create(key));
        if (!paint.IsCompleted) return null;
        _painting.Remove(key); return _skins[key] = services.Renderer.CreateTexture(paint.Result);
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
    private static (double Open, double Seconds) Opening(FlightSession session, FlightCraft craft, int index)
    {
        ref readonly var status = ref craft.Loadout.Status[index]; double open = status.Phase == PartPhase.Deployed ? 1 : 0;
        return craft.Loadout.Parts[index].Definition.Kind switch
        {
            PartKind.LandingGear or PartKind.LandingLeg => (craft.GearDeployed && !status.Broken ? 1 : 0, 2.2),
            // The canopy follows the simulation; a torn or spent one leaves an open, empty can.
            PartKind.Parachute => (status.Phase switch { PartPhase.Reefed => .03 + .27 * status.Opening, PartPhase.Deployed => .35 + .65 * status.Opening, PartPhase.Lost or PartPhase.Spent => .021, _ => 0 }, 0),
            PartKind.SolarPanel => (open, 5), PartKind.Fairing => (open, 2.5),
            // Fragile booms stay folded until the air is gone.
            PartKind.Antenna or PartKind.Science => (InAir(session.VesselOf(craft)) ? 0 : 1, 3),
            _ => (0, 0),
        };
    }
    private static bool InAir(Vessel vessel) => vessel.Parent.Atmosphere is { } air && (vessel.Mode == VesselMode.Landed || vessel.Mode == VesselMode.Physics && air.DensityAt(vessel.PhysicsPosition.Length - vessel.Parent.Radius) > 1e-4);

    /// <summary>Visible glow of a hull at a temperature: dull red from about 800 K, white-hot near 1900 K.</summary>
    internal static float Incandescence(double kelvin) => (float)Math.Clamp((kelvin - 780) / 1150, 0, 1);

    /// <summary>0..1 throttle actually shown for an engine, including spool-up and tail-off.</summary>
    internal float ShownThrottle(string vessel, string part) => _states.TryGetValue(vessel, out var s) && s.Engines.TryGetValue(part, out var e) ? e.Throttle : 0;

    internal void Draw(FlightSession session, FlightCraft craft, FlightCamera camera, double alpha)
    {
        var vessel = session.VesselOf(craft);
        Vec3d position = FlightView.RenderPosition(session, vessel, alpha);
        if (craft.Condition == HullCondition.Destroyed || (position - camera.Position).Length > craft.Loadout.HeightMeters * 10000) return;
        double time = FlightView.TimeAt(session, alpha); var body = vessel.Parent;
        QuatD orientation = FlightView.RenderAttitude(session, vessel, alpha);
        Vec3d origin = position - orientation.Rotate(vessel.CenterOfMass), relative = position - body.AbsolutePosition(time);
        _states.TryGetValue(craft.VesselName, out var state);
        float daylight = EffectLight.Daylight(session, body, relative, time), cabin = craft.IsDebris || !craft.HasControl ? 0 : Math.Max(session.Controls.Lights ? 1 : 0, (1 - daylight) * .8f); bool lights = craft == session.Active && session.Telemetry.LightsOn;
        double pressure = body.Atmosphere is { } air ? air.DensityAt(relative.Length - body.Radius) / 1.225 : 0;
        var look = new PartPresentation(0, 0, 0, cabin); float collars = DockingLights.Of(session, craft);
        for (int i = 0; i < craft.Loadout.Parts.Count; i++)
        {
            var part = craft.Loadout.Parts[i]; ref readonly var status = ref craft.Loadout.Status[i]; float heat = 0;
            if (state is not null && state.Engines.TryGetValue(part.Id, out var engine)) heat = engine.Heat;
            DrawPart(part.Definition, new WorldTransform(origin + orientation.Rotate(part.Pose.Position), orientation * part.Pose.Orientation, 1), look with { Deploy = state is not null && state.Open.TryGetValue(part.Id, out double open) ? open : Opening(session, craft, i).Open, EngineHeat = heat, SkinHeat = Incandescence(status.TemperatureK), Variant = Variant(craft.Loadout, i), Broken = status.Broken, Cabin = part.Definition.Light is not null ? lights ? 1 : 0 : part.Definition.Docking is not null ? collars : cabin });
        }
        if (state is not null) DrawExhaust(session, craft, state, origin, orientation, pressure, body, relative, time);
        DrawThrusters(craft, origin, orientation); DockingLights.Draw(services.Renderer, session, craft, origin, orientation, collars);
        if (craft == session.Active && session.Controls.Lights && craft.HasControl) DrawRunningLights(craft, origin, orientation, time, lights);
    }

    internal static PlumeStyle StyleOf(PartDefinition engine) => engine.IsSolid ? PlumeStyle.Solid : engine.Role switch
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
            DrawEngine(engine.Last.Part.Definition, nozzle, orientation, exhaust, engine.Throttle, ExpansionAt(pressure), style, engine.Last.Part.Index * 37 + 11);
        }
    }

    /// <summary>One plume per bell of an engine part whose origin is at <paramref name="origin"/>.</summary>
    internal void DrawEngine(PartDefinition part, in Vec3d origin, in QuatD orientation, in Vec3d exhaust, float throttle, float expansion, in PlumeStyle style, int seed)
    {
        if (part.Kind != PartKind.Engine)
        { services.Renderer.DrawPlume(new PlumeInstance(origin, exhaust, (float)(PartRules.Diameter(part.Bottom) * .32), throttle, expansion, style.Core, seed), style); return; }
        var bells = EngineLayout.Of(part); double spread = 0; foreach (var bell in bells) spread = Math.Max(spread, Math.Sqrt(bell.X * bell.X + bell.Z * bell.Z) + bell.ExitRadius);
        bool merges = bells.Count > 1 && !(style.Floor > 0 && style.Floor < spread * 3); var single = merges ? style with { Length = style.Length * .34f } : style;
        for (int i = 0; i < bells.Count; i++)
            services.Renderer.DrawPlume(new PlumeInstance(origin + orientation.Rotate(new Vec3d(bells[i].X, 0, bells[i].Z)), exhaust, (float)bells[i].ExitRadius * .94f, throttle, expansion, style.Core, seed + i * 131), single);
        if (!merges) return;
        // A cluster's jets merge a little way down into one broad flame with its own train of shock cells.
        var merged = style with { Core = style.Core * .60f, Edge = style.Edge * .60f, Length = 23, Soot = style.Soot * .5f, Floor = style.Floor > 0 ? style.Floor - (float)(spread * 1.1) : 0 };
        services.Renderer.DrawPlume(new PlumeInstance(origin + exhaust * (spread * 1.1), exhaust, (float)(spread * .72), throttle, expansion, merged.Core, seed + 977), merged);
    }

    /// <summary>Gas from the bells of each firing thruster block that point the right way.</summary>
    private void DrawThrusters(FlightCraft craft, in Vec3d origin, in QuatD orientation)
    {
        foreach (var jet in craft.Jets.Each())
        {
            var shape = PartShape.Of(jet.Part.Definition); QuatD mount = jet.Part.Pose.Orientation; Vec3d gas = -mount.Conjugate().Rotate(jet.Direction);
            for (int i = 0; i < 5; i++)
            {
                Vec3d bell = i switch { 0 => Vec3d.UnitY, 1 => -Vec3d.UnitY, 2 => Vec3d.UnitZ, 3 => -Vec3d.UnitZ, _ => Vec3d.UnitX }; double share = Vec3d.Dot(bell, gas) * jet.Strength; if (share < .12) continue;
                Vec3d at = new Vec3d(shape.Depth * (i == 4 ? .8 : .45), shape.Height / 2, 0) + bell * (i == 4 ? 0 : shape.Height * .42), aim = (bell + Vec3d.UnitX * (i == 4 ? 0 : .18)).Normalized();
                services.Renderer.DrawPlume(new PlumeInstance(origin + orientation.Rotate(jet.Part.Pose.Position + mount.Rotate(at)), orientation.Rotate(mount.Rotate(aim)), (float)(shape.Height * .11), (float)Math.Clamp(.35 + share, 0, 1), .8f, Vector3.One, jet.Part.Index * 7 + i), PlumeStyle.ColdGas with { Length = 26 });
            }
        }
    }

    private void DrawRunningLights(FlightCraft craft, in Vec3d origin, in QuatD orientation, double time, bool powered)
    {
        double height = craft.Loadout.HeightMeters; var top = craft.Loadout.Parts[0]; double r = PartRules.Diameter(top.Definition.Bottom) / 2, y = top.Pose.Position.Y;
        void Lamp(Vec3d at, Vector3 color, float size)
        { services.Renderer.DrawSprite(new Sprite(at, size, new Vector4(color, 1), 5, 0, SpriteShape.Flare), SpriteBlend.Additive); }
        Lamp(origin + orientation.Rotate(new Vec3d(r * 1.03, y, 0)), new(.2f, 3.2f, .6f), .35f); Lamp(origin + orientation.Rotate(new Vec3d(-r * 1.03, y, 0)), new(3.6f, .2f, .12f), .35f);
        double phase = time / 1.2 - Math.Floor(time / 1.2); if (phase < .08) Lamp(origin + orientation.Rotate(new Vec3d(0, height + .05, 0)), new(8, 8, 9), 1.2f);
        if (!powered) return;
        foreach (var part in craft.Loadout.Parts.Each())
        {
            if (part.Definition.Light is not { } lamp || craft.Loadout.Status[part.Index].Broken) continue; QuatD mount = orientation * part.Pose.Orientation;
            Vec3d bulb = origin + orientation.Rotate(part.Pose.Position) + mount.Rotate(new Vec3d(PartDimensions.Depth(part.Definition), PartDimensions.Height(part.Definition) / 2, 0)); var color = lamp.Color is { Length: >= 3 } c ? new Vector3((float)c[0], (float)c[1], (float)c[2]) : new Vector3(1, .95f, .86f);
            Lamp(bulb, color * 4, .6f); EffectLight.Add(services.Renderer, bulb + mount.Rotate(Vec3d.UnitX) * 4, color * .55f, (float)Math.Min(lamp.RangeMeters, 70)); // stands in for a beam
        }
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
        if (body.IsCentre) return 1; Vec3d centre = body.AbsolutePosition(time); var suns = session.System.Suns; if (suns.Count < 2) return Daylight(body, relative, (session.System.Root.AbsolutePosition(time) - centre).Normalized());
        // Under several suns it is day while one of them is up, and as much of a day as that one can make it.
        float day = 0; double most = 0; foreach (var s in suns) most = Math.Max(most, Flux(s)); foreach (var s in suns) day = Math.Max(day, Daylight(body, relative, (s.AbsolutePosition(time) - centre).Normalized()) * (float)Math.Pow(Flux(s) / most, .8)); return day;
        double Flux(CelestialBody s) => s.Luminosity / (s.AbsolutePosition(time) - centre).LengthSquared;
    }
    private static float Daylight(CelestialBody body, in Vec3d relative, in Vec3d sun)
    {
        double along = Vec3d.Dot(relative, sun);
        if (along > body.Radius * .06) return 1;
        double clear = (relative - sun * along).Length / body.Radius - 1;
        double t = Math.Clamp(along > 0 ? .55 + .45 * along / (body.Radius * .06) : .55 + clear / .03, 0, 1); return (float)(t * t * (3 - 2 * t));
    }

    /// <summary>The single place effects submit point lights. Colour 1 matches full sunlight close to the lamp.</summary>
    internal static void Add(SceneRenderer renderer, in Vec3d position, Vector3 color, float reach) => renderer.AddLight(position, color, reach);

    /// <summary>Colour of sunlight at a point: white overhead, warm near the horizon, blue-grey after dusk.</summary>
    internal static Vector3 Sun(FlightSession session, CelestialBody body, in Vec3d relative, double time)
    {
        float day = Daylight(session, body, relative, time); if (body.IsCentre) return Vector3.One; Vec3d centre = body.AbsolutePosition(time); var sun = session.System.SunOver(centre, time);
        double elevation = Vec3d.Dot(relative.Normalized(), (sun.AbsolutePosition(time) - centre).Normalized());
        float low = body.Atmosphere is null ? 0 : (float)Math.Clamp(1 - elevation / .30, 0, 1);
        var color = Vector3.Lerp(Vector3.One, new Vector3(1.05f, .62f, .36f), low * low);
        if (FlightView.AppearanceOf(session.Content, sun).Star is { } star) color *= star.Light;
        return color * (.02f + .98f * day);
    }

    /// <summary>0..1 strength of the glowing shock ahead of a craft. Flux alone would also light up a brisk climb
    /// through thick air; ionisation needs entry speeds.</summary>
    internal static double HeatLevel(double flux, double speed)
    {
        double t = Math.Clamp((Math.Log10(Math.Max(flux, 1)) - 8.1) / .72, 0, 1), fast = Math.Clamp((speed - 1350) / 550, 0, 1);
        return t * t * (3 - 2 * t) * (fast * fast * (3 - 2 * fast));
    }
}
