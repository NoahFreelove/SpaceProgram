using System;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// The attitude ball, the dials around it and the ring of autopilot modes.
internal sealed partial class FlightHud
{
    private static readonly SasMode[]
        LeftModes = [SasMode.Target, SasMode.RadialOut, SasMode.Normal, SasMode.Prograde, SasMode.Hold],
        RightModes = [SasMode.AntiTarget, SasMode.RadialIn, SasMode.AntiNormal, SasMode.Retrograde, SasMode.Maneuver];
    private static readonly Vector4 Well = new(.012f, .018f, .03f, 1);
    private static float Rad(float degrees) => degrees * MathF.PI / 180;
    private static Vector2 Polar(float degrees) => new(MathF.Cos(Rad(degrees)), MathF.Sin(Rad(degrees)));

    /// <summary>Attitude ball with speed on its left and altitude on its right. Returns its top edge and how far
    /// right warnings above it may reach, and the landing panel if there is one.</summary>
    private (float Top, float Limit, (Vector2 Min, Vector2 Max)? Landing) DrawCluster(FlightSession session, FlightTelemetry t, TargetReadout? target, bool map)
    {
        float radius = map ? 60 : 88, shell = radius + 58, bottom = _screen.Y - Margin, reach = shell - 8, limit = float.PositiveInfinity; (Vector2, Vector2)? landing = null;
        Vector2 center = new(_screen.X / 2, _screen.Y - radius - 28);
        if (!map)
        {
            var right = new Vector2(center.X + reach, bottom); DrawSpeed(session, t, target, new(center.X - reach - WingWidth, bottom)); DrawAltitude(session, t, right);
            _cued = false; float over = Panels.Shown(Instrument.Altitude) > 0 ? _wingTop : bottom - 32;
            if (DrawLanding(session, t, new(right.X, over - 8), WingWidth) is { } top) { limit = right.X - 8; landing = (new(right.X, top), new(right.X + WingWidth, over - 8)); }
        }
        float shown = Panels.Shown(Instrument.Ball); if (shown < 1) Mark(Instrument.Ball, new(center.X - 12, bottom - 24), Icon.Prograde, 1 - shown); if (shown <= 0) return (bottom - 24, limit, landing);
        var min = center - new Vector2(shell); var size = new Vector2(shell * 2, Math.Min(shell * 2, _screen.Y - min.Y)); Panels.At(Instrument.Ball, min, size); Kit.Faded = shown; var canvas = Kit.BeginArea("ball", min, size);
        // Quiet until the pointer comes near: then the ring of modes is all there.
        bool near = services.Settings.Instruments == HowMuch.Full || Panels.Everything || Panels.Hands || Vector2.Distance(ImGuiNET.ImGui.GetIO().MousePos, center) < shell + 6; _ring += ((near ? 1 : 0) - _ring) * (1 - MathF.Exp(-_seconds * 12));
        var back = Canvas.Background; back.Disc(center, radius + 24, Theme.Color(new Vector4(.03f, .047f, .078f, .55f))); if (_ring > .02f) back.Disc(center, shell, Theme.Color(new Vector4(.03f, .047f, .078f, .7f * _ring)));
        // Advice is for the hand on the stick, and that is not there while a program flies.
        var guide = services.Settings.GuideMarks && session.Computer.Pilot is null ? session.Guide : null;
        DrawBall(canvas, session, t, target, center, radius, guide); DrawDials(canvas, t, center, radius + 13, guide);
        DrawModes(canvas, session, t, target, center, radius + 39);
        Shut(Instrument.Ball, false); return (min.Y, limit, landing);
    }
    private float _ring; private bool _cued;

