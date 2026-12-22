using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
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
        internal GpuSection[] Large = [], Detail = [], Service = []; internal PartModel? ServiceModel;
        internal Vector3[] Lamps = [], Beacons = []; internal Vector3[]? BaseLamps, BaseBeacons;
        internal CraftAssembly? FittedLoadout; internal double Release, TowerTop;
    }
    private readonly Dictionary<(string Body, string Id), Site> _sites = [];
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.Ordinal);
    private double _time = double.NaN;

    // ---- where things are, shared with effects and terrain ----------------

    private static Vec3d SpinAxis => Vec3d.UnitY;
    private static (Vec3d East, Vec3d South) Horizon(in Vec3d up)
    { Vec3d east = Vec3d.Cross(SpinAxis, up); east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX; return (east, Vec3d.Cross(east, up)); }

    /// <summary>Launch site within 5 km of a body-fixed direction, with its east axis and the ground distance.</summary>
    internal static LaunchSite? NearestSite(WorldDefinition world, string body, in Vec3d direction, double radius, out Vec3d east, out double distance)
    {
        LaunchSite? best = null; distance = 5000; east = Vec3d.UnitX;
        foreach (var site in world.LaunchSites)
        {
            if (site.Body != body) continue; double d = (site.BodyFixedDirection - direction).Length * radius;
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
        foreach (var site in world.LaunchSites)
        {
            if (site.Body != body) continue; Vec3d up = site.BodyFixedDirection, offset = (direction - up) * radius; double distance = offset.Length;
            if (distance > ApronRadius) continue;
            var (east, south) = Horizon(up); double x = Math.Abs(Vec3d.Dot(offset, east)), z = Math.Abs(Vec3d.Dot(offset, south));
            double apron = .45 * Math.Clamp((ApronRadius - distance) / 6, 0, 1), across = Math.Clamp((13 - z) / 6, 0, 1), along = Math.Clamp((TrenchHalfLength + 3 - x) / 4, 0, 1);
            return -Math.Max(apron, across * along * (FloorDepth(x) + 1.5));
        }
        return 0;
    }
    /// <summary>Largest magnitude <see cref="TerrainOffset"/> can return.</summary>
    internal const double TerrainOffsetBound = TrenchDepth + 1.5;
    internal static bool HasSite(WorldDefinition world, string body) { foreach (var s in world.LaunchSites) if (s.Body == body) return true; return false; }

    // ---- frame ------------------------------------------------------------

    internal void Draw(FlightSession session, FlightCamera camera)
    {
        double time = session.Clock.CurrentSeconds, dt = double.IsNaN(_time) ? 0 : time - _time; _time = time;
        foreach (var definition in session.World.LaunchSites)
        {
            var body = session.System[definition.Body]; Vec3d up = definition.BodyFixedDirection; QuatD spin = body.Rotation?.OrientationAt(time) ?? QuatD.Identity;
            Vec3d centre = body.AbsolutePosition(time), at = centre + spin.Rotate(up * body.SurfaceRadiusAt(up)); double distance = (camera.Position - at).Length;
            if (distance > DrawDistance) continue;
            if (!_sites.TryGetValue((definition.Body, definition.Id), out var site)) _sites[(definition.Body, definition.Id)] = site = Build(body, definition);
            Fit(site, session, body, definition, at, time);
            Update(site, session, at, spin, dt);
            QuatD orientation = spin * site.Orientation; at = centre + spin.Rotate(site.Origin); var place = new WorldTransform(at, orientation, 1);
            float dark = 1 - EffectLight.Daylight(session, body, at - centre, time);
            foreach (ref readonly var s in site.Large.AsSpan()) Section(s, place, dark, 0);
            if (distance < DetailDistance) foreach (ref readonly var s in site.Detail.AsSpan()) Section(s, place, dark, 0);
            if (distance < DetailDistance * 2) foreach (ref readonly var s in site.Service.AsSpan())
            {
                var pose = place;
                if (s.Node > 0) { var (p, q, scale) = site.ServiceModel!.Nodes[s.Node - 1](site.Release); pose = new(at + orientation.Rotate(p), orientation * q, scale); }
                Section(s, pose, dark, 1);
            }
            Lights(site, at, orientation, dark, distance, time);
        }
    }

    private void Section(in GpuSection s, in WorldTransform place, float dark, int near)
    {
        var material = s.Texture is null ? s.Material : s.Material with { Albedo = s.Texture };
        var c = material.BaseColor;
        // Windows and lamps burn at night; close to the pad the floodlights lift everything a little.
        if (s.Glow == SectionGlow.Window) { if (dark > .05f) material = material with { Emissive = new Vector3(1.5f, 1.05f, .58f) * dark }; }
        else if (s.Glow == SectionGlow.Lamp) { if (dark > .05f) material = material with { Emissive = new Vector3(9, 8.6f, 7.6f) * dark }; }
        else if (s.Glow == SectionGlow.Nozzle || near > 0) { if (dark > .05f) material = material with { Emissive = new Vector3(c.X, c.Y, c.Z) * new Vector3(.17f, .16f, .14f) * dark }; }
        services.Renderer.DrawMesh(s.Mesh, material, place);
    }

    /// <summary>Light spilled by the pad floods onto a craft standing there, for <see cref="PartPresentation.Ambient"/>.</summary>
    internal float FloodlightOn(FlightSession session)
    {
        var t = session.Telemetry; var body = session.Vessel.Parent; double time = session.Clock.CurrentSeconds; if (!HasSite(session.World, body.Name) || t.AltitudeTerrain > 150) return 0;
        Vec3d direction = (body.Rotation?.ToBodyFixed(t.Position, time) ?? t.Position).Normalized(); if (NearestSite(session.World, body.Name, direction, body.Radius, out _, out double distance) is null || distance > 90) return 0;
        return (1 - EffectLight.Daylight(session, body, t.Position, time)) * .15f * (float)Math.Clamp(1 - (t.AltitudeTerrain - 40) / 110, 0, 1) * (float)Math.Clamp((90 - distance) / 40, 0, 1);
    }

    private void Lights(Site site, in Vec3d at, in QuatD orientation, float dark, double distance, double time)
    {
        if (dark > .05f)
            foreach (var lamp in site.Lamps)
                services.Renderer.DrawSprite(new Sprite(at + orientation.Rotate(new Vec3d(lamp.X, lamp.Y, lamp.Z)), 4.5f, new Vector4(3.4f, 3.2f, 2.8f, dark), 3, 0, SpriteShape.Flare), SpriteBlend.Additive);
        // Obstruction beacons blink day and night, slightly out of step.
        for (int i = 0; i < site.Beacons.Length && distance < 40000; i++)
        {
            double phase = time / 2.4 + i * .13; if (phase - Math.Floor(phase) > .42) continue; var b = site.Beacons[i];
            services.Renderer.DrawSprite(new Sprite(at + orientation.Rotate(new Vec3d(b.X, b.Y, b.Z)), 1.1f, new Vector4(4.5f, .22f, .1f, .35f + .65f * dark), 2.5f, 0, SpriteShape.Flare), SpriteBlend.Additive);
        }
    }

    /// <summary>Clamps and arms let go as the engines light, and close again only for a new vehicle.</summary>
    private static void Update(Site site, FlightSession session, in Vec3d at, in QuatD spin, double dt)
    {
        var vessel = session.Vessel; bool present = (vessel.AbsolutePosition(session.Clock.CurrentSeconds) - at).Length < 60, landed = vessel.Mode == VesselMode.Landed;
        bool open = !present || !landed || session.Active.Engines.Count > 0; double rate = dt is < 0 or > 5 ? 10 : dt / 2.6;
        site.Release = Math.Clamp(site.Release + (open ? rate : -rate), 0, 1);
    }

    // ---- building -----------------------------------------------------------

    private Site Build(CelestialBody body, LaunchSite definition)
    {
        Vec3d up = definition.BodyFixedDirection; double ground = body.SurfaceRadiusAt(up); var (east, south) = Horizon(up);
        double sea = body.SeaLevelAltitude is { } level ? body.Radius + level + 1.2 : 0;
        double Height(double x, double z) { Vec3d d = (up * ground + east * x + south * z).Normalized(); double r = body.SurfaceRadiusAt(d); return r < sea ? double.NaN : Vec3d.Dot(d * r, up) - ground; }
        var site = new Site { Origin = up * ground, Orientation = FlightCameraFrame.Upright(up, SpinAxis) };
        var plan = new SitePlan(Height); plan.Compose();
        site.Large = Upload(plan.Large.Build()); site.Detail = Upload(plan.Detail.Build()); site.Lamps = [.. plan.Lamps]; site.Beacons = [.. plan.Beacons];
        return site;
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
        var model = ServiceStructure(new VehicleFit(height, radius, standing ? d / 2 : 1.25, standing ? grip : 1, Reach), out var lamps, out var beacons, out site.TowerTop);
        site.ServiceModel = model; site.Service = Upload(model); site.FittedLoadout = standing ? session.Active.Loadout.Assembly : null; site.Release = standing && session.Active.Engines.Count == 0 ? 0 : 1;
        site.Lamps = [.. site.BaseLamps ??= site.Lamps, .. lamps]; site.Beacons = [.. site.BaseBeacons ??= site.Beacons, .. beacons];
    }

    private GpuSection[] Upload(PartModel model) => model.Sections.Select(s => new GpuSection(services.Renderer.CreateMesh(s.Mesh), s.Material, s.Skin is { } skin ? Texture(skin) : null, s.Node, s.Glow)).ToArray();
    private Texture2D Texture(string key)
    { if (!_textures.TryGetValue(key, out var texture)) _textures[key] = texture = services.Renderer.CreateTexture(SiteSkins.Create(key)); return texture; }

    public void Dispose()
    {
        foreach (var site in _sites.Values) foreach (var set in new[] { site.Large, site.Detail, site.Service }) foreach (var s in set) s.Mesh.Dispose();
        foreach (var t in _textures.Values) t.Dispose(); _sites.Clear(); _textures.Clear();
    }
}

/// <summary>Clearances the pad hardware must respect.</summary>
/// <param name="Reach">Hull radius at a height above the pad.</param>
internal readonly record struct VehicleFit(double Height, double Radius, double BaseRadius, double GripHeight, Func<double, double> Reach);
