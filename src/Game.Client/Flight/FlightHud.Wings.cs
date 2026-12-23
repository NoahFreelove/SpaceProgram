using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Platform;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// Speed to the left of the ball, height to the right, each over a row of switches for what the craft has. The other figures stand above that, when asked for or when they matter.
internal sealed partial class FlightHud
{
    /// <param name="Needed">This part of the flight asks for it. The others keep their places free, so that each is always where it was.</param>
    private readonly record struct Switch(string Label, LampState State, string Tip, Action Press, bool Needed = true);
    private readonly record struct Reading(string Label, string Value, Vector4? Color = null, double Bar = -1, Vector4 Fill = default);
    private readonly List<Switch> _switches = [];

    private const float WingWidth = 204, WingFoot = 92, WingRow = 20;

    /// <summary>One wing from the bottom up: switches, the large figure, and the rows above it.</summary>
    /// <param name="rows">All it has to say.</param><param name="needed">What of that is wanted now.</param>
    private void DrawWing(Instrument what, string id, Vector2 bottomLeft, float inset, ReadOnlySpan<Reading> rows, ReadOnlySpan<Reading> needed, (string Hit, string Caption, string Number, string Unit, string Tip, Action Press) head)
    {
        float shown = Panels.Shown(what); if (shown < 1) Mark(what, bottomLeft + new Vector2(what == Instrument.Speed ? WingWidth - 36 : 12, -24), what == Instrument.Speed ? Icon.Gauge : Icon.ArrowUp, 1 - shown); if (shown <= 0) return;
        bool full = Panels.Of(what) == Extent.Full; var list = full ? rows : needed; float height = Panels.Tall(what, WingFoot + (list.Length > 0 ? list.Length * WingRow + 10 : 0) + (full ? 10 : 0)); var min = bottomLeft - new Vector2(0, height); var size = new Vector2(WingWidth, height);
        var canvas = Open(what, id, min, size); float x = min.X + inset, width = WingWidth - 34, y = bottomLeft.Y - WingFoot - list.Length * WingRow;
        foreach (var r in list)
        {
            if (r.Bar < 0) Kit.Row(canvas, new(x, y), width, r.Label, r.Value, r.Color);
            else { canvas.Text(Fonts.Small, new(x, y + 8), r.Label, Theme.Color(Theme.Dim), new(0, .5f)); Kit.SegmentedBar(canvas, new(x + width - 84, y + 5), new(84, 6), r.Bar, r.Fill, 6); }
            y += WingRow;
        }
        var top = new Vector2(x, bottomLeft.Y - WingFoot); if (Headline(canvas, head.Hit, top, new(min.X + 4, top.Y + 2), WingWidth - 8, head.Caption, head.Number, head.Unit, head.Tip)) head.Press();
        DrawSwitches(canvas, new(x, bottomLeft.Y - 29), width, full); Shut(what);
    }

    private void DrawSpeed(FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 bottomLeft)
    {
        var c = session.Controls; var phase = Panels.Now.Phase; string name = c.Frame switch { SpeedFrame.Surface => "Surface speed", SpeedFrame.Target when target is not null => "Relative speed", _ => "Orbital speed" };
        double speed = c.Frame switch
        {
            SpeedFrame.Surface => t.SurfaceSpeed, SpeedFrame.Target when target is not null => target.RelativeVelocity.Length, _ => t.OrbitalSpeed,
        };
        // Too heavy for its engines: that is why it does not move.
        bool stuck = t.MaxThrustNewtons > 0 && t.ThrustToWeight < 1 && t.VerticalSpeed < 5 && phase is FlightPhase.Ascent or FlightPhase.Landing;
        Reading weight = new("Thrust / weight", t.MaxThrustNewtons > 0 ? $"{t.ThrustToWeight:0.00}" : "—", stuck ? Theme.Warning : null);

        _switches.Clear();
        _switches.Add(new("SAS", c.Sas != SasMode.Off ? LampState.On : LampState.Off, $"Stability assist ({KeyOf(GameAction.ToggleSas)})",
            () => c.Sas = c.Sas == SasMode.Off ? SasMode.Hold : SasMode.Off));
        if (session.Active.Loadout.HasThrusters)
            _switches.Add(new("RCS", c.Rcs ? LampState.On : LampState.Off, $"Thrusters ({KeyOf(GameAction.ToggleRcs)})", session.ToggleThrusters, c.Rcs || phase == FlightPhase.Docking));
        _switches.Add(new("Fine", FineControl ? LampState.On : LampState.Off, $"Fine control: a third of the stick ({KeyOf(GameAction.FineControl)})",
            () => FineControl = !FineControl, FineControl || phase is FlightPhase.Docking or FlightPhase.Landing));
        DrawWing(Instrument.Speed, "speed", bottomLeft, 14, [weight, new("Stage Δv", Format.DeltaV(t.StageDeltaV)), new("Total Δv", Format.DeltaV(t.TotalDeltaV))], stuck ? [weight] : [],
            ("frame", name, Format.Speed(speed), "m/s", "Change what speed is measured against", () => CycleFrame(session)));
    }

