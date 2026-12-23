using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Platform;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// Speed to the left of the ball, height to the right. Each ends in a row of switches for what the craft has.
internal sealed partial class FlightHud
{
    private readonly record struct Switch(string Label, LampState State, string Tip, Action Press);
    private readonly List<Switch> _switches = [];

    private void DrawSpeed(FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginPanel("speed", min, size); float x = min.X + 14, width = size.X - 34; var c = session.Controls;
        string name = c.Frame switch { SpeedFrame.Surface => "Surface speed", SpeedFrame.Target when target is not null => "Relative speed", _ => "Orbital speed" };
        double speed = c.Frame switch
        {
            SpeedFrame.Surface => t.SurfaceSpeed, SpeedFrame.Target when target is not null => target.RelativeVelocity.Length, _ => t.OrbitalSpeed,
        };
        if (Headline(canvas, "frame", new(x, min.Y), min + new Vector2(6, 4), size.X - 30, name, Format.Speed(speed), "m/s",
            "Change what speed is measured against")) CycleFrame(session);
        canvas.Rule(new(x, min.Y + 67), width, Theme.Color(Theme.Line)); float y = min.Y + 73;
        bool stuck = t.MaxThrustNewtons > 0 && t.ThrustToWeight < 1 && t.Mode == VesselMode.Landed;
        y = Kit.Row(canvas, new(x, y), width, "Thrust / weight", t.MaxThrustNewtons > 0 ? $"{t.ThrustToWeight:0.00}" : "—", stuck ? Theme.Warning : null);
        y = Kit.Row(canvas, new(x, y), width, "Stage Δv", Format.DeltaV(t.StageDeltaV));
        Kit.Row(canvas, new(x, y), width, "Total Δv", Format.DeltaV(t.TotalDeltaV));

        _switches.Clear();
        _switches.Add(new("SAS", c.Sas != SasMode.Off ? LampState.On : LampState.Off, $"Stability assist ({KeyOf(GameAction.ToggleSas)})",
            () => c.Sas = c.Sas == SasMode.Off ? SasMode.Hold : SasMode.Off));
        if (session.Active.Loadout.HasThrusters)
            _switches.Add(new("RCS", c.Rcs ? LampState.On : LampState.Off, $"Thrusters ({KeyOf(GameAction.ToggleRcs)})", session.ToggleThrusters));
        _switches.Add(new("Fine", FineControl ? LampState.On : LampState.Off, $"Fine control: a third of the stick ({KeyOf(GameAction.FineControl)})",
            () => FineControl = !FineControl));
        DrawSwitches(canvas, new(x, min.Y + size.Y - 31), width); Kit.EndPanel();
    }

    internal static void CycleFrame(FlightSession session) => session.Controls.Frame = session.Controls.Frame switch
    { SpeedFrame.Surface => SpeedFrame.Orbit, SpeedFrame.Orbit when session.TargetInfo is not null => SpeedFrame.Target, _ => SpeedFrame.Surface };

    /// <summary>Close to coming down, the ground matters and the sea does not. Holds until the pilot picks one.</summary>
    private static bool Descending(FlightSession session, FlightTelemetry t) =>
        t.Mode != VesselMode.Landed && t.VerticalSpeed < 0 && session.Landing is { SecondsToGround: < 120 };

    private void DrawAltitude(FlightSession session, FlightTelemetry t, Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginPanel("altitude", min, size); float x = min.X + 22, width = size.X - 36;
        bool radar = _radar ?? Descending(session, t), sea = session.Vessel.Parent.SeaLevelAltitude is not null;
        double altitude = radar ? t.AltitudeTerrain : t.AltitudeDatum;
        var (number, unit) = Format.Split(Math.Abs(altitude) < 99999.5 ? Math.Round(altitude) : altitude);
        if (Math.Abs(altitude) < 100) number = Format.Fixed(altitude, 1);
        string tip = radar ? $"From the lowest part to the ground below. {services.Keys.Say("Click", PadButton.South)} to switch."
            : $"Height above {(sea ? "sea level" : "the mean level")}. {services.Keys.Say("Click", PadButton.South)} for radar height.";
        if (Headline(canvas, "datum", new(x, min.Y), min + new Vector2(18, 4), size.X - 30, radar ? "Altitude · radar" : sea ? "Altitude · sea level"
            : "Altitude · mean level", number, unit, tip)) _radar = !radar;
        canvas.Rule(new(x, min.Y + 67), width, Theme.Color(Theme.Line)); float y = min.Y + 73;
        bool falling = t.VerticalSpeed < -8 && t.AltitudeTerrain < 1500 && t.Mode != VesselMode.Landed;
        y = Kit.Row(canvas, new(x, y), width, "Vertical speed", Format.SignedSpeed(t.VerticalSpeed) + " m/s", falling ? Theme.Warning : null);
        // Pressure falls off exponentially, so the bar is logarithmic: full at sea level, empty at a millionth.
        double air = t.PressureAtm > 1e-6 ? 1 + Math.Log10(Math.Min(1, t.PressureAtm)) / 6 : 0;
        canvas.Text(Fonts.Small, new(x, y + 8), "Atmosphere", Theme.Color(Theme.Dim), new(0, .5f));
        if (air > 0) Kit.SegmentedBar(canvas, new(x + width - 84, y + 5), new(84, 6), air, Propellant, 6);
        else canvas.Text(Fonts.Strong, new(x + width, y + 8), "Vacuum", Theme.Color(Theme.Dim), new(1, .5f));
        y += 20; DrawStrain(canvas, t, new(x, y), width);
        DeviceSwitches(session, t); DrawSwitches(canvas, new(x, min.Y + size.Y - 31), width); Kit.EndPanel();
    }

