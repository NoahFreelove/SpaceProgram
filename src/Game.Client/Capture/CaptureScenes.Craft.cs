using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Game.Rendering;
using ImGuiNET;

namespace Game.Client.Capture;

/// <summary>A studio with a fixed camera and labels, for judging models and effects out of context.</summary>
internal sealed class StudioScreen(GameServices services, CameraState camera, Vector3 backdrop, Action<StudioScreen> draw) : IScreen
{
    private readonly List<(Vec3d At, string Text)> _labels = [];
    private Mesh? _wall;
    internal CraftVisuals Craft { get; } = new(services);
    internal SceneRenderer Renderer => services.Renderer;
    internal double Time { get; private set; }
    internal Vec3d Sun { get; init; } = new(-9e10, 1.0e11, 1.3e11);
    internal void Label(Vec3d at, string text) => _labels.Add((at, text));
    public void Update(double frameSeconds) => Time += frameSeconds;
    public void Render(double alpha)
    {
        _labels.Clear(); Renderer.BeginFrame(new SceneView(camera, Sun, 7e8, Time));
        if (_wall is null) { var kit = new MeshKit(); kit.Quad(new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)); _wall = Renderer.CreateMesh(kit.Build()); }
        Renderer.DrawMesh(_wall, new SurfaceMaterial(new Vector4(0, 0, 0, 1)) { Emissive = backdrop, CastsShadow = false },
            new WorldTransform(camera.WorldPosition + camera.WorldOrientation.Rotate(-Vec3d.UnitZ) * 400, camera.WorldOrientation, 600));
        draw(this); Renderer.EndFrame();
    }
    public void DrawUi(double frameSeconds)
    {
        var list = ImGui.GetBackgroundDrawList();
        foreach (var (at, text) in _labels)
            if (Renderer.TryProject(at, out var pixel)) { var p = services.Ui.FramebufferToOverlay(pixel) - new Vector2(ImGui.CalcTextSize(text).X / 2, 0); list.AddText(p + Vector2.One, 0xFF000000, text); list.AddText(p, 0xFFE8EDF0, text); }
    }
    public void Dispose() { _wall?.Dispose(); Craft.Dispose(); }
}

internal static partial class CaptureScenes
{
    private static CameraState Look(Vec3d from, Vec3d at, double fovDegrees)
    {
        Vec3d back = (from - at).Normalized(), right = Vec3d.Cross(Vec3d.UnitY, back).Normalized(); double yaw = Math.Atan2(back.X, back.Z), pitch = Math.Asin(-back.Y); _ = right;
        return new(from, QuatD.FromAxisAngle(Vec3d.UnitY, yaw) * QuatD.FromAxisAngle(Vec3d.UnitX, pitch), fovDegrees * Math.PI / 180, .05);
    }

    private static StudioScreen Parts(GameServices services, Func<GameServices, IEnumerable<PartDefinition>> choose, double spacing = 1.25, double deploy = 0, int perRow = 6, double drop = 0)
    {
        var parts = choose(services).ToArray(); double widest = parts.Max(p => PartRules.Diameter(p.Bottom > p.Top ? p.Bottom : p.Top)), pitch = widest * spacing, tallest = parts.Max(PartDimensions.Height), line = tallest + widest * .45; int rows = (parts.Length + perRow - 1) / perRow;
        Vec3d middle = new(0, (rows - 1) * -line / 2 + tallest / 2 - drop * widest / 2, 0); double extent = Math.Max(rows * line * 1.02, Math.Min(parts.Length, perRow) * pitch * 9 / 16 * 1.04) + drop * widest;
        return new(services, Look(middle + new Vec3d(0, extent * .22, extent / 2 / Math.Tan(14 * Math.PI / 180) + widest), middle, 28), new(.075f, .082f, .092f), studio =>
        {
            for (int i = 0; i < parts.Length; i++)
            {
                int row = i / perRow, column = i % perRow, count = Math.Min(perRow, parts.Length - row * perRow); var at = new Vec3d((column - (count - 1) / 2.0) * pitch, -row * line, 0);
                studio.Craft.DrawPart(parts[i], new WorldTransform(at, QuatD.FromAxisAngle(Vec3d.UnitY, -.12), 1), new PartPresentation(deploy, Variant: i % 3)); studio.Label(at + new Vec3d(0, -widest * .06, widest * .5), parts[i].Id);
            }
        });
    }