    private void DrawBall(Canvas canvas, FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 center, float radius, GuideCue? guide)
    {
        var frame = NavballFrame.From(t.Orientation, t.East, t.North, t.Up);
        canvas.Disc(center, radius + 5, Theme.Color(Well)); services.Ui?.Navball.Draw(canvas, frame, center, radius);
        canvas.Ring(center, radius + 2.5f, Theme.Color(new Vector4(.33f, .4f, .48f, 1)), 3);
        canvas.Ring(center, radius + 4.5f, Theme.Color(new Vector4(.1f, .13f, .17f, 1)), 1.5f);
        DrawBallMarks(canvas, frame, session, t, target, center, radius, guide);
        // Fixed craft symbol: wings and nose. Line it up with a mark to point there.
        CraftSymbol(canvas, center, Theme.Color(new Vector4(0, 0, 0, .6f)), 4.6f); CraftSymbol(canvas, center, Theme.Color(Theme.Accent), 2.4f);
        // Level index: the small pointer reads bank against the rim and meets the notch with wings level.
        canvas.Triangle(center + new Vector2(0, -radius + 1), center + new Vector2(-4.5f, -radius - 6), center + new Vector2(4.5f, -radius - 6),
            Theme.Color(Theme.Text));
        if (Math.Abs(t.PitchDegrees) < 80)
        {
            var d = Polar((float)frame.RollDegrees - 90); var side = new Vector2(-d.Y, d.X) * 4.5f; var tip = center + d * (radius - 1);
            canvas.Triangle(tip, tip - d * 8 + side, tip - d * 8 - side, Theme.Color(Theme.Accent));
        }
        var plate = new Vector2(27, 9); var top = center - new Vector2(0, radius + 26);
        canvas.Fill(top - plate, top + plate, Theme.Color(Well, .95f), 3); canvas.Outline(top - plate, top + plate, Theme.Color(Theme.Line), 3);
        canvas.Text(Fonts.Strong, top, $"{Math.Round(t.HeadingDegrees) % 360:000}°", Theme.Color(Theme.Text), new(.5f, .5f));
        // The landing panel says it already, and counts down to it.
        if (guide is null || _cued && guide.Step is GuideStep.Fall or GuideStep.Brake or GuideStep.Ease or GuideStep.Settle) return;
        // What to do now, over the heading and in the colour of its marks.
        var line = top - new Vector2(0, 19);
        float half = Fonts.Strong.Width(guide.Text) / 2; var pill = new Vector2(half + 18, 10); canvas.Fill(line - pill, line + pill, Theme.Color(Well, .62f), 10); Icons.Draw(canvas, Icon.Guide, line - new Vector2(half + 4, 0), 5, Theme.Color(Theme.Guide));
        canvas.Text(Fonts.Strong, line + new Vector2(8, 0), guide.Text, Theme.Color(Theme.Guide), new(.5f, .5f));
    }

    private static void CraftSymbol(Canvas canvas, Vector2 center, uint color, float weight)
    {
        canvas.Line(center - new Vector2(34, 0), center - new Vector2(14, 0), color, weight);
        canvas.Line(center + new Vector2(14, 0), center + new Vector2(34, 0), color, weight);
        canvas.Path([center + new Vector2(-14, 0), center + new Vector2(0, 9), center + new Vector2(14, 0)], color, weight);
        canvas.Disc(center, weight * .8f, color);
    }

    private static void DrawBallMarks(Canvas canvas, NavballFrame frame, FlightSession session, FlightTelemetry t, TargetReadout? target,
        Vector2 center, float radius, GuideCue? cue)
    {
        void Mark(Icon icon, Vec3d direction, float size = 11, bool guide = false)
        {
            if (direction.LengthSquared < 1e-6) return;
            var (offset, depth) = frame.Project(direction); var color = Icons.ColorOf(icon); float opacity = Math.Clamp(depth * 6 + .15f, 0, 1);
            if (depth > 0)
            {
                var at = center + offset * radius; Icons.Draw(canvas, icon, at, size + .4f, Theme.Color(new Vector4(0, 0, 0, .55f * opacity)), 3.6f);
                Icons.Draw(canvas, icon, at, size, Theme.Color(color, opacity), 1.7f);
            }
            else if (guide && offset.LengthSquared() > 1e-4f)
            {
                // On the far side: a pointer on the rim says which way to turn.
                var d = Vector2.Normalize(offset); var side = new Vector2(-d.Y, d.X) * 7; var tip = center + d * (radius - 3);
                canvas.Triangle(tip, tip - d * 11 + side, tip - d * 11 - side, Theme.Color(color));
            }
        }
        var speed = session.Controls.Frame; bool moving = t.Mode != VesselMode.Landed;
        Vec3d velocity = speed switch
        {
            SpeedFrame.Surface => t.SurfaceVelocity, SpeedFrame.Target when target is not null => target.RelativeVelocity, _ => t.Velocity,
        };
        if (moving && speed != SpeedFrame.Surface)
        {
            Vec3d normal = Vec3d.Cross(t.Position, t.Velocity), radial = normal.LengthSquared > 1 ? Vec3d.Cross(t.Velocity, normal) : t.Up;
            Mark(Icon.Normal, normal, 9); Mark(Icon.AntiNormal, -normal, 9); Mark(Icon.RadialOut, radial, 9); Mark(Icon.RadialIn, -radial, 9);
        }
        if (target is not null) { Mark(Icon.Target, target.Offset, 11, true); Mark(Icon.AntiTarget, -target.Offset, 10); }
        if (moving && velocity.Length > .2) { Mark(Icon.Retrograde, -velocity); Mark(Icon.Prograde, velocity); }
        if (session.Maneuver is { } m) Mark(Icon.Maneuver, m.Remaining, 13, true);
        if (cue is not null) Mark(Icon.Guide, cue.Direction, 15, true);
    }