    /// <summary>One bar for whichever is worse: heat, or air and acceleration bending the craft.</summary>
    private static void DrawStrain(Canvas canvas, FlightTelemetry t, Vector2 at, float width)
    {
        bool bending = t.Stress > t.HeatLoad && t.Stress > .15; double load = bending ? t.Stress : t.HeatLoad;
        var color = load > .85 ? Theme.Danger : load > .55 ? Theme.Warning : Shield;
        canvas.Text(Fonts.Small, at + new Vector2(0, 8), bending ? "Strain" : "Heat", Theme.Color(Theme.Dim), new(0, .5f));
        Kit.SegmentedBar(canvas, at + new Vector2(width - 84, 5), new(84, 6), load, color, 6);
    }

    private void DeviceSwitches(FlightSession session, FlightTelemetry t)
    {
        var loadout = session.Active.Loadout; _switches.Clear(); static LampState Lit(bool on) => on ? LampState.On : LampState.Off;
        if (loadout.HasLandingGear)
            _switches.Add(new("Gear", Lit(session.Active.GearDeployed), $"Landing gear ({KeyOf(GameAction.ToggleGear)})", session.ToggleGear));
        if (loadout.HasLights) _switches.Add(new("Light", Lit(session.Controls.Lights), $"Lights ({KeyOf(GameAction.ToggleLights)})", session.ToggleLights));
        if (loadout.HasFoldingPanels)
            _switches.Add(new("Solar", Lit(PanelsOpen(session)), $"Solar panels ({KeyOf(GameAction.ToggleSolarPanels)})",
                () => session.ToggleSolarPanels()));
        if (session.Parachutes is { } chutes)
            _switches.Add(new("Chute", ChuteLamp(chutes, t), $"{ChuteText(chutes).Text}. Open with {KeyOf(GameAction.DeployParachutes)}",
                () => session.DeployParachutes()));
    }
    private static bool PanelsOpen(FlightSession session)
    {
        var c = session.Active.Loadout;
        foreach (var p in c.Parts)
            if (p.Definition.Solar is { Deployable: true } && c.Status[p.Index].Phase == Core.Vehicles.PartPhase.Deployed) return true;
        return false;
    }

    /// <summary>Caption, big figure and unit; the whole block is a button.</summary>
    private static bool Headline(Canvas canvas, string id, Vector2 at, Vector2 hit, float width, string caption, string number, string unit, string tip)
    {
        bool clicked = Kit.Hit(id, hit, new(width, 58), out _, out float glow, tip);
        float end = canvas.Label(at + new Vector2(0, 13), caption, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)));
        Icons.Draw(canvas, Icon.ArrowDown, new(end + 10, at.Y + 17), 4, Theme.Color(Theme.Mix(Theme.Faint, Theme.Accent, glow)), 1.4f);
        end = canvas.Text(Fonts.Big, at + new Vector2(0, 33), number, Theme.Color(Theme.Text));
        canvas.Text(Fonts.Small, new(end + 6, at.Y + 33 + Fonts.Big.CapHeight), unit, Theme.Color(Theme.Dim), new(0, 1));
        return clicked;
    }

    private void DrawSwitches(Canvas canvas, Vector2 at, float width)
    {
        if (_switches.Count == 0) return;
        const float gap = 5; float cell = Math.Min(80, (width - gap * (_switches.Count - 1)) / _switches.Count);
        foreach (var s in _switches.ToArray())
        {
            bool clicked = Kit.Hit(s.Label, at, new(cell, 20), out _, out float glow, s.Tip);
            Kit.Lamp(canvas, at, new(cell, 20), s.Label, s.State, glow); at.X += cell + gap;
            if (clicked) s.Press();
        }
    }
}