    /// <summary>Contact sheet that fits every model into an equal cell; one block of rows per deployment.</summary>
    private static StudioScreen Sheet(GameServices services, IReadOnlyList<(string Label, PartShape Shape)> items, int columns, params double[] deploys)
    {
        var cells = new List<(string Label, PartShape Shape, double Deploy, Vec3d Centre, double Scale)>(); int rows = (items.Count + columns - 1) / columns;
        for (int block = 0; block < deploys.Length; block++)
            for (int i = 0; i < items.Count; i++)
            {
                Vector3 min = new(1e9f), max = -min; foreach (var section in PartModels.Create(items[i].Shape).Flatten(deploys[block]).Sections) foreach (var v in section.Mesh.Positions) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
                Vector3 size = max - min, middle = (min + max) / 2; cells.Add((items[i].Label, items[i].Shape, deploys[block], new(middle.X, middle.Y, middle.Z), 1.05 / Math.Max(Math.Max(size.Y, size.X * .8), size.Z * .75)));
            }
        int lines = rows * deploys.Length; double extent = Math.Max(lines * 1.5, columns * 1.45 * 9 / 16); double turn = -.62;
        return new(services, Look(new(0, extent * .20, extent / 2 / Math.Tan(14 * Math.PI / 180) + 1), Vec3d.Zero, 28), new(.075f, .082f, .092f), studio =>
        {
            for (int i = 0; i < cells.Count; i++)
            {
                int within = i % items.Count, row = within / columns + i / items.Count * rows; var cell = cells[i]; var at = new Vec3d((within % columns - (columns - 1) / 2.0) * 1.45, ((lines - 1) / 2.0 - row) * 1.5, 0);
                var rotation = QuatD.FromAxisAngle(Vec3d.UnitY, PartModels.IsRadial(cell.Shape.Archetype) || cell.Shape.Depth > 0 ? turn : -.12);
                studio.Craft.DrawShape(cell.Shape, new WorldTransform(at - rotation.Rotate(cell.Centre) * cell.Scale, rotation, cell.Scale), new PartPresentation(cell.Deploy, Variant: within % 3, Cabin: cell.Shape.Archetype == "Light" ? 1 : 0)); studio.Label(at - new Vec3d(0, .60, 0), cell.Label);
            }
        });
    }
    private static PartShape Shape(string kind, PartSize size, double height, double depth = 0, double folded = 0, string detail = "")
    { double d = PartRules.Diameter(size); return new(kind, d, d, height, size, EngineRole.None) { Depth = depth, Folded = folded > 0 ? folded : depth, Detail = detail }; }

