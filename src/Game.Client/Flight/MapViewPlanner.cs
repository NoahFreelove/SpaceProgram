using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using ImGuiNET;

namespace Game.Client.Flight;

internal sealed partial class MapView
{
    private static readonly double[] Steps = [.1, 1, 10, 100]; private static readonly string[] StepNames = ["0.1", "1", "10", "100"];
    private static readonly Icon[] HandleIcons = [Icon.Prograde, Icon.Retrograde, Icon.Normal, Icon.AntiNormal, Icon.RadialOut, Icon.RadialIn];
    private static readonly string[] HandleNames =
        ["Prograde: raise the far side", "Retrograde: lower the far side", "Normal: tilt the orbit up", "Anti-normal: tilt the orbit down",
        "Radial out: swing the orbit", "Radial in: swing the orbit"];
    private int _step = 1;

    /// <summary>Draws every node and its handles. Returns true while the mouse belongs to one of them.</summary>
    private bool DrawNodes(Canvas canvas, MapProjection view, FlightSession session, double now, bool free)
    {
        var io = ImGui.GetIO(); bool busy = false; if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) { _grab = -1; _moving = false; }
        if (_plan is null) return false;
        for (int i = 0; i < Math.Min(session.Plan.Nodes.Count, _plan.NodeLegs.Count); i++)
        {
            var node = session.Plan.Nodes[i]; var leg = _plan.NodeLegs[i];
            double time = session.Clock.ToSeconds(new(node.Tick));
            var state = OrbitalMechanics.ToStateVectors(leg.Leg.Elements, time);
            Vec3d world = Anchor(session, leg.Body, session.Clock.ToSeconds(new(leg.StartTick)), now) + state.Position;
            if (node.Burn is { } fixedTo && fixedTo.Body == leg.Body.Name) world += fixedTo.Position - state.Position;
            if (!view.TryProject(world, out var at)) continue;
            bool selected = i == _node, over = free && _grab < 0 && (io.MousePos - at).Length() < 13;
            canvas.Disc(at, 12, Theme.Color(new Vector4(.03f, .045f, .07f, .9f)));
            canvas.Ring(at, 12, Theme.Color(Theme.Plan, selected || over ? 1 : .7f), selected ? 2 : 1.4f);
            Icons.Draw(canvas, Icon.Maneuver, at, 7.5f, Theme.Color(Theme.Plan), 1.5f);
            _taken.Add((at - new Vector2(16), at + new Vector2(16)));
            if (selected)
            {
                (Vec3d prograde, Vec3d normal, Vec3d radial) frame; try { frame = ManeuverFrame.FromState(state); } catch (ArgumentException) { continue; }
                var handles = ManeuverGizmo.Handles(view, frame.prograde, frame.normal, frame.radial);
                int hot = _grab >= 0 ? _grab : free ? ManeuverGizmo.Hit(io.MousePos, at, handles) : -1;
                if (over && hot >= 0 && (io.MousePos - at).Length() < 11) hot = -1;
                if (hot >= 0)
                {
                    busy = true; ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (_grab < 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _grab = hot; services.Audio.PlayUi(UiSound.Click); }
                    double change = io.MouseWheel != 0 ? Math.Sign(io.MouseWheel) * Steps[_step] : 0;
                    if (_grab >= 0)
                        change += ManeuverGizmo.Rate(ManeuverGizmo.Pull(io.MousePos, at,
                            handles[_grab / 2] * (_grab % 2 == 0 ? 1 : -1))) * io.DeltaTime;
                    if (change != 0) Edit(session, node with { DeltaVPnr = ManeuverGizmo.Adjust(node.DeltaVPnr, hot, change) });
                    if (_grab < 0) Kit.Tooltip($"Drag to change, or scroll for {Steps[_step]:0.#} m/s steps", HandleNames[hot]);
                }
                for (int h = 0; h < 6; h++)
                {
                    var offset = handles[h / 2] * (h % 2 == 0 ? 1 : -1); var d = Vector2.Normalize(offset);
                    bool active = h == hot;
                    if (h == _grab) offset = d * Math.Clamp(offset.Length() + ManeuverGizmo.Pull(io.MousePos, at, offset), 20, 150);
                    var color = Icons.ColorOf(HandleIcons[h]); var p = at + offset;
                    canvas.Line(at + d * 13, p - d * ManeuverGizmo.HandleRadius, Theme.Color(color, active ? 1 : .6f), active ? 2.4f : 1.7f);
                    canvas.Disc(p, ManeuverGizmo.HandleRadius, Theme.Color(new Vector4(.03f, .045f, .07f, .92f)));
                    canvas.Ring(p, ManeuverGizmo.HandleRadius, Theme.Color(color, active ? 1 : .55f), active ? 2 : 1.2f);
                    Icons.Draw(canvas, HandleIcons[h], p, 7.5f, Theme.Color(color), 1.4f);
                    _taken.Add((p - new Vector2(13), p + new Vector2(13)));
                }
                if (_grab >= 0)
                {
                    double value = (_grab / 2) switch { 0 => node.DeltaVPnr.X, 1 => node.DeltaVPnr.Y, _ => node.DeltaVPnr.Z };
                    canvas.TextOver(Fonts.Strong, io.MousePos + new Vector2(20, 0), Format.SignedSpeed(value) + " m/s",
                        Theme.Color(Icons.ColorOf(HandleIcons[_grab])), new(0, .5f));
                }
            }
            if (over || _moving && selected)
            {
                busy = true; ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _node = i; _moving = true; _picked = null; services.Audio.PlayUi(UiSound.Click); }
                if (_moving && selected && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4))
                {
                    var path = new ConicPath(leg.Leg.Elements);
                    double start = path.AnomalyAt(time), half = path.IsOpen ? 1.5 : Math.PI;
                    OrbitLines.Trace(path, world - state.Position, start - half, start + half, view, _scratch);
                    var (anomaly, distance, _) = OrbitLines.Pick(_scratch, io.MousePos);
                    if (distance < 400)
                        Edit(session, node with { Tick = ManeuverGizmo.TickAt(path, anomaly, node.Tick,
                            Math.Max(session.Clock.TickCount + 1, leg.StartTick + 1), leg.EndTick - 1, session.Clock) });
                }
                else if (io.MouseWheel != 0 && selected)
                    Edit(session, node with { Tick = Math.Max(session.Clock.TickCount + 1, node.Tick
                        + Math.Sign(io.MouseWheel) * (long)(Math.Max(1, leg.Leg.Elements.IsHyperbolic ? 10
                        : leg.Leg.Elements.Period / 720) / session.Clock.FixedDeltaTime)) });
                if (!_moving)
                    Kit.Tooltip($"{Format.DeltaV(node.DeltaVPnr.Length)}, in {_hud!.CalendarOf(session).Duration(time - now)}\nDrag along the orbit to change when it happens",
                        $"Planned burn {i + 1}");
            }
            if (busy) ImGui.SetNextFrameWantCaptureMouse(true);
        }
        return busy;
    }

    private void Edit(FlightSession session, PlannedManeuver edited)
    {
        if (_node < 0 || _node >= session.Plan.Nodes.Count) return; _node = session.Plan.Replace(session.Plan.Nodes[_node], edited);
    }

    private void DrawNodeEditor(FlightSession session, FlightHud hud)
    {
        if (_node >= session.Plan.Nodes.Count) return;
        var node = session.Plan.Nodes[_node]; var calendar = hud.CalendarOf(session); var size = new Vector2(296, 312);
        var screen = ImGui.GetIO().DisplaySize;
        var min = new Vector2(screen.X - 14 - size.X, (hud.MapPanelsBottom ?? 700) - 10 - size.Y);
        hud.MapStackTop = min.Y; var canvas = Kit.BeginPanel("node", min, size, session.Plan.Nodes.Count > 1 ? $"Planned burn {_node + 1} of {session.Plan.Nodes.Count}"
            : "Planned burn"); int first = Ui.Focus.Mark();
        float x = min.X + 14, w = size.X - 28, y = min.Y + 34; Vec3d dv = node.DeltaVPnr; bool changed = false;
        double Axis(string name, Icon icon, double value)
        {
            Icons.Draw(canvas, icon, new(x + 8, y + 13), 7.5f, Theme.Color(Icons.ColorOf(icon)), 1.4f);
            canvas.Text(Fonts.Small, new(x + 24, y + 13), name, Theme.Color(Theme.Dim), new(0, .5f));
            ImGui.SetCursorScreenPos(new(x + 96, y)); if (Kit.Button("−##" + name, new(26, 26))) { value -= Steps[_step]; changed = true; }
            ImGui.SetCursorScreenPos(new(x + 126, y)); ImGui.SetNextItemWidth(w - 126 - 30);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, (26 - ImGui.GetFontSize()) / 2));
            ImGui.InputDouble("##" + name, ref value, 0, 0, "%.1f"); ImGui.PopStyleVar();
            if (ImGui.IsItemDeactivatedAfterEdit()) changed = true;
            ImGui.SetCursorScreenPos(new(x + w - 26, y)); if (Kit.Button("+##" + name, new(26, 26))) { value += Steps[_step]; changed = true; }
            y += 31; return value;
        }
        dv = new(Axis("Prograde", Icon.Prograde, dv.X), Axis("Normal", Icon.Normal, dv.Y), Axis("Radial", Icon.RadialOut, dv.Z));
        canvas.Text(Fonts.Small, new(x, y + 13), "Step, m/s", Theme.Color(Theme.Dim), new(0, .5f));
        ImGui.SetCursorScreenPos(new(x + 96, y)); _step = Kit.Segmented("step", StepNames, _step, w - 96, 26); y += 34;

        double until = session.Clock.ToSeconds(new(node.Tick)) - session.Clock.CurrentSeconds;
        canvas.Text(Fonts.Small, new(x, y + 13), "Burn in", Theme.Color(Theme.Dim), new(0, .5f)); long shift = 0;
        float bx = x + 96;
        void Shift(string label, double seconds)
        {
            ImGui.SetCursorScreenPos(new(bx, y));
            if (Kit.Button(label, new(26, 26), tip: seconds < 0 ? "Earlier" : "Later")) shift = (long)(seconds / session.Clock.FixedDeltaTime);
            bx += 30;
        }
        double pace = Math.Max(1, _plan?.NodeLegs.ElementAtOrDefault(_node)?.Leg.Elements is { IsHyperbolic: false } e
            ? Math.Round(e.Period / 360) : 10);
        Shift("−##t", -pace);
        canvas.Text(Fonts.Strong, new((bx + x + w - 30) / 2, y + 13), calendar.Duration(until), Theme.Color(Theme.Text), new(.5f, .5f));
        bx = x + w - 26; Shift("+##t", pace); y += 34;
        canvas.Rule(new(x, y), w, Theme.Color(Theme.Line)); y += 7;

        double total = dv.Length, available = session.Telemetry.TotalDeltaV, burn = StageAnalysis.BurnSeconds(session.Stages, total);
        y = Kit.Row(canvas, new(x, y), w, "Total", $"{Format.DeltaV(total)} of {Format.DeltaV(available)}", total > available ? Theme.Danger : null);
        var after = _plan?.Legs.FirstOrDefault(l => l.AfterNode == _node); string orbit = "—";
        if (after?.Leg.Elements is { } o)
            orbit = o.IsHyperbolic ? $"Escape / {Format.Distance(o.PeriapsisRadius - after.Body.Radius)}"
                : $"{Format.Distance(o.ApoapsisRadius - after.Body.Radius)} / {Format.Distance(o.PeriapsisRadius - after.Body.Radius)}";
        y = Kit.Row(canvas, new(x, y), w, "New Ap / Pe", orbit);
        var meets = _plan?.Legs.FirstOrDefault(l => l.AfterNode == _node && l.Leg.Transition == TrajectoryTransition.SoiEntry);
        if (meets?.Leg.NextBody is { } next)
        {
            var there = _plan!.Legs.SkipWhile(l => l != meets).Skip(1).First();
            double low = there.Leg.Elements.PeriapsisRadius - next.Radius;
            y = Kit.Row(canvas, new(x, y), w, $"{next.Name} periapsis", low < 0 ? "Impact" : Format.Distance(low), low < 0 ? Theme.Danger
                : Theme.Encounter);
        }
        else y = Kit.Row(canvas, new(x, y), w, "Burn time", double.IsFinite(burn) ? calendar.Duration(Math.Ceiling(burn)) : "Not enough propellant",
            double.IsFinite(burn) ? null : Theme.Danger);

        ImGui.SetCursorScreenPos(new(x, min.Y + size.Y - 42));
        if (Kit.Button("Delete", new(82, 30), ButtonKind.Danger)) { session.Plan.Remove(node); _node = -1; Kit.EndPanel(); return; }
        double half = StageAnalysis.BurnSeconds(session.Stages, total / 2), early = double.IsFinite(half) ? half : 0;
        ImGui.SetCursorScreenPos(new(x + 90, min.Y + size.Y - 42));
        if (Kit.Button("Warp to burn", new(w - 90, 30), ButtonKind.Primary, until - early > 25 && _node == 0))
            session.WarpTo(session.Clock.CurrentSeconds + until - early - 20);
        Lead("node", first); Kit.EndPanel(); if (changed || shift != 0) Edit(session, node with { DeltaVPnr = dv, Tick = Math.Max(session.Clock.TickCount + 1, node.Tick + shift) });
    }

    /// <summary>Small menu beside the clicked mark.</summary>
    private void DrawCard(FlightSession session, FlightHud hud, double now)
    {
        if (_picked is null) return;
        if (_marks.FirstOrDefault(m => m.Key == _picked) is not { } mark)
        {
            if (!_picked.StartsWith("body:", StringComparison.Ordinal) && !_picked.StartsWith("craft:", StringComparison.Ordinal)) _picked = null;
            return;
        }
        var lines = mark.Detail.Split('\n').Where(l => !l.StartsWith("Double-click", StringComparison.Ordinal)).ToArray();
        bool meet = mark.Object is { } it && session.Crafts.Any(c => c.VesselName == it && c != session.Active && !c.IsDebris);
        var size = new Vector2(224, 46 + lines.Length * 17 + 40 + (meet ? 34 : 0)); var screen = ImGui.GetIO().DisplaySize;
        var min = mark.At + new Vector2(18, 16); if (min.X + size.X > screen.X - 320) min.X = mark.At.X - size.X - 18;
        min = Vector2.Clamp(min, new(10, 50), screen - size - new Vector2(10, 10));
        var canvas = Kit.BeginPanel("card", min, size); int first = Ui.Focus.Mark(); float x = min.X + 14, w = size.X - 28;
        canvas.Text(Fonts.Strong, new(x, min.Y + 14), Fonts.Strong.Fit(mark.Title, w), Theme.Color(mark.Color));
        for (int i = 0; i < lines.Length; i++) canvas.Text(Fonts.Small, new(x, min.Y + 37 + i * 17), lines[i], Theme.Color(Theme.Dim));
        float half = (w - 8) / 2; ImGui.SetCursorScreenPos(new(x, min.Y + size.Y - 40));
        if (mark.Object is { } name)
        {
            DrawObjectActions(session, name, new(x, min.Y + size.Y - (meet ? 74 : 40)), w);
            if (meet) { ImGui.SetCursorScreenPos(new(x, min.Y + size.Y - 40)); if (Kit.Button("Plan how to meet it", new(w, 28), ButtonKind.Primary)) { TravelTo(session, name); _picked = null; } }
        }
        else if (mark.Time is { } time)
        {
            if (Kit.Button("Warp here", new(half, 28), ButtonKind.Normal, time - now > 5)) { session.WarpTo(time); _picked = null; }
            ImGui.SetCursorScreenPos(new(x + half + 8, min.Y + size.Y - 40));
            bool usable = mark.Leg is { } on && on.AfterNode == _plan?.Legs[^1].AfterNode && time > now + 1;
            if (Kit.Button("Plan burn", new(half, 28), ButtonKind.Primary, usable))
            {
                var node = new PlannedManeuver((long)Math.Round((time - session.Clock.EpochSeconds) / session.Clock.FixedDeltaTime), Vec3d.Zero);
                session.Plan.Add(node); _node = session.Plan.Nodes.ToList().IndexOf(node); _picked = null; Lead("node", true);
            }
        }
        Lead("card", first); Kit.EndPanel();
    }

    /// <summary>What can be done with a body or craft on the map; a craft with somebody aboard can be taken over.</summary>
    private void DrawObjectActions(FlightSession session, string name, Vector2 at, float width)
    {
        bool target = session.Target == name, active = name == session.Active.VesselName, own = active || name == session.Vessel.Parent.Name;
        bool fly = !active && session.Flyable.Any(c => c.VesselName == name), world = !own && session.System.Bodies.Any(b => b.Name == name && b.Parent is not null); float gap = 6, cell = (width - gap * (fly || world ? 2 : 1)) / (fly || world ? 3 : 2);
        ImGui.SetCursorScreenPos(at); if (Kit.Button("Focus", new(cell, 28))) { FocusOn(session, name); _picked = null; }
        ImGui.SetCursorScreenPos(at + new Vector2(cell + gap, 0));
        if (Kit.Button(target ? "Clear" : "Target", new(cell, 28), target || fly || world ? ButtonKind.Normal : ButtonKind.Primary, !own))
        {
            session.Target = target ? null : name; _picked = null;
        }
        if (world)
        {
            ImGui.SetCursorScreenPos(at + new Vector2(2 * (cell + gap), 0));
            if (Kit.Button("Go", new(cell, 28), ButtonKind.Primary, tip: "Plans a trip there")) { TravelTo(session, name); _picked = null; }
        }
        if (!fly) return;
        ImGui.SetCursorScreenPos(at + new Vector2(2 * (cell + gap), 0));
        if (Kit.Button("Fly", new(cell, 28), ButtonKind.Primary, tip: "Takes the controls of this craft")) { session.SwitchTo(name); _picked = null; }
    }

    private void DrawHeader(FlightSession session, Vector2 screen)
    {
        string name = Focus ?? session.Vessel.Parent.Name; float width = Fonts.Strong.Width(name) + 128;
        var min = new Vector2((screen.X - width) / 2, 14); var canvas = Kit.BeginPanel("map-header", min, new(width, 32));
        canvas.Label(new(min.X + 14, min.Y + 16), "Focus", Theme.Color(Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Strong, new(min.X + 62, min.Y + 16), name, Theme.Color(Theme.Text), new(0, .5f));
        ImGui.SetCursorScreenPos(min + new Vector2(width - 56, 4));
        if (Kit.Button("Next", new(52, 24), ButtonKind.Quiet, tip: $"Focus the next object ({services.Keys.NameOf(GameAction.NextFocus)})"))
            NextFocus(session);
        Kit.EndPanel();
    }
}
