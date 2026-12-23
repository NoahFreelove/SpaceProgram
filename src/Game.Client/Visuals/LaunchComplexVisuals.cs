using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>The ground installation at every launch site: pad, tower, buildings, runway and planting.</summary>
/// <remarks>
/// Local site frame: +X east, +Y up, +Z south, origin where the simulation stands the craft.
/// Static geometry follows the real terrain under it, one mesh per material. The pad's launch
/// table, clamps and arms are rebuilt to fit the vehicle that starts there.
/// </remarks>
internal sealed partial class LaunchComplexVisuals(GameServices services) : IDisposable
{
    internal const double TrenchHalfLength = 34, TrenchHalfWidth = 4.6, TrenchDepth = 8, ApronRadius = 46;
    private const double DrawDistance = 160_000, DetailDistance = 9_000;

    private readonly record struct GpuSection(Mesh Mesh, SurfaceMaterial Material, Texture2D? Texture, int Node, SectionGlow Glow);
    private sealed class Site
    {
        internal required Vec3d Origin; internal required QuatD Orientation;
        internal GpuSection[] Core = [], Large = [], Detail = [], Service = []; internal readonly List<GpuSection> CoreParts = [], LargeParts = [], DetailParts = []; internal PartModel? ServiceModel;
        internal Vector3[] Lamps = [], Beacons = []; internal Vector3[]? BaseLamps, BaseBeacons;
        internal CraftAssembly? FittedLoadout; internal double Release, TowerTop;
    }
    private readonly Dictionary<(string Body, string Id), Site> _sites = [];
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.Ordinal);
    private double _time = double.NaN;

    // ---- where things are, shared with effects and terrain ----------------

    private static Vec3d SpinAxis => Vec3d.UnitY;
    internal static (Vec3d East, Vec3d South) Horizon(in Vec3d up)
    { Vec3d east = Vec3d.Cross(SpinAxis, up); east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX; return (east, Vec3d.Cross(east, up)); }

    /// <summary>Launch site within 5 km of a body-fixed direction, with its east axis and the ground distance.</summary>
    internal static LaunchSite? NearestSite(WorldDefinition world, string body, in Vec3d direction, double radius, out Vec3d east, out double distance)
    {
        LaunchSite? best = null; distance = 5000; east = Vec3d.UnitX;
        foreach (var site in world.LaunchSites.Each())
        {
            if (site.Body != body || StartPlan.IsFieldPad(site)) continue; double d = (site.BodyFixedDirection - direction).Length * radius;
            if (d < distance) { distance = d; best = site; }
        }
        if (best is not null) east = Horizon(best.BodyFixedDirection).East;
        return best;
    }

    /// <summary>Depth of the flame trench floor below pad level at an east-west offset from the pad centre.</summary>
    private static double FloorDepth(double x)
    { double t = Math.Clamp((Math.Abs(x) - 13) / (TrenchHalfLength - 13), 0, 1); return TrenchDepth * (1 - t * t * (3 - 2 * t)); }

    /// <summary>How far below the simulated ground an exhaust jet travels before hitting concrete; 0 away from a trench.</summary>
    internal static double TrenchDepthAt(WorldDefinition world, string body, in Vec3d direction, double radius)
    {
        if (NearestSite(world, body, direction, radius, out Vec3d east, out double distance) is not { } site || distance > TrenchHalfLength) return 0;
        Vec3d offset = (direction - site.BodyFixedDirection) * radius; double x = Vec3d.Dot(offset, east), z = Vec3d.Dot(offset, Vec3d.Cross(east, site.BodyFixedDirection));
        return Math.Abs(z) < TrenchHalfWidth ? FloorDepth(x) * .6 : 0;
    }

    /// <summary>Visual-only terrain adjustment in metres (never positive): sinks the drawn ground beneath the apron
    /// so concrete does not fight it, and opens the flame trench. The simulated surface is unchanged.</summary>
    internal static double TerrainOffset(WorldDefinition world, string body, in Vec3d direction, double radius)
    {
        foreach (var site in world.LaunchSites.Each())
        {
            if (site.Body != body) continue; Vec3d up = site.BodyFixedDirection, offset = (direction - up) * radius; double distance = offset.Length;
            if (distance > ApronRadius) continue; if (StartPlan.IsFieldPad(site)) return -SitePlan.DeckHeight * Math.Clamp((SitePlan.DeckReach + 2.5 - distance) / 2, 0, 1);
            var (east, south) = Horizon(up); double x = Math.Abs(Vec3d.Dot(offset, east)), z = Math.Abs(Vec3d.Dot(offset, south));
            double apron = .45 * Math.Clamp((ApronRadius - distance) / 6, 0, 1), across = Math.Clamp((13 - z) / 6, 0, 1), along = Math.Clamp((TrenchHalfLength + 3 - x) / 4, 0, 1);
            return -Math.Max(apron, across * along * (FloorDepth(x) + 1.5));
        }
        return 0;
    }
    /// <summary>Largest magnitude <see cref="TerrainOffset"/> can return.</summary>
    internal const double TerrainOffsetBound = TrenchDepth + 1.5;
    internal static bool HasSite(WorldDefinition world, string body) { foreach (var s in world.LaunchSites.Each()) if (s.Body == body) return true; return false; }

    // ---- frame ------------------------------------------------------------

    internal void Draw(FlightSession session, FlightCamera camera, double alpha)
    {
        double now = session.Clock.CurrentSeconds, dt = double.IsNaN(_time) ? 0 : now - _time, time = FlightView.TimeAt(session, alpha); _time = now;
        foreach (var definition in session.World.LaunchSites.Each())
        {
            var body = session.System[definition.Body]; Vec3d up = definition.BodyFixedDirection; if (!Meetings.Stands(session, body, up, time, out var turn)) continue; QuatD spin = (body.Rotation?.OrientationAt(time) ?? QuatD.Identity) * turn;
            Vec3d centre = body.AbsolutePosition(time), at = centre + spin.Rotate(up * body.SurfaceRadiusAt(turn.Rotate(up))); double distance = (camera.Position - at).Length;
            if (distance > DrawDistance) continue;
            // Coming in from orbit the site is prepared in the background; standing next to it there is nothing else to show.
            if (Ready(body, definition, distance < 20_000 || services.IsCapture && distance < DetailDistance * 4) is not { } site) continue;
            Fit(site, session, body, definition, at, time);
            Update(site, session, at, time, dt);
            QuatD orientation = spin * site.Orientation; if (!body.Remade) at = centre + spin.Rotate(site.Origin); var place = new WorldTransform(at, orientation, 1);
            float dark = 1 - EffectLight.Daylight(session, body, at - centre, time); bool field = StartPlan.IsFieldPad(definition); float lamps = dark * (field ? FieldGlow : 1);
            // One shadow map covers every caster, so the campus only joins in when the view is too wide to see its texels.
            double craft = (session.Vessel.AbsolutePosition(time) - at).Length; bool wide = (camera.Position - session.Vessel.AbsolutePosition(time)).Length > 260 && distance < 5000, near = wide || craft < 400;
            foreach (ref readonly var s in site.Core.AsSpan()) Section(s, place, dark, lamps, near);
            foreach (ref readonly var s in site.Large.AsSpan()) Section(s, place, dark, lamps, wide);
            if (distance < DetailDistance) foreach (ref readonly var s in site.Detail.AsSpan()) Section(s, place, dark, lamps, false);
            if (distance < DetailDistance * 2) foreach (ref readonly var s in site.Service.AsSpan())
            {
                var pose = place;
                if (s.Node > 0) { var (p, q, scale) = site.ServiceModel!.Nodes[s.Node - 1](site.Release); pose = new(at + orientation.Rotate(p), orientation * q, scale); }
                Section(s, pose, dark, lamps, near);
            }
            if (field) FieldLights(site, at, orientation, dark, distance, camera.Position); else Lights(site, at, orientation, dark, distance);
            Beacons(site, at, orientation, dark, distance, time);
        }
    }

    private void Section(in GpuSection s, in WorldTransform place, float dark, float lamps, bool shadow)
    {
        var material = s.Material with { Albedo = s.Texture, CastsShadow = shadow };
        if (s.Glow == SectionGlow.Window) { if (dark > .05f) material = material with { Emissive = new Vector3(1.5f, 1.05f, .58f) * dark }; }
        else if (s.Glow == SectionGlow.Lamp) { if (dark > .05f) material = material with { Emissive = new Vector3(9, 8.6f, 7.6f) * lamps }; }
        services.Renderer.DrawMesh(s.Mesh, material, place);
    }

    private void Lights(Site site, in Vec3d at, in QuatD orientation, float dark, double distance)
    {
        if (dark > .05f)
            for (int i = 0; i < site.Lamps.Length; i++)
            {
                // The first lamps are the big flood racks; the rest are work lights on the tower.
                bool flood = i < site.BaseLamps!.Length; var lamp = site.Lamps[i]; Vec3d place = at + orientation.Rotate(new Vec3d(lamp.X, lamp.Y, lamp.Z));
                services.Renderer.DrawSprite(new Sprite(place, flood ? 5.5f : 1.6f, new Vector4(new Vector3(1.0f, .94f, .82f) * (flood ? 1.5f : 1.1f), dark), 3, 0, SpriteShape.Flare), SpriteBlend.Additive);
                if (distance < 3000) EffectLight.Add(services.Renderer, place, new Vector3(1.0f, .93f, .80f) * (dark * (flood ? .62f : .22f)), flood ? 170 : 26);
            }
    }

    /// <summary>How bright the glass of a work light on a small pad is, beside a flood rack: bright enough to be a lamp and dim enough to look at.</summary>
    private const float FieldGlow = .3f;
    /// <summary>The work lights of a small pad: each makes a pool of light round its foot and leaves the plain beyond in the dark. A glint only for whoever looks into it.</summary>
    private void FieldLights(Site site, in Vec3d at, in QuatD orientation, float dark, double distance, in Vec3d camera)
    {
        if (dark <= .05f || distance > 3000) return;
        foreach (var lamp in site.Lamps)
        {
            Vec3d place = at + orientation.Rotate(new Vec3d(lamp.X, lamp.Y, lamp.Z)), face = orientation.Rotate(new Vec3d(-lamp.X, -.45 * Math.Sqrt(lamp.X * lamp.X + lamp.Z * lamp.Z), -lamp.Z)).Normalized();
            float into = (float)Math.Clamp(Vec3d.Dot((camera - place).Normalized(), face), 0, 1);
            if (into > 0) services.Renderer.DrawSprite(new Sprite(place, 1.5f, new Vector4(new Vector3(1.0f, .94f, .82f) * (.5f * into), dark), 3, 0, SpriteShape.Flare), SpriteBlend.Additive);
            EffectLight.Add(services.Renderer, place, new Vector3(1.0f, .93f, .80f) * (dark * .5f), 42);
        }
    }

    private void Beacons(Site site, in Vec3d at, in QuatD orientation, float dark, double distance, double time)
    {
        // Obstruction beacons blink day and night, slightly out of step.
        for (int i = 0; i < site.Beacons.Length && distance < 40000; i++)
        {
            double phase = time / 2.4 + i * .13; if (phase - Math.Floor(phase) > .42) continue; var b = site.Beacons[i];
            services.Renderer.DrawSprite(new Sprite(at + orientation.Rotate(new Vec3d(b.X, b.Y, b.Z)), 1.1f, new Vector4(4.5f, .22f, .1f, .35f + .65f * dark), 2.5f, 0, SpriteShape.Flare), SpriteBlend.Additive);
        }
    }

    /// <summary>Clamps and arms let go as the engines light, and close again only for a new vehicle.</summary>
    private static void Update(Site site, FlightSession session, in Vec3d at, double time, double dt)
    {
        var vessel = session.Vessel; bool present = (vessel.AbsolutePosition(time) - at).Length < 60, landed = vessel.Mode == VesselMode.Landed;
        bool open = !present || !landed || session.Active.Engines.Count > 0; double rate = dt is < 0 or > 5 ? 10 : dt / 2.6;
        site.Release = Math.Clamp(site.Release + (open ? rate : -rate), 0, 1);
    }

    // ---- building -----------------------------------------------------------

    private sealed record Plans(SitePlan Plan, PartModel Core, PartModel Large, PartModel Detail);
    private readonly Dictionary<(string Body, string Id), (Site Site, Task<Plans> Drawing)> _planned = [];
    private readonly ConcurrentDictionary<string, TextureData> _skins = new(StringComparer.Ordinal);

    /// <summary>The finished site, or null while it is still being made. Uploads a little every frame unless told to wait.</summary>
    private Site? Ready(CelestialBody body, LaunchSite definition, bool wait)
    {
        var key = (definition.Body, definition.Id); if (_sites.TryGetValue(key, out var done)) return done;
        if (!_planned.TryGetValue(key, out var work)) _planned[key] = work = Start(body, definition);
        if (!wait && !work.Drawing.IsCompleted) return null;
        var (site, plans) = (work.Site, work.Drawing.GetAwaiter().GetResult()); long started = Stopwatch.GetTimestamp();
        foreach (var (model, made) in new[] { (plans.Core, site.CoreParts), (plans.Large, site.LargeParts), (plans.Detail, site.DetailParts) })
            while (made.Count < model.Sections.Count) { made.Add(Upload(model.Sections[made.Count])); if (!wait && Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2) return null; }
        site.Core = [.. site.CoreParts]; site.Large = [.. site.LargeParts]; site.Detail = [.. site.DetailParts]; site.Lamps = [.. plans.Plan.Lamps]; site.Beacons = [.. plans.Plan.Beacons]; _planned.Remove(key); return _sites[key] = site;
    }

    private (Site, Task<Plans>) Start(CelestialBody body, LaunchSite definition)
    {
        // The simulation may add craters while the plan is being drawn, so the ground is copied first.
        var terrain = body.Terrain; var craters = body.Craters.ToArray(); double radius = body.Radius, water = body.SeaLevelAltitude is { } level ? radius + level : double.NegativeInfinity, sea = water + 1.2;
        double Surface(in Vec3d d) { double r = radius + (terrain?.HeightAt(d) ?? 0); foreach (var c in craters) r += CraterProfile.Evaluate(c, d, radius); return Math.Max(r, water); }
        Vec3d up = definition.BodyFixedDirection; double ground = Surface(up); var (east, south) = Horizon(up); var site = new Site { Origin = up * ground, Orientation = FlightCameraFrame.Upright(up, SpinAxis) };
        double Height(double x, double z) { Vec3d d = (up * ground + east * x + south * z).Normalized(); double r = Surface(d); return r < sea ? double.NaN : Vec3d.Dot(d * r, up) - ground; }
        var look = FlightView.AppearanceOf(services.Content, body); var land = BodyGround.Of(body, look, null, null);
        return (site, Task.Run(() =>
        {
            var plan = new SitePlan(Height, SiteGarden.Of(land is null ? null : look.Climate, (x, z) => land!.Sample((up * ground + east * x + south * z).Normalized(), 10))); if (StartPlan.IsFieldPad(definition)) plan.ComposeFieldPad(); else plan.Compose(); var plans = new Plans(plan, InPieces(plan.Core.Build()), InPieces(plan.Campus.Build()), InPieces(plan.Detail.Build()));
            foreach (string skin in plans.Core.Sections.Concat(plans.Large.Sections).Concat(plans.Detail.Sections).Select(s => s.Skin).OfType<string>().Distinct()) _skins.GetOrAdd(skin, SiteSkins.Create);
            return plans;
        }));
    }

    /// <summary>Cuts large sections up, so that no single upload takes long enough to be felt.</summary>
    internal static PartModel InPieces(PartModel model, int most = 24_000)
    {
        var sections = new List<PartModelSection>();
        foreach (var section in model.Sections)
        {
            var mesh = section.Mesh; if (mesh.Indices.Length <= most) { sections.Add(section); continue; }
            var renumbered = new Dictionary<uint, uint>();
            for (int from = 0; from < mesh.Indices.Length; from += most / 3 * 3)
            {
                renumbered.Clear(); var used = new List<uint>(); var indices = new uint[Math.Min(most / 3 * 3, mesh.Indices.Length - from)];
                for (int i = 0; i < indices.Length; i++) { uint old = mesh.Indices[from + i]; if (!renumbered.TryGetValue(old, out uint now)) { renumbered[old] = now = (uint)used.Count; used.Add(old); } indices[i] = now; }
                sections.Add(section with { Mesh = new(used.Select(v => mesh.Positions[v]).ToArray(), used.Select(v => mesh.Normals[v]).ToArray(), used.Select(v => mesh.Uvs[v]).ToArray(), indices) });
            }
        }
        return new(sections, model.Nodes);
    }

    /// <summary>Rebuilds the vehicle-specific hardware when a different craft stands on this pad.</summary>
    private void Fit(Site site, FlightSession session, CelestialBody body, LaunchSite definition, in Vec3d at, double time)
    {
        var vessel = session.Vessel; bool standing = vessel.Mode == VesselMode.Landed && vessel.Parent == body && (vessel.AbsolutePosition(time) - at).Length < 60;
        if (site.Service.Length > 0 && (!standing || ReferenceEquals(site.FittedLoadout, session.Active.Loadout.Assembly))) return;
        var parts = session.Active.Loadout.Parts; var foot = parts.Where(p => Math.Abs(p.Pose.Position.X) + Math.Abs(p.Pose.Position.Z) < 1e-6).MinBy(p => p.Pose.Position.Y) ?? parts[0];
        double height = standing ? session.Active.Loadout.HeightMeters : 24, radius = standing ? session.Active.Loadout.RadiusMeters : 1.25;
        double Reach(double y)
        {
            double widest = .3; foreach (var p in parts) { double h = PartDimensions.Height(p.Definition); if (y >= p.Pose.Position.Y - .01 && y <= p.Pose.Position.Y + h) widest = Math.Max(widest, Math.Max(PartRules.Diameter(p.Definition.Top), PartRules.Diameter(p.Definition.Bottom)) / 2 + Math.Sqrt(p.Pose.Position.X * p.Pose.Position.X + p.Pose.Position.Z * p.Pose.Position.Z)); }
            return standing ? widest : 1.25;
        }
        double d = PartRules.Diameter(foot.Definition.Bottom), engine = PartDimensions.Height(foot.Definition), grip = foot.Definition.Role == EngineRole.HeavyLift ? engine * .50 : engine * .93;
        foreach (var s in site.Service) s.Mesh.Dispose();
        var hull = new VehicleFit(height, radius, standing ? d / 2 : 1.25, standing ? grip : 1, Reach); List<Vector3> lamps = [], beacons = []; var model = StartPlan.IsFieldPad(definition) ? FieldStructure(hull) : ServiceStructure(hull, out lamps, out beacons, out site.TowerTop);
        site.ServiceModel = model; site.Service = Upload(model); site.FittedLoadout = standing ? session.Active.Loadout.Assembly : null; site.Release = standing && session.Active.Engines.Count == 0 ? 0 : 1;
        site.Lamps = [.. site.BaseLamps ??= site.Lamps, .. lamps]; site.Beacons = [.. site.BaseBeacons ??= site.Beacons, .. beacons];
    }

    private GpuSection[] Upload(PartModel model) => model.Sections.Select(Upload).ToArray();
    private GpuSection Upload(PartModelSection s) => new(services.Renderer.CreateMesh(s.Mesh), s.Material, s.Skin is { } skin ? Texture(skin) : null, s.Node, s.Glow);
    private Texture2D Texture(string key)
    { if (!_textures.TryGetValue(key, out var texture)) _textures[key] = texture = services.Renderer.CreateTexture(_skins.GetOrAdd(key, SiteSkins.Create)); return texture; }

    public void Dispose()
    {
        foreach (var (site, _) in _planned.Values) foreach (var set in new[] { site.CoreParts, site.LargeParts, site.DetailParts }) foreach (var s in set) s.Mesh.Dispose();
        foreach (var site in _sites.Values) foreach (var set in new[] { site.Core, site.Large, site.Detail, site.Service }) foreach (var s in set) s.Mesh.Dispose();
        foreach (var t in _textures.Values) t.Dispose(); _sites.Clear(); _planned.Clear(); _textures.Clear();
    }
}

/// <summary>Clearances the pad hardware must respect.</summary>
/// <param name="Reach">Hull radius at a height above the pad.</param>
internal readonly record struct VehicleFit(double Height, double Radius, double BaseRadius, double GripHeight, Func<double, double> Reach);