    private static readonly (string, PartShape)[] RecoverySheet =
    [
        ("parachute S", Shape("Parachute", PartSize.S, .4375) with { Canopy = 8.7 }), ("drogue S", Shape("Parachute", PartSize.S, .4375, detail: "drogue") with { Canopy = 2.7 }), ("side parachute", Shape("Parachute", PartSize.XS, .7, .3) with { Canopy = 7.1 }), ("heat shield M", Shape("HeatShield", PartSize.M, .3)),
        ("landing leg S", Shape("LandingLeg", PartSize.S, 1.1, .25) with { Foot = (1.1, 1.3) }), ("landing leg M", Shape("LandingLeg", PartSize.M, 2, .4) with { Foot = (2.2, 2.4) }), ("fairing M", Shape("Fairing", PartSize.M, .5) with { Shell = (7.5, 1.7) }),
    ];
    private static readonly (string, PartShape)[] ControlSheet =
    [
        ("thruster block", Shape("Rcs", PartSize.XS, .22, .16)), ("large thruster block", Shape("Rcs", PartSize.M, .5, .35)), ("reaction wheel S", Shape("ReactionWheel", PartSize.S, .25)), ("probe core S", Shape("Command", PartSize.S, .3)), ("probe core M", Shape("Command", PartSize.M, .4)), ("fin S", Shape("Fins", PartSize.S, 1.1, .75)), ("winglet S", Shape("Fins", PartSize.S, .9, .7, detail: "control")),
        ("nose cone S", Shape("NoseCone", PartSize.S, 1.375)), ("propellant bay M", Shape("Structural", PartSize.M, .7, detail: "propellant")), ("propellant bottle", Shape("Structural", PartSize.XS, .6, .32, detail: "propellant")), ("truss XS", Shape("Structural", PartSize.XS, 1.2)), ("truss S", Shape("Structural", PartSize.S, 2.4)), ("solid S", Shape("SolidBooster", PartSize.S, 5.2)), ("solid XS short", Shape("SolidBooster", PartSize.XS, 1.35)),
    ];
    private static readonly (string, PartShape)[] InstrumentSheet =
    [
        ("solar panel", Shape("SolarPanel", PartSize.XS, .6, .04)), ("solar wing", Shape("SolarPanel", PartSize.S, .8, 2.6, .2)), ("battery pack", Shape("Battery", PartSize.XS, .3, .16)), ("battery M", Shape("Battery", PartSize.M, .4)), ("generator", Shape("Battery", PartSize.XS, .7, .35, detail: "generator")), ("whip aerial", Shape("Antenna", PartSize.XS, 1.6, .05)), ("dish", Shape("Antenna", PartSize.S, .9, .9, .3)), ("spotlight", Shape("Light", PartSize.XS, .18, .15)),
        ("thermometer", Shape("Science", PartSize.XS, .3, .06, detail: "temperature")), ("barometer", Shape("Science", PartSize.XS, .25, .12, detail: "pressure")), ("camera", Shape("Science", PartSize.XS, .35, .3, detail: "imaging")), ("magnetometer", Shape("Science", PartSize.XS, .3, 1.4, .2, "magnetic-field")), ("seismometer", Shape("Science", PartSize.XS, .4, .35, detail: "seismic")), ("spectrometer", Shape("Science", PartSize.XS, .4, .3, detail: "composition")), ("sample kit", Shape("Science", PartSize.XS, .45, .25, detail: "surface-sample")),
    ];

    /// <summary>The docking ports, face on above and from the side below, each filling its own cell.</summary>
    private static StudioScreen Ports(GameServices services)
    {
        var ports = services.Parts.Parts.Where(p => p.Docking is not null).OrderBy(p => p.Top).ToArray(); double wide = ports.Length * 1.3;
        return new(services, Look(new(0, 0, wide * 9 / 16 / 2 / Math.Tan(14 * Math.PI / 180) + 1.4), Vec3d.Zero, 28), new(.075f, .082f, .092f), studio =>
        {
            for (int i = 0; i < ports.Length; i++)
                for (int row = 0; row < 2; row++)
                {
                    double scale = 1 / (2 * PartDimensions.Radius(ports[i])); bool side = PartDimensions.IsSurfacePart(ports[i]);
                    QuatD face = side ? QuatD.FromAxisAngle(Vec3d.UnitY, -Math.PI / 2 + (row == 0 ? .3 : 1.25)) : QuatD.FromAxisAngle(Vec3d.UnitX, row == 0 ? 1.15 : .22) * QuatD.FromAxisAngle(Vec3d.UnitY, -.3);
                    Vec3d at = new((i - (ports.Length - 1) / 2.0) * 1.3, row == 0 ? .55 : -.6, 0), middle = new(0, PartDimensions.Height(ports[i]) / 2, 0);
                    studio.Craft.DrawPart(ports[i], new WorldTransform(at - face.Rotate(middle) * scale, face, scale), new PartPresentation(0)); if (row == 1) studio.Label(at - Vec3d.UnitY * .6, ports[i].Name);
                }
        });
    }

