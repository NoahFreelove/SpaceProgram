using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>Orbit lines, markers and labels drawn over the shared 3D scene in map mode.</summary>
internal sealed class MapView(GameServices services)
{
    private readonly Dictionary<string, (OrbitalElements Orbit, Vec3d[] Points)> _lines = new(StringComparer.Ordinal);
    private Vec3d[] _scratch = [];
    internal FlightCamera Camera { get; } = new() { Distance = 4e6, Pitch = .7, MinDistance = 1000 };
    /// <summary>Body or vessel name the camera follows; null follows the active craft's parent.</summary>
    internal string? Focus { get; set; }

    internal void Frame(FlightSession session)
    {
        double time = session.Clock.CurrentSeconds;
        Camera.Focus = session.System[Focus ?? session.Telemetry.BodyName].AbsolutePosition(time);
        Camera.Up = Camera.Axis = Vec3d.UnitY;
    }
    internal void DrawScene(FlightSession session)
    {
        double time = session.Clock.CurrentSeconds;
        foreach (var body in session.System.Bodies)
            if (body.Orbit is { } orbit && body.Parent is { } parent) Line(body.Name, orbit, parent, time, new(.35f, .45f, .65f, .8f));
        if (session.Telemetry.Orbit is { } own) Line("ship", own.Elements, session.Vessel.Parent, time, new(.3f, 1, .55f, 1));
    }
    private void Line(string key, in OrbitalElements orbit, CelestialBody parent, double time, Vector4 color)
    {
        if (!_lines.TryGetValue(key, out var line) || line.Orbit != orbit)
        {
            double bound = Math.Max(orbit.PeriapsisRadius * 2, double.IsFinite(parent.SoiRadius) ? parent.SoiRadius : orbit.PeriapsisRadius * 50);
            try { _lines[key] = line = (orbit, OrbitSampler.SamplePositions(orbit, 512, bound)); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
        }
        if (_scratch.Length < line.Points.Length) _scratch = new Vec3d[line.Points.Length];
        Vec3d origin = parent.AbsolutePosition(time);
        for (int i = 0; i < line.Points.Length; i++) _scratch[i] = origin + line.Points[i];
        services.Renderer.DrawLine(_scratch.AsSpan(0, line.Points.Length), color, !orbit.IsHyperbolic);
    }
    internal void DrawUi(FlightSession session)
    {
        double time = session.Clock.CurrentSeconds; var list = ImGui.GetBackgroundDrawList();
        void Label(Vec3d world, string text, Vector4 color)
        {
            if (!services.Renderer.TryProject(world, out var pixel)) return;
            var p = services.Ui.FramebufferToOverlay(pixel);
            list.AddCircleFilled(p, 4, Ui.Theme.Color(color)); list.AddText(p + new Vector2(8, -7), Ui.Theme.Color(color), text);
        }
        foreach (var body in session.System.Bodies) Label(body.AbsolutePosition(time), body.Name, Ui.Theme.Text);
        Label(session.Vessel.AbsolutePosition(time), session.Active.VesselName, Ui.Theme.Good);
    }
}
