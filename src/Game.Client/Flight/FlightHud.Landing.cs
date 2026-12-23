using System;
using System.Numerics;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// The way down: drift, time to the ground, slope, when to brake and whether the parachute would survive.
internal sealed partial class FlightHud
{
    private const double GentleSlope = 8, SteepSlope = 15;

    /// <summary>Sits on top of the altitude panel while the craft is on its way to the ground. Returns its top edge.</summary>
    private float? DrawLanding(FlightSession session, FlightTelemetry t, Vector2 bottomLeft, float width)
    {
        if (t.Mode == VesselMode.Landed || t.Condition == HullCondition.Destroyed || session.Landing is not { SecondsToGround: < 300 } landing) return null;
        // High up and fast, where the ground is and how it slopes is of no use to anybody yet.
        if (services.Settings.Instruments != HowMuch.Full && Panels.Now.Phase != FlightPhase.Landing && session.Vessel.Parent.Atmosphere is not null && t.AltitudeTerrain > 15000) return null;
        var chutes = t.AirDensity > 0 ? session.Parachutes : null; bool engines = t.AirDensity <= 0 || t.AltitudeTerrain < FlightAdvisor.AirBrakes;
        var burn = engines && landing.ImpactSpeed > 3 && chutes is not { Open: > 0 } ? landing.Burn : null;
        _cued = burn is not null; float height = 108 + (burn is null ? 0 : 36) + (chutes is null ? 0 : 24); var min = bottomLeft - new Vector2(0, height);
        var canvas = Kit.BeginPanel("landing", min, new(width, height), landing.Water ? "Splashdown" : "Landing");
        float x = min.X + 14, w = width - 28, y = min.Y + 30;
        DrawDrift(canvas, landing, new(x + 32, y + 34), 32);
        float right = x + 76, rw = w - 76; double drift = landing.DriftBody.Length;
        y = Kit.Row(canvas, new(right, y + 2), rw, "Drift", $"{Format.Speed(drift)} m/s", drift > 5 && landing.SecondsToGround < 30 ? Theme.Warning : null);
        y = Kit.Row(canvas, new(right, y), rw, "Ground", $"{landing.SecondsToGround:0} s", landing.SecondsToGround < 10 ? Theme.Warning : null);
        Kit.Row(canvas, new(right, y), rw, "Slope", landing.Water ? "Water" : $"{landing.SlopeDegrees:0}°", SlopeColor(landing)); y = min.Y + 104;
        if (chutes is not null) { DrawChuteLight(canvas, chutes, t, new(x, y)); y += 24; }
        if (burn is not null && services.Settings.GuideMarks && session.Guide is { Step: GuideStep.Settle } cue)
        {
            canvas.Text(Fonts.Strong, new(x, y + 8), cue.Text, Theme.Color(Theme.Guide), new(0, .5f));
            Kit.SegmentedBar(canvas, new(x, y + 20), new(w, 6), 1 - Math.Clamp(t.AltitudeTerrain / 100, 0, 1), Theme.Guide);
        }
        else if (burn is not null) DrawBrakingCue(canvas, t, burn, new(x, y), w, session.ComesDownWell);
        Kit.EndPanel(); return min.Y;
    }
    private static Vector4 SlopeColor(LandingReadout l) =>
        l.Water ? Propellant : l.SlopeDegrees < GentleSlope ? Theme.Good : l.SlopeDegrees < SteepSlope ? Theme.Warning : Theme.Danger;

