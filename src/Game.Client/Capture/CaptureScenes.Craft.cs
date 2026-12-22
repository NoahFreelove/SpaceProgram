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

    private static StudioScreen Parts(GameServices services, Func<GameServices, IEnumerable<PartDefinition>> choose, double spacing = 1.25, double deploy = 0, int perRow = 6)
    {
        var parts = choose(services).ToArray(); double widest = parts.Max(p => PartRules.Diameter(p.Bottom > p.Top ? p.Bottom : p.Top)), pitch = widest * spacing, tallest = parts.Max(PartDimensions.Height), line = tallest + widest * .45; int rows = (parts.Length + perRow - 1) / perRow;
        Vec3d middle = new(0, (rows - 1) * -line / 2 + tallest / 2, 0); double extent = Math.Max(rows * line * 1.02, Math.Min(parts.Length, perRow) * pitch * 9 / 16 * 1.04);
        return new(services, Look(middle + new Vec3d(0, extent * .22, extent / 2 / Math.Tan(14 * Math.PI / 180) + widest), middle, 28), new(.075f, .082f, .092f), studio =>
        {
            for (int i = 0; i < parts.Length; i++)
            {
                int row = i / perRow, column = i % perRow, count = Math.Min(perRow, parts.Length - row * perRow); var at = new Vec3d((column - (count - 1) / 2.0) * pitch, -row * line, 0);
                studio.Craft.DrawPart(parts[i], new WorldTransform(at, QuatD.FromAxisAngle(Vec3d.UnitY, -.12), 1), new PartPresentation(deploy, Variant: i % 3)); studio.Label(at + new Vec3d(0, -widest * .06, widest * .5), parts[i].Id);
            }
        });
    }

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
        yield return new("part-gear-deployed", s => Parts(s, x => [x.Parts["gear-S"]], 4.2, 1), Frames: 3);
        yield return new("plumes", Plumes, Frames: 30);
        yield return new("pad-beauty", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 38; f.Camera.Yaw = -.55; f.Camera.Pitch = .02; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-close", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 13; f.Camera.Yaw = .5; f.Camera.Pitch = .15; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-night", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { WaitForSun(f.Session, -.35, false); f.Camera.Distance = 44; f.Camera.Yaw = -.5; f.Camera.Pitch = .06; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-air", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 900; f.Camera.Yaw = -.6; f.Camera.Pitch = .42; f.Hud.Visible = false; }), Hold, 6);
        yield return new("pad-map", s => StageFlight(s, LaunchKind.Pad, 0, null, f => { f.Camera.Distance = 2600; f.Camera.Yaw = .4; f.Camera.Pitch = .9; f.Hud.Visible = false; }), Hold, 6);
        yield return new("liftoff-smoke", s => StageFlight(s, LaunchKind.Pad, 150, Ascend, f => { f.Camera.Distance = 62; f.Camera.Yaw = -.4; f.Camera.Pitch = .0; f.Hud.Visible = false; }), Fly, 20);
        yield return new("liftoff-ignition", s => StageFlight(s, LaunchKind.Pad, 22, Ascend, f => { f.Camera.Distance = 40; f.Camera.Yaw = .35; f.Camera.Pitch = .04; f.Hud.Visible = false; }), Fly, 20);
        yield return new("staging", s => StageFlight(s, LaunchKind.Pad, 0, null, f =>
        {
            for (int i = 0; i < 9000 && f.Session.Crafts.Count == 1; i++) { Ascend(f.Session); f.FixedTick(); }
            f.Camera.Distance = 26; f.Camera.Yaw = .5; f.Camera.Pitch = .1; f.Hud.Visible = false;
        }), Fly, 14);
        yield return new("explosion", s => StageFlight(s, LaunchKind.Descent, 0, null, f =>
        {
            for (int i = 0; i < 6000 && f.Session.Active.Condition != HullCondition.Destroyed; i++) f.FixedTick();
            f.Camera.Distance = 60; f.Camera.Pitch = .12; f.Hud.Visible = false;
        }), Hold, 26);
        yield return new("explosion-late", s => StageFlight(s, LaunchKind.Descent, 0, null, f =>
        {
            for (int i = 0; i < 6000 && f.Session.Active.Condition != HullCondition.Destroyed; i++) f.FixedTick();
            for (int i = 0; i < 150; i++) f.FixedTick(); f.Camera.Distance = 80; f.Camera.Pitch = .12; f.Hud.Visible = false;
        }), Hold, 6);
    }
}