    /// <summary>The stock fleet, side by side.</summary>
    private static StudioScreen Fleet(GameServices services, params string[] only)
    {
        var crafts = PartCatalog.StockCrafts(services.Content).Where(d => only.Length == 0 || only.Contains(d.Id)).Select(d => (d.Name, Loadout: services.Parts.Build(d))).ToArray();
        double wide = 0; var at = new List<double>(); double tall = crafts.Max(c => c.Loadout.HeightMeters); foreach (var c in crafts) { double half = Math.Max(c.Loadout.RadiusMeters * 1.7, 2.2); at.Add(wide + half); wide += half * 2; }
        double extent = Math.Max(tall * 1.15, wide * 9 / 16 * 1.05); var middle = new Vec3d(wide / 2, tall / 2, 0);
        return new(services, Look(middle + new Vec3d(0, extent * .1, extent / 2 / Math.Tan(14 * Math.PI / 180)), middle, 28), new(.075f, .082f, .092f), studio =>
        { for (int i = 0; i < crafts.Length; i++) { studio.Craft.DrawLoadout(crafts[i].Loadout, new Vec3d(at[i], 0, 0), QuatD.FromAxisAngle(Vec3d.UnitY, -.4), false); studio.Label(new Vec3d(at[i], -tall * .03, 0), crafts[i].Name); } });
    }

    /// <summary>A stock design in flight instead of the default rocket.</summary>
    private static FlightScreen StageCraft(GameServices services, string design, LaunchKind launch, int ticks, Action<FlightSession>? pilot, Action<FlightScreen> frame) =>
        StageCraft(services, PartCatalog.StockCrafts(services.Content).First(d => d.Id == design), launch, ticks, pilot, frame);
    private static FlightScreen StageCraft(GameServices services, CraftDesign design, LaunchKind launch, int ticks, Action<FlightSession>? pilot, Action<FlightScreen> frame)
    {
        var screen = new FlightScreen(services, new FlightSession(services.Content, services.Content.Get<WorldDefinition>("systems", "sol"), services.Parts.Build(design), launch, design.Name));
        for (int i = 0; i < ticks; i++) { pilot?.Invoke(screen.Session); screen.FixedTick(); }
        frame(screen); return screen;
    }
    private static readonly CraftDesign DropTest = new("drop-test", "Drop Test", [new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("shield", "shield-S", "pod")]);

    private static StudioScreen Plumes(GameServices services)
    {
        (string Id, PlumeStyle? Style)[] engines = [("starter-S", null), ("vacuum-S", null), ("heavy-S", null), ("heavy-S", PlumeStyle.Solid)]; double[] pressures = [1, .05, 1e-5];
        return new(services, Look(new(0, -1, 62), new(0, -1, 0), 32), new(.012f, .016f, .024f), studio =>
        {
            for (int i = 0; i < engines.Length; i++) for (int j = 0; j < pressures.Length; j++)
            {
                var part = services.Parts[engines[i].Id]; var at = new Vec3d((i - 1.5) * 15 + (j - 1) * 4.4, 13, 0); studio.Craft.DrawPart(part, new WorldTransform(at, QuatD.Identity, 1), new PartPresentation(0, .9f));
                studio.Craft.DrawEngine(part, at, QuatD.Identity, -Vec3d.UnitY, 1, CraftVisuals.ExpansionAt(pressures[j]), engines[i].Style ?? CraftVisuals.StyleOf(part), i * 7 + j);
                studio.Label(at + new Vec3d(0, 2.6, 0), j == 0 ? "sea level" : j == 1 ? "0.05 atm" : "vacuum"); if (j == 1) studio.Label(at + new Vec3d(0, 3.6, 0), engines[i].Style is null ? part.Id : "solid (style)");
            }
        });
    }

    /// <summary>Burns retrograde from orbit and falls until the air glows.</summary>
    private static void Deorbit(FlightScreen flight)
    {
        var s = flight.Session; s.Controls.Sas = SasMode.Retrograde; for (int i = 0; i < 1500; i++) flight.FixedTick();
        s.Controls.Throttle = 1; for (int i = 0; i < 6000 && s.Telemetry.Orbit is { PeriapsisAltitude: > 12000 } && s.Telemetry.StageFuelKg > 1; i++) flight.FixedTick(); s.Controls.Throttle = 0;
        for (int i = 0; i < 60000 && EffectLight.HeatLevel(s.Telemetry.HeatFlux, s.Telemetry.SurfaceSpeed) < .8 && s.Active.Condition != HullCondition.Destroyed; i++) { s.RequestedWarp = s.Telemetry.AltitudeDatum > 72000 ? 50 : 1; flight.FixedTick(); }
        Console.WriteLine($"reentry alt {s.Telemetry.AltitudeDatum:F0} speed {s.Telemetry.SurfaceSpeed:F0} flux {s.Telemetry.HeatFlux:E2} {s.Active.Condition}");
    }

