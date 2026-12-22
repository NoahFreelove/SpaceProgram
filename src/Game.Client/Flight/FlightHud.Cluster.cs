using System;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

internal sealed partial class FlightHud
{
    private static readonly SasMode[] LeftModes = [SasMode.Target, SasMode.RadialOut, SasMode.Normal, SasMode.Prograde, SasMode.Hold], RightModes = [SasMode.AntiTarget, SasMode.RadialIn, SasMode.AntiNormal, SasMode.Retrograde, SasMode.Maneuver];
    private static float Rad(float degrees) => degrees * MathF.PI / 180;

    /// <summary>Attitude ball with speed on its left and altitude on its right. Returns the top edge.</summary>
    private float DrawCluster(FlightSession session, FlightTelemetry t, TargetReadout? target, bool map)
    {
        float radius = map ? 60 : 88, shell = radius + 58; Vector2 center = new(_screen.X / 2, _screen.Y - radius - 28), wing = new(204, 172); float reach = shell - 8, bottom = _screen.Y - Margin;
        var back = Canvas.Background;
        back.Disc(center, shell, Theme.Color(new Vector4(.03f, .047f, .078f, .86f))); back.Ring(center, shell, Theme.Color(Theme.Line), 1);
        if (!map) { DrawSpeed(session, t, target, new(center.X - reach - wing.X, bottom - wing.Y), wing); DrawAltitude(session, t, new(center.X + reach, bottom - wing.Y), wing); }

        var min = center - new Vector2(shell); var canvas = Kit.BeginArea("ball", min, new(shell * 2, Math.Min(shell * 2, _screen.Y - min.Y)));
        DrawBall(canvas, session, t, target, center, radius); DrawDials(canvas, t, center, radius + 13); DrawModes(canvas, session, t, target, center, radius + 39);
        Kit.EndPanel(); return min.Y;
    }

    private void DrawBall(Canvas canvas, FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 center, float radius)
    {
        var frame = NavballFrame.From(t.Orientation, t.East, t.North, t.Up); canvas.Disc(center, radius + 5, Theme.Color(new Vector4(.012f, .018f, .03f, 1))); services.Ui.Navball.Draw(canvas, frame, center, radius);
        canvas.Ring(center, radius + 2.5f, Theme.Color(new Vector4(.33f, .4f, .48f, 1)), 3); canvas.Ring(center, radius + 4.5f, Theme.Color(new Vector4(.1f, .13f, .17f, 1)), 1.5f);

        void Mark(Icon icon, Vec3d direction, float size = 11, bool guide = false)
        {
            if (direction.LengthSquared < 1e-6) return;
            var (offset, depth) = frame.Project(direction); var color = Icons.ColorOf(icon); float opacity = Math.Clamp(depth * 6 + .15f, 0, 1);
            if (depth > 0) { var at = center + offset * radius; Icons.Draw(canvas, icon, at, size + .4f, Theme.Color(new Vector4(0, 0, 0, .55f * opacity)), 3.6f); Icons.Draw(canvas, icon, at, size, Theme.Color(color, opacity), 1.7f); }
            else if (guide && offset.LengthSquared() > 1e-4f)
            {
                // On the far side: a pointer on the rim says which way to turn.
                var d = Vector2.Normalize(offset); var side = new Vector2(-d.Y, d.X); var tip = center + d * (radius - 3); canvas.Triangle(tip, tip - d * 11 + side * 7, tip - d * 11 - side * 7, Theme.Color(color));
            }
        }
        bool moving = t.Mode != VesselMode.Landed; Vec3d velocity = session.Controls.Frame switch { SpeedFrame.Surface => t.SurfaceVelocity, SpeedFrame.Target when target is not null => target.RelativeVelocity, _ => t.Velocity };
        if (moving && session.Controls.Frame != SpeedFrame.Surface)
        {
            Vec3d normal = Vec3d.Cross(t.Position, t.Velocity); Mark(Icon.Normal, normal, 9); Mark(Icon.AntiNormal, -normal, 9); Vec3d radial = normal.LengthSquared > 1 ? Vec3d.Cross(t.Velocity, normal) : t.Up; Mark(Icon.RadialOut, radial, 9); Mark(Icon.RadialIn, -radial, 9);
        }
        if (target is not null) { Mark(Icon.Target, target.Offset, 11, true); Mark(Icon.AntiTarget, -target.Offset, 10); }
        if (moving && velocity.Length > .2) { Mark(Icon.Retrograde, -velocity); Mark(Icon.Prograde, velocity); }
        if (session.Maneuver is { } m) Mark(Icon.Maneuver, m.Remaining, 13, true);

        // Fixed craft symbol: wings and nose. Line it up with a mark to point there.
        void Symbol(uint color, float weight)
        {
            canvas.Line(center - new Vector2(34, 0), center - new Vector2(14, 0), color, weight); canvas.Line(center + new Vector2(14, 0), center + new Vector2(34, 0), color, weight);
            canvas.Path([center + new Vector2(-14, 0), center + new Vector2(0, 9), center + new Vector2(14, 0)], color, weight); canvas.Disc(center, weight * .8f, color);
        }
        Symbol(Theme.Color(new Vector4(0, 0, 0, .6f)), 4.6f); Symbol(Theme.Color(Theme.Accent), 2.4f);
        // Level index: the small pointer reads bank against the rim and meets the notch with wings level.
        canvas.Triangle(center + new Vector2(0, -radius + 1), center + new Vector2(-4.5f, -radius - 6), center + new Vector2(4.5f, -radius - 6), Theme.Color(Theme.Text));
        if (Math.Abs(t.PitchDegrees) < 80)
        {
            float a = Rad((float)frame.RollDegrees - 90); var d = new Vector2(MathF.Cos(a), MathF.Sin(a)); var side = new Vector2(-d.Y, d.X); var tip = center + d * (radius - 1); canvas.Triangle(tip, tip - d * 8 + side * 4.5f, tip - d * 8 - side * 4.5f, Theme.Color(Theme.Accent));
        }

        var plate = new Vector2(27, 9); var top = center - new Vector2(0, radius + 26); canvas.Fill(top - plate, top + plate, Theme.Color(new Vector4(.012f, .018f, .03f, .95f)), 3); canvas.Outline(top - plate, top + plate, Theme.Color(Theme.Line), 3);
        canvas.Text(Fonts.Strong, top, $"{Math.Round(t.HeadingDegrees) % 360:000}°", Theme.Color(Theme.Text), new(.5f, .5f));
    }