    internal static void CycleFrame(FlightSession session) => session.Controls.Frame = session.Controls.Frame switch
    { SpeedFrame.Surface => SpeedFrame.Orbit, SpeedFrame.Orbit when session.TargetInfo is not null => SpeedFrame.Target, _ => SpeedFrame.Surface };

    /// <summary>Close to coming down, the ground matters and the sea does not. Holds until the pilot picks one.</summary>
    private static bool Descending(FlightSession session, FlightTelemetry t) =>
        t.Mode != VesselMode.Landed && t.VerticalSpeed < 0 && session.Landing is { SecondsToGround: < 120 };

    private void DrawAltitude(FlightSession session, FlightTelemetry t, Vector2 bottomLeft)
    {
        bool radar = _radar ?? Descending(session, t), sea = session.Vessel.Parent.SeaLevelAltitude is not null; double altitude = radar ? t.AltitudeTerrain : t.AltitudeDatum; var phase = Panels.Now.Phase;
        var (number, unit) = Format.Split(Math.Abs(altitude) < 99999.5 ? Math.Round(altitude) : altitude);
        if (Math.Abs(altitude) < 100) number = Format.Fixed(altitude, 1);
        string tip = radar ? $"From the lowest part to the ground below. {services.Keys.Say("Click", PadButton.South)} to switch."
            : $"Height above {(sea ? "sea level" : "the mean level")}. {services.Keys.Say("Click", PadButton.South)} for radar height.";
        bool falling = t.VerticalSpeed < -8 && t.AltitudeTerrain < 1500 && t.Mode != VesselMode.Landed;
        Reading climb = new("Vertical speed", Format.SignedSpeed(t.VerticalSpeed) + " m/s", falling ? Theme.Warning : null), strain = Strain(t);
        // Pressure falls off exponentially, so the bar is logarithmic: full at sea level, empty at a millionth.
        double air = t.PressureAtm > 1e-6 ? 1 + Math.Log10(Math.Min(1, t.PressureAtm)) / 6 : 0; Reading sky = air > 0 ? new("Atmosphere", "", null, air, Propellant) : new("Atmosphere", "Vacuum", Theme.Dim);
        _needed.Clear(); if (phase is FlightPhase.Landing or FlightPhase.Descent) _needed.Add(climb); _strained = strain.Bar > (_strained ? .25 : .35); if (_strained) _needed.Add(strain); DeviceSwitches(session, t);
        DrawWing(Instrument.Altitude, "altitude", bottomLeft, 22, [climb, sky, strain], System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_needed),
            ("datum", radar ? "Height over ground" : sea ? "Height over the sea" : "Height", number, unit, tip, () => _radar = !radar));
    }
    private readonly List<Reading> _needed = []; private bool _strained;

    /// <summary>One bar for whichever is worse: heat, or air and acceleration bending the craft.</summary>
    private static Reading Strain(FlightTelemetry t)
    {
        bool bending = t.Stress > t.HeatLoad && t.Stress > .15; double load = bending ? t.Stress : t.HeatLoad; return new(bending ? "Strain" : "Heat", "", null, load, load > .85 ? Theme.Danger : load > .55 ? Theme.Warning : Shield);
    }

    private void DeviceSwitches(FlightSession session, FlightTelemetry t)
    {
        var loadout = session.Active.Loadout; var phase = Panels.Now.Phase; _switches.Clear(); static LampState Lit(bool on) => on ? LampState.On : LampState.Off;
        if (loadout.HasLandingGear)
            _switches.Add(new("Gear", Lit(session.Active.GearDeployed), $"Landing gear ({KeyOf(GameAction.ToggleGear)})", session.ToggleGear,
                phase == FlightPhase.Landing || phase == FlightPhase.Descent && t.AltitudeTerrain < 12000));
        if (loadout.HasLights) _switches.Add(new("Light", Lit(session.Controls.Lights), $"Lights ({KeyOf(GameAction.ToggleLights)})", session.ToggleLights, session.Controls.Lights || phase == FlightPhase.Landing && t.Sunlight <= 0));
        if (loadout.HasFoldingPanels)
            _switches.Add(new("Solar", Lit(PanelsOpen(session)), $"Solar panels ({KeyOf(GameAction.ToggleSolarPanels)})",
                () => session.ToggleSolarPanels(), phase is FlightPhase.Orbit or FlightPhase.Coast || _chargeLow));
        if (session.Parachutes is { } chutes)
            _switches.Add(new("Chute", ChuteLamp(chutes, t), $"{ChuteText(chutes).Text}. Open with {KeyOf(GameAction.DeployParachutes)}",
                () => session.DeployParachutes(), chutes.Open > 0 || t.AirDensity > 0 && phase is FlightPhase.Descent or FlightPhase.Landing));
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

    private void DrawSwitches(Canvas canvas, Vector2 at, float width, bool all)
    {
        if (_switches.Count == 0) return;
        const float gap = 5; float cell = Math.Min(80, (width - gap * (_switches.Count - 1)) / _switches.Count);
        foreach (var s in _switches.ToArray())
        {
            if (all || s.Needed)
            {
                bool clicked = Kit.Hit(s.Label, at, new(cell, 20), out _, out float glow, s.Tip); Kit.Lamp(canvas, at, new(cell, 20), s.Label, s.State, glow); if (clicked) s.Press();
            }
            at.X += cell + gap;
        }
    }
}
