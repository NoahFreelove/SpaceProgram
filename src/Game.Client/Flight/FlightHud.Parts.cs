using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Flight;

// The card for one part: how it is doing and what it can be told to do.
internal sealed partial class FlightHud
{
    /// <param name="Ready">False greys it out; <paramref name="Tip"/> then says why.</param>
    private readonly record struct PartAction(string Label, Action Do, bool Ready = true, string? Tip = null, bool Primary = false);
    private readonly List<PartAction> _actions = []; private readonly List<(string Label, string Value, Vector4? Color)> _facts = [];
    private string? _part; private Vector2 _partAt;

    internal void OpenPart(string id, Vector2 at) { _part = id; _partAt = at; }
    internal void ClosePart() => _part = null;
    internal bool PartOpen => _part is not null;

    private void DrawPartCard(FlightSession session, FlightTelemetry t)
    {
        var craft = session.Active.Loadout; if (_part is null) return;
        if (!craft.Has(_part)) { ClosePart(); return; }
        var part = craft[_part]; Study(session, t, part);
        bool limit = part.Definition.Kind == PartKind.Engine && !craft.Status[part.Index].Broken;
        int rows = (_actions.Count + 1) / 2;
        var size = new Vector2(248, 58 + _facts.Count * 20 + (limit ? 32 : 0) + (rows > 0 ? rows * 34 + 6 : 0) + 8);
        var min = Vector2.Clamp(_partAt, new(Margin, Margin), _screen - size - new Vector2(Margin, Margin));
        LeadLine(session, part, min, size);
        var canvas = Kit.BeginPanel("part", min, size, front: true); float x = min.X + 14, w = size.X - 28, y = min.Y + 52;
        PartIcons.Draw(canvas, part.Definition.Kind, min + new Vector2(24, 25), 10, Theme.Color(Theme.Accent));
        canvas.Text(Fonts.Strong, min + new Vector2(42, 18), Fonts.Strong.Fit(part.Definition.Name, w - 50), Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, min + new Vector2(42, 34), StateOf(session, part).Text, Theme.Color(StateOf(session, part).Color), new(0, .5f));
        if (Kit.Hit("close-part", min + new Vector2(size.X - 30, 7), new(22, 22), out _, out float glow)) ClosePart();
        Icons.Draw(canvas, Icon.Close, min + new Vector2(size.X - 19, 18), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));
        foreach (var (label, value, color) in _facts) y = Kit.Row(canvas, new(x, y), w, label, value, color);
        if (limit) { DrawThrustLimit(canvas, session, part, new(x, y + 2), w); y += 32; }
        y += 6; float half = (w - 8) / 2;
        for (int i = 0; i < _actions.Count; i++)
        {
            var a = _actions[i]; bool wide = i == _actions.Count - 1 && i % 2 == 0; ImGui.SetCursorScreenPos(new(x + (i % 2) * (half + 8), y + i / 2 * 34));
            if (Kit.Button(a.Label + "##part" + i, new(wide ? w : half, 28), a.Primary ? ButtonKind.Primary : ButtonKind.Normal, a.Ready, a.Tip)) a.Do();
        }
        Kit.EndPanel();
    }

    private void LeadLine(FlightSession session, InstalledPart part, Vector2 min, Vector2 size)
    {
        if (World is not { } view) return;
        var (origin, turn) = FrameOf(session);
        if (!view.TryProject(origin + turn.Rotate(CraftPicker.Middle(session.Active.Loadout, part)), out var at) || !view.OnScreen(at)) return;
        var near = Vector2.Clamp(at, min, min + size);
        if ((near - at).LengthSquared() > 100)
        {
            Canvas.Background.Line(near, at, Theme.Color(Theme.Accent, .55f), 1.2f); Canvas.Background.Disc(at, 2.5f, Theme.Color(Theme.Accent));
        }
    }

    private static void DrawThrustLimit(Canvas canvas, FlightSession session, InstalledPart part, Vector2 at, float width)
    {
        canvas.Text(Fonts.Small, at + new Vector2(0, 13), "Limit", Theme.Color(Theme.Dim), new(0, .5f));
        float share = 1 - (float)session.Active.Loadout.Status[part.Index].Cutback;
        ImGui.SetCursorScreenPos(at + new Vector2(38, 0)); if (Kit.Slider("limit", ref share, 0, 1, width - 38)) session.SetThrustLimit(part.Id, share);
    }

    // ---- what there is to say about a part ------------------------------

    /// <summary>Two or three words on how it is doing.</summary>
    private (string Text, Vector4 Color) StateOf(FlightSession session, InstalledPart part)
    {
        var craft = session.Active; var d = part.Definition; ref readonly var s = ref craft.Loadout.Status[part.Index];
        if (s.Broken) return ("Broken", Theme.Danger);
        if (d.Parachute is not null) return s.Phase switch
        {
            PartPhase.Stowed => ("Packed", Theme.Dim), PartPhase.Armed => ("Waiting for air", Theme.Warning), PartPhase.Reefed =>
                ("Partly open", Theme.Good), PartPhase.Deployed => ("Open", Theme.Good),
            PartPhase.Lost => ("Torn off", Theme.Danger), _ => ("Used", Theme.Dim),
        };
        if (d.HasEngine) return EngineState(craft, part);
        if (d.Solar is { } solar)
            return solar.Deployable && s.Phase != PartPhase.Deployed ? ("Folded", Theme.Dim) : session.Telemetry.Sunlight > .05
                ? ("In sunlight", Theme.Good) : ("In shadow", Theme.Dim);
        if (d.Science is not null) return s.Phase == PartPhase.Spent ? ("Used", Theme.Dim) : ("Ready", Theme.Good);
        if (d.Fairing is not null) return s.Phase == PartPhase.Stowed ? ("Closed", Theme.Dim) : ("Open", Theme.Dim);
        if (d.Leg is not null || d.Kind == PartKind.LandingGear) return craft.GearDeployed ? ("Down", Theme.Good) : ("Up", Theme.Dim);
        if (d.Docking is not null) return craft.Loadout.Assembly.HeldAt(part.Id) is not null ? ("Holding on", Theme.Good) : session.Telemetry.Docking?.PortId == part.Id ? ("In use", Theme.Accent) : ("Free", Theme.Dim);
        if (d.Antenna is not null) return session.Telemetry.Connected ? ("In touch with home", Theme.Good) : ("Nobody answers", Theme.Dim);
        if (d.Light is not null) return session.Telemetry.LightsOn ? ("On", Theme.Good) : ("Off", Theme.Dim);
        if (d.IsCommand) return craft.HasControl ? d.Command?.Crew > 0 && Aboard(session, part.Index) == 0 ? ("Nobody aboard", Theme.Dim) : (d.Command?.Crew > 0 ? "Crew aboard" : "Running", Theme.Good) : ("Not answering", Theme.Danger);
        return s.TemperatureK > 700 ? ("Hot", Theme.Warning) : ("In order", Theme.Dim);
    }

    private static (string Text, Vector4 Color) EngineState(FlightCraft craft, InstalledPart part)
    {
        if (craft.Engines.Any(e => e.Part.Id == part.Id && e.ThrustNewtons > 0)) return ("Running", Theme.Good);
        if (!craft.Loadout.ActiveEngines.Any(e => e.Id == part.Id)) return ("Waiting for its stage", Theme.Dim);
        if (craft.Loadout.Status[part.Index].Cutback >= 1) return ("Shut down", Theme.Warning);
        return craft.Loadout.ActiveFuelKg > 1e-3 ? ("Ready", Theme.Accent) : ("Out of propellant", Theme.Warning);
    }

    private void Study(FlightSession session, FlightTelemetry t, InstalledPart part)
    {
        _facts.Clear(); _actions.Clear(); var craft = session.Active; var loadout = craft.Loadout; var d = part.Definition;
        ref readonly var s = ref loadout.Status[part.Index]; string id = part.Id;
        void Fact(string label, string value, Vector4? color = null) => _facts.Add((label, value, color));
        if (d.HasEngine)
            Fact("Thrust",
                $"{craft.Engines.Where(e => e.Part.Id == id).Sum(e => e.ThrustNewtons) / 1000:N0} of {CraftAssembly.Performance(d, t.PressureAtm).Thrust / 1000:N0} kN");
        if (d.FuelKg > 0)
        {
            double left = loadout.State.Tanks.FirstOrDefault(f => f.InstanceId == id).MassKg;
            Fact("Propellant", $"{left:N0} of {d.FuelKg:N0} kg", left < .1 * d.FuelKg ? Theme.Warning : null);
        }
        if (d.MonopropellantKg > 0) Fact("Monopropellant", $"{s.MonopropellantKg:N0} of {d.MonopropellantKg:N0} kg");
        if (d.ChargeJoules > 0) Fact("Charge", $"{s.ChargeJoules / 3600:N0} of {d.ChargeJoules / 3600:N0} Wh");
        if (d.Ablator is { } shield) Fact("Coating", $"{s.AblatorKg:N0} of {shield.MassKg:N0} kg");
        if (d.Command is { Crew: > 0 } seats) Fact("Seats", seats.Crew.ToString());
        if (d.Docking is { } door)
        {
            Fact("Fits other ports of", $"Size {d.Top}");
            if (loadout.Assembly.JointAt(id) is { } joint) Fact("Docked to", loadout.Assembly.Sections[loadout.Assembly.SectionAt(loadout[joint.HostPortId == id ? joint.GuestPortId : joint.HostPortId].Index)].Name ?? craft.VesselName);
            else if (loadout.Assembly.HeldAt(id) is { } built) Fact("Built onto", loadout[built.HostPortId == id ? built.GuestPortId : built.HostPortId].Definition.Name);
            else Fact("Arrive below", $"{door.CaptureSpeed:0.0} m/s");
        }
        if (d.Solar is { } solar) Fact("Full sun gives", Watts(solar.Watts));
        if (d.Antenna is { } dish) Fact("Reach", Format.Distance(dish.RangeMeters));
        if (d.Parachute is { } canopy && session.Parachutes is { } chutes)
        {
            Fact("Opens fully at", $"{canopy.FullAltitude:N0} m");
            if (double.IsFinite(chutes.SafeSpeed)) Fact("Safe below", $"{chutes.SafeSpeed:N0} m/s", ChuteText(chutes).Color);
        }
        double hot = PartRules.MaxTemperature(d);
        if (s.TemperatureK > 330)
            Fact("Temperature", $"{s.TemperatureK:N0} of {hot:N0} K", s.TemperatureK > .85 * hot ? Theme.Danger : s.TemperatureK > .6 * hot
                ? Theme.Warning : null);
        if (!s.Broken) OfferActions(session, part, s);
    }

    /// <summary>The buttons. The drawer shows the first one beside the part's name.</summary>
    private void OfferActions(FlightSession session, InstalledPart part, in PartStatus s)
    {
        var d = part.Definition; string id = part.Id; bool answers = session.Telemetry.HasControl;
        void Offer(string label, Action act, bool ready = true, string? tip = null, bool primary = false) =>
            _actions.Add(new(label, act, ready && answers, answers ? tip : "The craft does not answer.", primary));
        if (d.Parachute is not null) OfferParachute(session, part, s, Offer);
        if (d.Kind == PartKind.Engine) { bool off = s.Cutback >= 1; Offer(off ? "Start" : "Shut down", () => session.SetThrustLimit(id, off ? 1 : 0)); }
        if (d.Solar is { Deployable: true }) Offer(s.Phase == PartPhase.Deployed ? "Fold" : "Open", () => session.TogglePanel(id));
        if (d.Science is not null)
            Offer("Take a reading", () => session.CollectScience(id), s.Phase != PartPhase.Spent, s.Phase == PartPhase.Spent ? "It only works once."
                : null, true);
        if (d.Fairing is not null && s.Phase == PartPhase.Stowed) Offer("Jettison", () => session.Deploy(id), tip: "Drops the shell. It cannot be put back.");
        if (d.Leg is not null || d.Kind == PartKind.LandingGear) Offer(session.Active.GearDeployed ? "Raise all" : "Lower all", session.ToggleGear);
        if (d.Light is not null) Offer(session.Controls.Lights ? "Lights off" : "Lights on", session.ToggleLights);
        if (d.Docking is not null)
        {
            if (session.Active.Loadout.Assembly.HeldAt(id) is not null) Offer("Let go", () => session.Undock(id), tip: "Undocks here", primary: true);
            else if (session.TargetCraft is { } other) Offer("Dock with this", () => session.DockingPort = id, session.Telemetry.Docking?.PortId != id, session.Telemetry.Docking?.PortId == id ? "This is the one in use." : $"Flies up to {other.VesselName} with this port in front");
        }
        if (d.Rcs is not null) Offer(session.Controls.Rcs ? "Thrusters off" : "Thrusters on", session.ToggleThrusters);
    }

    private static void OfferParachute(FlightSession session, InstalledPart part, in PartStatus s, Action<string, Action, bool, string?, bool> offer)
    {
        string id = part.Id; var state = session.Telemetry.Chutes;
        if (s.Phase == PartPhase.Stowed)
            offer("Open", () => session.Deploy(id), true, state == ChuteSafety.Unsafe ? "Too fast. It would tear off." : state == ChuteSafety.Waiting
            ? "It opens once the air is thick enough." : null, state == ChuteSafety.Safe && session.Telemetry.VerticalSpeed < 0);
        else if (s.Phase == PartPhase.Armed) offer("Disarm", () => session.CutParachute(id), true, "Keeps it packed for later.", false);
        else if (s.Phase is PartPhase.Reefed or PartPhase.Deployed)
            offer("Cut loose", () => session.CutParachute(id), true, "Lets go of the canopy for good.", false);
    }

    /// <summary>Whether a part belongs in the short list: it can be told something, or is worth a look.</summary>
    private static bool Operable(PartDefinition d) =>
        d.Parachute is not null || d.HasEngine || d.Solar is { Deployable: true } || d.Science is not null || d.Fairing is not null
        || d.Leg is not null || d.Kind is PartKind.LandingGear or PartKind.Command || d.Light is not null || d.Antenna is not null || d.Rcs is not null || d.Docking is not null;
}