    private void DrawDials(Canvas canvas, FlightTelemetry t, Vector2 center, float radius)
    {
        const float from = 134, to = 226; Kit.Gauge(canvas, center, radius, Rad(from), Rad(to), t.Throttle, t.ThrustNewtons > 0 || t.Throttle == 0 ? Theme.Accent : Theme.Faint, 7, 4);
        double g = t.GForce; var color = g > 8 ? Theme.Danger : g > 4.5 ? Theme.Warning : Theme.Good; Kit.Gauge(canvas, center, radius, Rad(180 - from), Rad(180 - to), g / 10, color, 7, 4);
        Vector2 At(float degrees, float r) => center + new Vector2(MathF.Cos(Rad(degrees)), MathF.Sin(Rad(degrees))) * r;
        canvas.Text(Fonts.Strong, At(125, radius + 5), $"{t.Throttle * 100:0}%", Theme.Color(Theme.Text), new(.5f, .5f)); canvas.Text(Fonts.Strong, At(55, radius + 5), $"{g:0.0}g", Theme.Color(g > 4.5 ? color : Theme.Text), new(.5f, .5f));
    }

    private void DrawModes(Canvas canvas, FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 center, float radius)
    {
        void Button(SasMode mode, float degrees)
        {
            var at = Canvas.Snap(center + new Vector2(MathF.Cos(Rad(degrees)), MathF.Sin(Rad(degrees))) * radius); bool usable = mode switch
            { SasMode.Maneuver => session.Plan.Next is not null, SasMode.Target or SasMode.AntiTarget => target is not null, SasMode.Hold => true, _ => t.Mode != VesselMode.Landed };
            bool on = session.Controls.Sas == mode; const float r = 13.5f;
            if (Kit.Hit("sas" + (int)mode, at - new Vector2(r), new(r * 2), out bool hovered, out float glow) && usable) session.Controls.Sas = on ? SasMode.Off : mode;
            if (hovered) Kit.Tooltip(Describe(mode, usable), Title(mode));
            var color = Icons.ColorOf(Icons.Of(mode)); canvas.Disc(at, r, Theme.Color(on ? Theme.Mix(new(.06f, .085f, .13f, 1), color, .3f) : new Vector4(.075f, .11f, .16f, 1))); canvas.Ring(at, r, Theme.Color(on ? color : Theme.Mix(Theme.Line, color, usable ? glow : 0)), on ? 1.6f : 1);
            Icons.Draw(canvas, Icons.Of(mode), at, 8, Theme.Color(color, usable ? on ? 1 : .62f + glow * .38f : .2f), 1.4f);
        }
        for (int i = 0; i < 5; i++) { float step = MathF.Max(15.5f, 28 / radius * 180 / MathF.PI); Button(LeftModes[i], 180 + (2 - i) * step); Button(RightModes[i], (i - 2) * step); }
    }