    /// <summary>Seen from above with the pilot's right to the right: the needle shows which way the ground slides past.</summary>
    private static void DrawDrift(Canvas canvas, LandingReadout landing, Vector2 center, float radius)
    {
        canvas.Disc(center, radius, Theme.Color(Well, .9f)); canvas.Ring(center, radius, Theme.Color(Theme.Line), 1);
        canvas.Ring(center, radius * .5f, Theme.Color(Theme.Line), 1);
        canvas.Line(center - new Vector2(radius, 0), center + new Vector2(radius, 0), Theme.Color(Theme.Line));
        canvas.Line(center - new Vector2(0, radius), center + new Vector2(0, radius), Theme.Color(Theme.Line));
        var drift = new Vector2((float)landing.DriftBody.X, (float)-landing.DriftBody.Z); float speed = drift.Length();
        canvas.Ring(center, 3.5f, Theme.Color(Theme.Text), 1.4f); if (speed < .15f) return;
        // Half way out is 5 m/s; the rim is anything above 60.
        var d = drift / speed; float length = radius * Math.Clamp(MathF.Log(1 + speed) / MathF.Log(61), .12f, 1) - 2;
        var color = Theme.Color(speed < 2 ? Theme.Good : speed < 8 ? Theme.Warning : Theme.Danger);
        var tip = center + d * length; var side = new Vector2(-d.Y, d.X) * 4;
        canvas.Line(center + d * 4, tip - d * 4, color, 2);
        canvas.Triangle(tip, tip - d * 8 + side, tip - d * 8 - side, color);
    }

    private void DrawBrakingCue(Canvas canvas, FlightTelemetry t, BrakingBurn burn, Vector2 at, float width, bool held)
    {
        bool now = burn.SecondsToIgnition < .5, braking = t.ThrustNewtons > .5 * t.MaxThrustNewtons || held && now; string text; Vector4 color;
        if (!burn.Enough) (text, color) = ("Too fast to stop", Theme.Danger);
        else if (braking) (text, color) = burn.SecondsToIgnition > 1.5 ? ("Early; ease off", Theme.Good) : ("Braking, hold it", Theme.Good);
        else (text, color) = now ? ("Brake now", Theme.Danger)
            : ($"Brake in {burn.SecondsToIgnition:0} s", burn.SecondsToIgnition < 5 ? Theme.Warning : Theme.Accent);
        canvas.Text(Fonts.Strong, at + new Vector2(0, 8), text, Theme.Color(color), new(0, .5f));
        if (burn.Enough)
            canvas.Text(Fonts.Small, at + new Vector2(width, 8), "at " + Format.Distance(burn.IgnitionHeight), Theme.Color(Theme.Dim), new(1, .5f));
        // Fills up towards the moment, so a glance is enough.
        double due = burn.Enough ? 1 - Math.Clamp(burn.SecondsToIgnition / 30, 0, 1) : 1;
        Kit.SegmentedBar(canvas, at + new Vector2(0, 20), new(width, 6), due, now && !braking && _clock % .5 > .25 ? Theme.Text : color);
    }

    /// <summary>Lit while open; on the way down it doubles as the traffic light for opening.</summary>
    private static LampState ChuteLamp(ParachuteReadout c, FlightTelemetry t) => c.Open > 0 ? LampState.On
        : c.Packed == 0 || t.VerticalSpeed > -5 ? LampState.Off
        : c.State switch { ChuteSafety.Safe => LampState.On, ChuteSafety.Risky => LampState.Caution, ChuteSafety.Unsafe => LampState.Alert,
        _ => LampState.Off };

    private static (string Text, Vector4 Color) ChuteText(ParachuteReadout c)
    {
        if (c.Open > 0) return (c.FullOpenHeight > 0 ? $"Chute reefed until {c.FullOpenHeight:N0} m" : "Chute open", Theme.Good);
        if (c.Packed == 0) return ("Chute used up", Theme.Dim);
        return c.State switch
        {
            ChuteSafety.Safe => ("Safe to open the chute", Theme.Good), ChuteSafety.Risky => ($"Chute: wait for {c.SafeSpeed * .84:N0} m/s", Theme.Warning),
            ChuteSafety.Unsafe => ($"Chute tears above {c.SafeSpeed:N0} m/s", Theme.Danger), _ => ("Air too thin for the chute", Theme.Dim),
        };
    }
    private static void DrawChuteLight(Canvas canvas, ParachuteReadout chutes, FlightTelemetry t, Vector2 at)
    {
        var (text, color) = ChuteText(chutes); PartIcons.Draw(canvas, Game.Craft.PartKind.Parachute, at + new Vector2(8, 9), 8, Theme.Color(color), 1.5f);
        canvas.Text(Fonts.Small, at + new Vector2(24, 9), text, Theme.Color(color), new(0, .5f));
    }
}