    private static void DrawDials(Canvas canvas, FlightTelemetry t, Vector2 center, float radius, GuideCue? guide)
    {
        const float from = 134, to = 226; double g = t.GForce; var color = g > 8 ? Theme.Danger : g > 4.5 ? Theme.Warning : Theme.Good;
        Kit.Gauge(canvas, center, radius, Rad(from), Rad(to), t.Throttle, t.ThrustNewtons > 0 || t.Throttle == 0 ? Theme.Accent : Theme.Faint, 7, 4);
        if (guide is not null)
        {
            // Where the throttle belongs, pointing in from outside the gauge.
            var d = Polar(from + (to - from) * (float)guide.Throttle); var side = new Vector2(-d.Y, d.X) * 5; var tip = center + d * (radius + 3);
            canvas.Triangle(tip, tip + d * 10 + side, tip + d * 10 - side, Theme.Color(Theme.Guide));
        }
        Kit.Gauge(canvas, center, radius, Rad(180 - from), Rad(180 - to), g / 10, color, 7, 4);
        canvas.TextOver(Fonts.Strong, center + Polar(120) * (radius + 6), $"{t.Throttle * 100:0}%", Theme.Color(Theme.Text), new(.5f, .5f));
        canvas.TextOver(Fonts.Strong, center + Polar(60) * (radius + 6), $"{g:0.0}g", Theme.Color(g > 4.5 ? color : Theme.Text), new(.5f, .5f));
    }

    private void DrawModes(Canvas canvas, FlightSession session, FlightTelemetry t, TargetReadout? target, Vector2 center, float radius)
    {
        float step = MathF.Max(15.5f, 28 / radius * 180 / MathF.PI);
        for (int i = 0; i < 5; i++)
        {
            DrawMode(canvas, session, t, target is not null, LeftModes[i], center + Polar(180 + (2 - i) * step) * radius);
            DrawMode(canvas, session, t, target is not null, i == 0 && Close(t) is not null ? SasMode.Dock : RightModes[i], center + Polar((i - 2) * step) * radius);
        }
    }

    private void DrawMode(Canvas canvas, FlightSession session, FlightTelemetry t, bool target, SasMode mode, Vector2 at)
    {
        at = Canvas.Snap(at); var held = session.Controls.Sas; bool on = held == mode || held == SasMode.Course && mode == SasMode.Hold, usable = CanHold(session, t, target, mode);
        const float r = 13.5f; if (!usable && _ring < .02f) return;
        if (Kit.Hit("sas" + (int)mode, at - new Vector2(r), new(r * 2), out bool hovered, out float glow) && usable)
            session.Controls.Sas = held == mode ? SasMode.Off : mode;
        if (hovered) Kit.Tooltip(Describe(mode, usable), Title(mode));
        var color = Icons.ColorOf(Icons.Of(mode));
        canvas.Disc(at, r, Theme.Color(on ? Theme.Mix(new(.06f, .085f, .13f, 1), color, .3f) : new Vector4(.05f, .075f, .115f, .5f + .5f * _ring)));
        if (on || _ring > .02f) canvas.Ring(at, r, Theme.Color(on ? color : Theme.Mix(Theme.Line, color, usable ? glow : 0), on ? 1 : _ring), on ? 1.6f : 1);
        Icons.Draw(canvas, Icons.Of(mode), at, 8, Theme.Color(color, usable ? on ? 1 : .62f + glow * .38f : .2f * _ring), 1.4f);
    }

    private static bool CanHold(FlightSession session, FlightTelemetry t, bool target, SasMode mode) => t.HasControl && mode switch
    {
        SasMode.Maneuver => session.Plan.Next is not null, SasMode.Target or SasMode.AntiTarget => target, SasMode.Dock => t.Docking is not null, SasMode.Hold => true,
        _ => t.Mode != VesselMode.Landed,
    };
    internal static bool CanHold(FlightSession session, SasMode mode) => CanHold(session, session.Telemetry, session.TargetInfo is not null, mode);
    internal static string WhyNot(FlightSession session, SasMode mode) => !session.Telemetry.HasControl ? "The craft does not answer."
        : mode is SasMode.Maneuver or SasMode.Target or SasMode.AntiTarget ? Describe(mode, false) : "Not while it stands on the ground.";

    internal static string Title(SasMode mode) => mode switch
    {
        SasMode.Hold => "Hold attitude", SasMode.AntiNormal => "Anti-normal", SasMode.RadialOut => "Radial out", SasMode.RadialIn => "Radial in",
        SasMode.Maneuver => "Follow burn", SasMode.AntiTarget => "Away from target", SasMode.Dock => "Face the port", _ => mode.ToString(),
    };
    private static string Describe(SasMode mode, bool usable) => mode switch
    {
        SasMode.Hold => "Stops rotation and keeps the nose where it is.",
        SasMode.Prograde => "Points along your motion. Burning here raises the far side of the orbit.",
        SasMode.Retrograde => "Points against your motion. Burning here lowers the far side of the orbit.",
        SasMode.Normal or SasMode.AntiNormal => "Points out of the orbital plane, to tilt it.",
        SasMode.RadialOut or SasMode.RadialIn => "Points away from or towards the body, to rotate the orbit in its plane.",
        SasMode.Maneuver => usable ? "Points along the planned burn and cuts the engine when it is done." : "Plan a burn on the map first.",
        SasMode.Dock => "Turns the docking port towards the other one and keeps the two square.",
        _ => usable ? "Points at the selected target." : "Choose a target on the map first.",
    };
}