    private static string Title(SasMode mode) => mode switch { SasMode.Hold => "Hold attitude", SasMode.AntiNormal => "Anti-normal", SasMode.RadialOut => "Radial out", SasMode.RadialIn => "Radial in", SasMode.Maneuver => "Follow burn", SasMode.AntiTarget => "Away from target", _ => mode.ToString() };
    private static string Describe(SasMode mode, bool usable) => mode switch
    {
        SasMode.Hold => "Stops rotation and keeps the nose where it is.", SasMode.Prograde => "Points along your motion. Burning here raises the far side of the orbit.",
        SasMode.Retrograde => "Points against your motion. Burning here lowers the far side of the orbit.", SasMode.Normal or SasMode.AntiNormal => "Points out of the orbital plane, to tilt it.",
        SasMode.RadialOut or SasMode.RadialIn => "Points away from or towards the body, to rotate the orbit in its plane.",
        SasMode.Maneuver => usable ? "Points along the planned burn and cuts the engine when it is done." : "Plan a burn on the map first.", _ => usable ? "Points at the selected target." : "Choose a target on the map first.",
    };

    // ---- wings ----------------------------------------------------------

    private void DrawSpeed(FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginPanel("speed", min, size); float x = min.X + 14, width = size.X - 34; var c = session.Controls;
        string name = c.Frame switch { SpeedFrame.Surface => "Surface speed", SpeedFrame.Orbit => "Orbital speed", _ => "Closing speed" };
        if (Kit.Hit("frame", min + new Vector2(6, 4), new(size.X - 30, 58), out _, out float glow, "Click to change what speed is measured against")) CycleFrame(session);
        float end = canvas.Label(new(x, min.Y + 13), name, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow))); Icons.Draw(canvas, Icon.ArrowDown, new(end + 10, min.Y + 17), 4, Theme.Color(Theme.Mix(Theme.Faint, Theme.Accent, glow)), 1.4f);
        double speed = c.Frame switch { SpeedFrame.Surface => t.SurfaceSpeed, SpeedFrame.Target when target is not null => target.RelativeVelocity.Length, _ => t.OrbitalSpeed };
        end = canvas.Text(Fonts.Big, new(x, min.Y + 33), Format.Speed(speed), Theme.Color(Theme.Text)); canvas.Text(Fonts.Small, new(end + 6, min.Y + 33 + Fonts.Big.CapHeight), "m/s", Theme.Color(Theme.Dim), new(0, 1));
        canvas.Rule(new(x, min.Y + 67), width, Theme.Color(Theme.Line)); float y = min.Y + 73;
        y = Kit.Row(canvas, new(x, y), width, "Thrust / weight", t.MaxThrustNewtons > 0 ? $"{t.ThrustToWeight:0.00}" : "—", t.MaxThrustNewtons > 0 && t.ThrustToWeight < 1 && t.Mode == VesselMode.Landed ? Theme.Warning : null);
        double stage = 0, total = 0; foreach (var s in session.Stages) { if (stage == 0) stage = s.DeltaV; total += s.DeltaV; }
        y = Kit.Row(canvas, new(x, y), width, "Stage Δv", Format.DeltaV(stage)); Kit.Row(canvas, new(x, y), width, "Total Δv", Format.DeltaV(total));
        float cell = (width - 6) / 2; y = min.Y + size.Y - 31;
        if (Lamp(canvas, "sas", new(x, y), new(cell, 20), "SAS", c.Sas != SasMode.Off, $"Stability assist ({services.Keys.NameOf(GameAction.ToggleSas)})")) c.Sas = c.Sas == SasMode.Off ? SasMode.Hold : SasMode.Off;
        if (Lamp(canvas, "rcs", new(x + cell + 6, y), new(cell, 20), "RCS", c.Rcs, $"Thrusters ({services.Keys.NameOf(GameAction.ToggleRcs)})")) c.Rcs = !c.Rcs;
        Kit.EndPanel();
    }

    internal static void CycleFrame(FlightSession session) => session.Controls.Frame = session.Controls.Frame switch { SpeedFrame.Surface => SpeedFrame.Orbit, SpeedFrame.Orbit when session.TargetInfo is not null => SpeedFrame.Target, _ => SpeedFrame.Surface };

    private void DrawAltitude(FlightSession session, FlightTelemetry t, Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginPanel("altitude", min, size); float x = min.X + 22, width = size.X - 36; double altitude = _radar ? t.AltitudeTerrain : t.AltitudeDatum;
        if (Kit.Hit("datum", min + new Vector2(18, 4), new(size.X - 30, 58), out _, out float glow, _radar ? "Height above the ground below. Click for sea level." : "Height above sea level. Click for radar height.")) _radar = !_radar;
        float end = canvas.Label(new(x, min.Y + 13), _radar ? "Altitude · radar" : "Altitude · sea level", Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow))); Icons.Draw(canvas, Icon.ArrowDown, new(end + 10, min.Y + 17), 4, Theme.Color(Theme.Mix(Theme.Faint, Theme.Accent, glow)), 1.4f);
        var (number, unit) = Format.Split(Math.Abs(altitude) < 99999.5 ? Math.Round(altitude) : altitude); if (Math.Abs(altitude) < 100) number = Format.Fixed(altitude, 1);
        end = canvas.Text(Fonts.Big, new(x, min.Y + 33), number, Theme.Color(Theme.Text)); canvas.Text(Fonts.Small, new(end + 6, min.Y + 33 + Fonts.Big.CapHeight), unit, Theme.Color(Theme.Dim), new(0, 1));
        canvas.Rule(new(x, min.Y + 67), width, Theme.Color(Theme.Line)); float y = min.Y + 73; bool falling = t.VerticalSpeed < -8 && t.AltitudeTerrain < 1500;
        y = Kit.Row(canvas, new(x, y), width, "Vertical speed", Format.SignedSpeed(t.VerticalSpeed) + " m/s", falling ? Theme.Warning : null);
        // Pressure falls off exponentially, so the bar is logarithmic: full at sea level, empty at a millionth.
        double air = t.PressureAtm > 1e-6 ? 1 + Math.Log10(Math.Min(1, t.PressureAtm)) / 6 : 0; canvas.Text(Fonts.Small, new(x, y + 8), "Atmosphere", Theme.Color(Theme.Dim), new(0, .5f));
        if (air > 0) Kit.SegmentedBar(canvas, new(x + width - 84, y + 5), new(84, 6), air, new(.46f, .72f, .9f, 1), 6); else canvas.Text(Fonts.Strong, new(x + width, y + 8), "Vacuum", Theme.Color(Theme.Dim), new(1, .5f));
        y += 20; double heat = HeatFraction(t); canvas.Text(Fonts.Small, new(x, y + 8), "Heating", Theme.Color(Theme.Dim), new(0, .5f)); Kit.SegmentedBar(canvas, new(x + width - 84, y + 5), new(84, 6), heat, heat > .85 ? Theme.Danger : heat > .55 ? Theme.Warning : new(.9f, .6f, .35f, 1), 6);
        float cell = (width - 12) / 3; y = min.Y + size.Y - 31; bool gear = session.Active.Loadout.HasLandingGear;
        if (Lamp(canvas, "gear", new(x, y), new(cell, 20), "Gear", gear && session.Active.GearDeployed, gear ? $"Landing gear ({services.Keys.NameOf(GameAction.ToggleGear)})" : "No landing gear fitted")) session.ToggleGear();
        if (Lamp(canvas, "light", new(x + cell + 6, y), new(cell, 20), "Light", session.Controls.Lights, $"Lights ({services.Keys.NameOf(GameAction.ToggleLights)})")) session.Controls.Lights = !session.Controls.Lights;
        if (Lamp(canvas, "brake", new(x + 2 * (cell + 6), y), new(cell, 20), "Brake", Brakes, $"Brakes ({services.Keys.NameOf(GameAction.ToggleBrakes)})")) Brakes = !Brakes;
        Kit.EndPanel();
    }
    /// <summary>Held here until the flight model has brakes to apply.</summary>
    internal bool Brakes { get; set; }

    private static bool Lamp(Canvas canvas, string id, Vector2 min, Vector2 size, string label, bool on, string tip)
    { bool clicked = Kit.Hit(id, min, size, out _, out float glow, tip); Kit.Lamp(canvas, min, size, label, on ? LampState.On : LampState.Off, glow); return clicked; }
}
