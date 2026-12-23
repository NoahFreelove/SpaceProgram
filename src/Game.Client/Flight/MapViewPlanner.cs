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

    private void Edit(FlightSession session, PlannedManeuver edited)
    {
        if (_node < 0 || _node >= session.Plan.Nodes.Count) return; _node = session.Plan.Replace(session.Plan.Nodes[_node], edited);
    }

    private Vector2 _editorAt;
    private void DrawNodeEditor(FlightSession session, FlightHud hud)
    {
        if (_node >= session.Plan.Nodes.Count) return;
        var node = session.Plan.Nodes[_node]; var calendar = hud.CalendarOf(session); var size = new Vector2(296, 312);
        var screen = ImGui.GetIO().DisplaySize; Vector2 right = new(screen.X - 14 - size.X, (hud.MapPanelsBottom ?? 700) - 10 - size.Y), other = new(14, hud.MapSideBottom - size.Y);
        bool open = !_tripOpen && !hud.DrawerOpen && other.Y > hud.SideTop + 30 + hud.MapButtons, walked = Ui.Focus.Where is { } on && Kit.Inside(on.Min, _editorAt, _editorAt + size);
        bool left = EditorOnTheLeft(right, open ? other : null, size, walked); var min = _editorAt = left ? other : right;
        if (!left) hud.MapStackTop = min.Y; var canvas = Kit.BeginPanel("node", min, size, session.Plan.Nodes.Count > 1 ? $"Planned burn {_node + 1} of {session.Plan.Nodes.Count}"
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

        double total = dv.Length; var (available, burn) = session.PlannedBurn(_node);
        y = Kit.Row(canvas, new(x, y), w, "Total", $"{Format.DeltaV(total)} of {Format.DeltaV(available)}", total > available ? Theme.Danger : null);
        var after = _plan?.Legs.FirstOrDefault(l => l.AfterNode == _node); string orbit = "—";
        if (after?.Leg.Elements is { } o)
            orbit = o.IsHyperbolic ? $"Escape / {Format.Distance(o.PeriapsisRadius - after.Body.Radius)}"
                : $"{Format.Distance(o.ApoapsisRadius - after.Body.Radius)} / {Format.Distance(o.PeriapsisRadius - after.Body.Radius)}";
        y = Kit.Row(canvas, new(x, y), w, "New Ap / Pe", orbit);
        var there = _plan?.Legs.SkipWhile(l => l.AfterNode != _node || l.Leg.Transition != TrajectoryTransition.SoiEntry).Skip(1).FirstOrDefault();
        if (there?.AfterNode == _node && there.Body is { } next)
        {
            double low = there.Leg.Elements.PeriapsisRadius - next.Radius;
            y = Kit.Row(canvas, new(x, y), w, $"{next.Name} periapsis", low < 0 ? "Impact" : Format.Distance(low), low < 0 ? Theme.Danger
                : Theme.Encounter);
        }
        else y = Kit.Row(canvas, new(x, y), w, "Burn time", double.IsFinite(burn) ? calendar.Duration(Math.Ceiling(burn)) : "Not enough propellant",
            double.IsFinite(burn) ? null : Theme.Danger);

        ImGui.SetCursorScreenPos(new(x, min.Y + size.Y - 42));
        if (Kit.Button("Delete", new(82, 30), ButtonKind.Danger)) { session.Plan.Remove(node); _node = -1; Kit.EndPanel(); return; }
        double half = StageAnalysis.BurnSeconds(session.StagesForBurn, total / 2), early = double.IsFinite(half) ? half : 0;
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
        var lines = mark.Detail.Split('\n');
        bool meet = mark.Object is { } it && session.Crafts.Any(c => c.VesselName == it && c != session.Active && !c.IsDebris);
        var size = new Vector2(224, 46 + lines.Length * 17 + 40 + (meet ? 34 : 0)); var screen = ImGui.GetIO().DisplaySize;
        // Beside the mark, on whichever side leaves the planned burns alone.
        var min = Vector2.Zero; float least = float.PositiveInfinity; bool far = mark.At.X + 18 + size.X > screen.X - 320;
        foreach (var way in (ReadOnlySpan<Vector2>)[far ? new(-size.X - 18, 16) : new(18, 16), far ? new(18, 16) : new(-size.X - 18, 16), new(18, -size.Y - 16), new(-size.X - 18, -size.Y - 16)])
        {
            var wanted = mark.At + way; var spot = Vector2.Clamp(wanted, new(10, 50), screen - size - new Vector2(10, 10));
            float cost = Vector2.Distance(wanted, spot) + (GiveWay.Meets(spot, spot + size, 6) ? 1000 : 0); if (cost < least - .5f) (least, min) = (cost, spot);
        }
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