    /// <summary>Lets pad time pass until the sun reaches an elevation, for dawn and night shots.</summary>
    private static void WaitForSun(FlightSession session, double sine, bool rising)
    {
        double last = Sine();
        for (int i = 0; i < 3000; i++) { session.RequestedWarp = 500; session.Tick(); double now = Sine(); if (Math.Abs(now - sine) < .004 && now > last == rising) break; last = now; }
        session.RequestedWarp = 1; session.Tick();
        double Sine() { double t = session.Clock.CurrentSeconds; return Vec3d.Dot(session.Telemetry.Up, (session.System.Root.AbsolutePosition(t) - session.Vessel.Parent.AbsolutePosition(t)).Normalized()); }
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> CraftScenes()
    {
        void Hold(IScreen screen, int _) { var s = (FlightScreen)screen; s.FixedTick(); }
        void Fly(IScreen screen, int _) { var s = (FlightScreen)screen; Ascend(s.Session); s.FixedTick(); }
        yield return new("parts-S", s => Parts(s, x => x.Parts.Parts.Where(p => p.Bottom == PartSize.S)), Frames: 3);
        yield return new("parts-M", s => Parts(s, x => x.Parts.Parts.Where(p => p.Bottom == PartSize.M)), Frames: 3);
        yield return new("parts-tanks", s => Parts(s, x => x.Parts.Parts.Where(p => p.Kind == PartKind.Tank), 1.1), Frames: 3);
        yield return new("parts-pods", s => Parts(s, x => x.Parts.Parts.Where(p => p.Kind == PartKind.Command), 1.1), Frames: 3);
        foreach (string id in new[] { "command-M", "tank-L", "starter-S", "starter-L", "starter-XL", "heavy-M", "heavy-L", "heavy-XL", "vacuum-M", "gear-S", "decoupler-M", "radial-M", "adapter-S-M" })
            yield return new("part-" + id, s => Parts(s, x => [x.Parts[id]], 1.6), Frames: 3);
        yield return new("part-gear-deployed", s => Parts(s, x => [x.Parts["gear-S"]], 2.4, 1, drop: 1.4), Frames: 3);
        yield return new("sheet-recovery", s => Sheet(s, RecoverySheet, 7, 0, 1), Frames: 3);
        yield return new("sheet-opening", s => Sheet(s, RecoverySheet, 7, .3, .6), Frames: 3);
        yield return new("sheet-control", s => Sheet(s, ControlSheet, 7, 0), Frames: 3);
        yield return new("sheet-docking", Ports, Frames: 3);
        yield return new("sheet-instruments", s => Sheet(s, InstrumentSheet, 8, 0, 1), Frames: 3);
        yield return new("sheet-catalogue", s => Sheet(s, s.Parts.Parts.Select(p => (p.Id, PartShape.Of(p))).ToArray(), 14, 0), Frames: 3);
        yield return new("plumes", Plumes, Frames: 30);
        yield return new("pad-beauty", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 38; f.Camera.Yaw = -.55; f.Camera.Pitch = .02; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-close", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 13; f.Camera.Yaw = .5; f.Camera.Pitch = .15; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-night", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { WaitForSun(f.Session, -.35, false); f.Camera.Distance = 44; f.Camera.Yaw = -.5; f.Camera.Pitch = .06; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-air", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 900; f.Camera.Yaw = -.6; f.Camera.Pitch = .42; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-map", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 2600; f.Camera.Yaw = .4; f.Camera.Pitch = .9; f.Hud.Visible = false; }), Hold, 6);
        yield return new("liftoff-smoke", s => StageFlight(s, LaunchKind.Pad, 118, Ascend, f => { f.Camera.Distance = 175; f.Camera.Yaw = -.45; f.Camera.Pitch = -.14; f.Hud.Visible = false; }), Fly, 20);
        yield return new("liftoff-cloud", s => StageFlight(s, LaunchKind.Pad, 330, Ascend, f => { f.Camera.Distance = 1150; f.Camera.Yaw = -.5; f.Camera.Pitch = -.2; f.Hud.Visible = false; }), Fly, 20);
        yield return new("liftoff-ignition", s => StageFlight(s, LaunchKind.Pad, 22, Ascend, f => { f.Camera.Distance = 40; f.Camera.Yaw = .35; f.Camera.Pitch = .04; f.Hud.Visible = false; }), Fly, 20);
        yield return new("liftoff-wide", s => StageFlight(s, LaunchKind.Pad, 175, Ascend, f => { f.Camera.Distance = 330; f.Camera.Yaw = -.5; f.Camera.Pitch = -.12; f.Hud.Visible = false; }), Fly, 20);
        yield return new("ascent-trail", s => StageFlight(s, LaunchKind.Pad, 900, Ascend, f => { f.Camera.Distance = 150; f.Camera.Yaw = .9; f.Camera.Pitch = .1; f.Hud.Visible = false; }), Fly, 20);
        yield return new("transonic", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { for (int i = 0; i < 6000 && f.Session.Telemetry.Mach < 1; i++) { Ascend(f.Session); f.FixedTick(); } f.Camera.Distance = 40; f.Camera.Yaw = .9; f.Camera.Pitch = .1; f.Hud.Visible = false; }), Fly, 6);
        yield return new("vacuum-burn", s => StageFlight(s, LaunchKind.Orbit, 0, null, f => { f.Session.Controls.Throttle = 1; for (int i = 0; i < 120; i++) f.FixedTick(); f.Camera.Distance = 26; f.Camera.Yaw = .8; f.Camera.Pitch = .15; f.Hud.Visible = false; }), Hold, 6);
        yield return new("reentry", s => StageFlight(s, LaunchKind.Orbit, 0, null, f => { Deorbit(f); f.Camera.Distance = 24; f.Camera.Yaw = .9; f.Camera.Pitch = .12; f.Hud.Visible = false; }), Hold, 10);
        yield return new("staging", s => StageFlight(s, LaunchKind.Pad, 0, null, f =>
        {
            for (int i = 0; i < 9000 && f.Session.Crafts.Count == 1; i++) { Ascend(f.Session); f.FixedTick(); }
            f.Camera.Distance = 26; f.Camera.Yaw = .5; f.Camera.Pitch = .1; f.Hud.Visible = false;
        }), Fly, 14);
        yield return new("explosion", s => StageFlight(s, LaunchKind.Descent, 0, null, f =>
        {
            for (int i = 0; i < 6000 && f.Session.Active.Condition != HullCondition.Destroyed; i++) f.FixedTick();
            f.Camera.Distance = 60; f.Camera.Yaw = -.75; f.Camera.Pitch = .1; f.Hud.Visible = false;
        }), Hold, 26);
        yield return new("explosion-late", s => StageFlight(s, LaunchKind.Descent, 0, null, f =>
        {
            for (int i = 0; i < 6000 && f.Session.Active.Condition != HullCondition.Destroyed; i++) f.FixedTick();
            for (int i = 0; i < 150; i++) f.FixedTick(); f.Camera.Distance = 80; f.Camera.Yaw = -.75; f.Camera.Pitch = .1; f.Hud.Visible = false;
        }), Hold, 6);
        yield return new("fleet", s => Fleet(s), Frames: 3);
        yield return new("pad-heavy", s => StageCraft(s, "dray-horse", LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 66; f.Camera.Yaw = -.62; f.Camera.Pitch = .0; f.Hud.Visible = false; }), Hold, 6);
        yield return new("liftoff-heavy", s => StageCraft(s, "dray-horse", LaunchKind.Pad, 1, t => t.Stage(), f => { for (int i = 0; i < 230; i++) { Ascend(f.Session); f.FixedTick(); } f.Camera.Distance = 190; f.Camera.Yaw = -.5; f.Camera.Pitch = -.12; f.Hud.Visible = false; }), Fly, 14);
        yield return new("boosters-away", s => StageCraft(s, "dray-horse", LaunchKind.Pad, 1, t => t.Stage(), f =>
        {
            var session = f.Session; bool spent = false; session.EventRaised += e => spent |= e.Kind == FlightEventKind.StageSeparated;
            for (int i = 0; i < 9000 && !spent; i++) { Ascend(session); if (i > 200 && !session.Active.Engines.Any(e => e.Part.Definition.IsSolid)) session.Stage(); f.FixedTick(); }
            f.Camera.Distance = 62; f.Camera.Yaw = -.5; f.Camera.Pitch = .25; f.Hud.Visible = false;
        }), Fly, 14);
        yield return new("touchdown", s => StageCraft(s, DropTest, LaunchKind.Descent, 1, t => t.Stage(), f =>
        {
            bool down = false; f.Session.EventRaised += e => down |= e.Kind is FlightEventKind.Splashdown or FlightEventKind.Touchdown;
            for (int i = 0; i < 20000 && !down; i++) f.FixedTick(); f.Camera.Distance = 16; f.Camera.Yaw = -.6; f.Camera.Pitch = .12; f.Hud.Visible = false;
        }), Hold, 28);
        yield return new("plume-close", s => StageFlight(s, LaunchKind.Pad, 420, Ascend, f => { f.Camera.Distance = 62; f.Camera.Yaw = -.6; f.Camera.Pitch = .1; f.Hud.Visible = false; }), Fly, 14);
        // Exhaust in every state that matters: how thick the air is, how the engines are throttled and where the camera stands.
        CaptureScene Plume(string name, string craft, double altitude, double distance, double yaw, double pitch, double throttle = 1, bool night = false, bool astern = false) =>
            new("plume-" + name, s => StageCraft(s, craft, LaunchKind.Pad, 0, null, f =>
            {
                if (night) WaitForSun(f.Session, -.35, false); f.Session.Stage();
                for (int i = 0; i < 30000 && f.Session.Telemetry.AltitudeDatum < altitude; i++) { Ascend(f.Session); f.FixedTick(); }
                f.Session.Controls.Throttle = throttle; for (int i = 0; i < 40; i++) f.FixedTick();
                f.Camera.Distance = distance; f.Camera.Yaw = yaw; f.Camera.Pitch = pitch; f.Hud.Visible = false; if (!astern) return;
                // Straight behind the craft, with the angles given as an offset.
                var t = f.Session.Telemetry; Vec3d back = -t.Orientation.Rotate(Vec3d.UnitY), north = Vec3d.Cross(t.Up, t.East);
                f.Camera.Yaw = Math.Atan2(Vec3d.Dot(back, t.East), -Vec3d.Dot(back, north)) + yaw; f.Camera.Pitch = Math.Asin(Vec3d.Dot(back, t.Up)) + pitch;
            }), Hold, 6);
        yield return Plume("low", "dray-horse", 700, 34, -.6, .05);
        yield return Plume("throttled", "dray-horse", 700, 34, -.6, .05, .25);
        yield return Plume("mid", "dray-horse", 12000, 60, .9, .1);
        yield return Plume("high", "dray-horse", 32000, 60, .9, .1);
        yield return Plume("below", "dray-horse", 900, 45, .5, -1.1);
        yield return Plume("inside", "dray-horse", 5000, 34, .02, .02, astern: true);
        yield return Plume("inside-high", "dray-horse", 34000, 22, .1, .1, astern: true);
        yield return Plume("far", "dray-horse", 12000, 900, .9, .1);
        yield return Plume("night", "dray-horse", 1500, 70, -.6, .1, night: true);
        yield return Plume("night-high", "dray-horse", 40000, 60, .9, .1, night: true);
        yield return new("parachutes", s => StageCraft(s, DropTest, LaunchKind.Descent, 1, t => t.Stage(), f => { for (int i = 0; i < 1100; i++) f.FixedTick(); f.Camera.Distance = 34; f.Camera.Yaw = -.6; f.Camera.Pitch = -.05; f.Hud.Visible = false; }), Hold, 14);
    }
}
