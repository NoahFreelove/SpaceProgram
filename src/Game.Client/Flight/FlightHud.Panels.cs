using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Flight;

internal sealed partial class FlightHud
{
    // ---- staging, bottom left -------------------------------------------

    private void DrawStages(FlightSession session, FlightTelemetry t)
    {
        var stages = session.Stages; const float width = 212, card = 62, gap = 6; int shown = Math.Min(stages.Count, Math.Max(1, (int)((_screen.Y - 330) / (card + gap)))); float height = 34 + shown * (card + gap) + 36;
        var min = new Vector2(Margin, _screen.Y - Margin - height); var canvas = Kit.BeginPanel("stages", min, new(width, height), "Staging"); float y = min.Y + 32;
        // Top of the stack is the last stage to burn, just like the rocket.
        for (int i = shown - 1; i >= 0; i--, y += card + gap)
        {
            var s = stages[i]; bool active = i == 0; Vector2 a = new(min.X + 8, y), b = new(min.X + width - 8, y + card); var ink = active ? Theme.Text : Theme.Dim;
            canvas.Fill(a, b, Theme.Color(active ? new Vector4(.13f, .175f, .235f, .95f) : new Vector4(.07f, .1f, .145f, .8f)), 4); if (active) canvas.Fill(a + new Vector2(0, 6), new(a.X + 3, b.Y - 6), Theme.Color(Theme.Accent), 1.5f);
            canvas.Text(Fonts.Number, new(a.X + 20, a.Y + 21), s.Index.ToString(), Theme.Color(active ? Theme.Accent : Theme.Faint), new(.5f, .5f));
            canvas.Text(Fonts.Strong, new(a.X + 36, a.Y + 14), Fonts.Strong.Fit(NameOf(s), width - 60), Theme.Color(ink), new(0, .5f));
            canvas.Text(Fonts.Small, new(a.X + 36, a.Y + 32), s.DeltaV > 0 ? Format.DeltaV(s.DeltaV) : "Coast", Theme.Color(Theme.Dim), new(0, .5f)); if (s.BurnSeconds > 0) canvas.Text(Fonts.Small, new(b.X - 10, a.Y + 32), CalendarOf(session).Duration(Math.Ceiling(s.BurnSeconds)), Theme.Color(Theme.Dim), new(1, .5f));
            double left = s.FuelCapacityKg > 0 ? s.FuelKg / s.FuelCapacityKg : 0; Kit.SegmentedBar(canvas, new(a.X + 36, b.Y - 15), new(b.X - a.X - 46, 6), left, active ? left < .1 ? Theme.Danger : left < .25 ? Theme.Warning : Theme.Accent : Theme.Dim with { W = .6f });
        }
        bool can = session.Active.Loadout.HasNextStage && session.Active.HasControl && t.Condition == HullCondition.Intact; ImGui.SetCursorScreenPos(new(min.X + 8, y));
        string label = !session.Active.Loadout.HasNextStage ? "Last stage" : t.Situation == FlightSituation.Prelaunch ? "Ignition" : t.Mode == VesselMode.Landed ? "Stage" : t.StageFuelCapacityKg > 0 && t.StageFuelKg < 1e-3 ? "Drop empty stage" : "Next stage";
        if (Kit.Button(label + "##stage", new(width - 16, 28), can && t.StageFuelKg < 1e-3 ? ButtonKind.Primary : ButtonKind.Normal, can, $"Separate and arm the next engines ({services.Keys.NameOf(GameAction.Stage)})")) session.Stage();
        Kit.EndPanel();
    }
    /// <summary>"3× Atlas" from the authored part name "Atlas high-thrust engine (M)".</summary>
    private static string NameOf(StageReadout stage)
    {
        if (stage.Engines.Count == 0) return stage.Parts.Any(p => p.Definition.Kind == PartKind.Command) ? "Capsule" : "Separator";
        var kinds = stage.Engines.GroupBy(e => e.Definition.Name.Split(' ')[0]).Select(g => g.Count() > 1 ? $"{g.Count()}× {g.Key}" : g.Key); return string.Join(" + ", kinds);
    }

    // ---- resources and objectives, top right ----------------------------

    private float DrawResources(FlightSession session, FlightTelemetry t)
    {
        const float width = 232, height = 88; var min = new Vector2(_screen.X - Margin - width, Margin); var canvas = Kit.BeginPanel("resources", min, new(width, height), "Resources"); float x = min.X + 14, w = width - 28, y = min.Y + 34;
        double left = t.FuelCapacityKg > 0 ? t.FuelKg / t.FuelCapacityKg : 0, stage = t.StageFuelCapacityKg > 0 ? t.StageFuelKg / t.StageFuelCapacityKg : 0;
        canvas.Text(Fonts.Small, new(x, y + 4), "Propellant", Theme.Color(Theme.Text), new(0, .5f)); canvas.Text(Fonts.Small, new(x + w, y + 4), $"{t.FuelKg:N0} / {t.FuelCapacityKg:N0} kg", Theme.Color(Theme.Dim), new(1, .5f));
        Kit.SegmentedBar(canvas, new(x, y + 14), new(w, 6), left, left < .1 ? Theme.Danger : left < .25 ? Theme.Warning : new(.46f, .72f, .9f, 1)); y += 26;
        Kit.Row(canvas, new(x, y + 2), w, "Total mass", Format.Mass(t.MassKg)); Kit.EndPanel(); return min.Y + height;
    }

    private void DrawObjectives(Vector2 topRight)
    {
        if (Objectives.Count == 0) return;
        const float width = 280; var lines = Objectives.Select(o => (Fonts.Small.Wrap(o.Text, width - 56), o.Done)).ToArray(); float height = 42 + lines.Sum(l => l.Item1.Count * 16 + 8); var min = new Vector2(topRight.X - width, topRight.Y);
        var canvas = Kit.BeginPanel("objectives", min, new(width, height), ObjectivesTitle); float y = min.Y + 36; bool first = true;
        foreach (var (text, done) in lines)
        {
            var box = new Vector2(min.X + 22, y + 6); bool current = !done && first; if (!done) first = false;
            if (done) { canvas.Disc(box, 7, Theme.Color(Theme.Good, .22f)); Icons.Draw(canvas, Icon.Check, box, 5.5f, Theme.Color(Theme.Good), 1.6f); } else canvas.Ring(box, 6, Theme.Color(current ? Theme.Accent : Theme.Faint), 1.4f);
            foreach (string line in text) { canvas.Text(Fonts.Small, new(min.X + 40, y + 6), line, Theme.Color(done ? Theme.Faint : current ? Theme.Text : Theme.Dim), new(0, .5f)); y += 16; }
            y += 8;
        }
        Kit.EndPanel();
    }

    // ---- orbit, bottom right --------------------------------------------

    private float DrawOrbit(FlightSession session, FlightTelemetry t)
    {
        const float width = 252; float height = t.Orbit is null ? 62 : 156; var min = new Vector2(_screen.X - Margin - width, _screen.Y - Margin - height); var canvas = Kit.BeginPanel("orbit", min, new(width, height), $"Orbit · {t.BodyName}");
        float x = min.X + 14, w = width - 28, y = min.Y + 34; var calendar = CalendarOf(session);
        if (t.Orbit is not { } o) { canvas.Text(Fonts.Small, new(x, y + 6), t.Mode == VesselMode.Landed ? $"Landed at {Position(t)}" : "No stable orbit", Theme.Color(Theme.Dim), new(0, .5f)); Kit.EndPanel(); return min.Y; }
        double air = session.Vessel.Parent.AtmosphereTopRadius - session.Vessel.Parent.Radius; bool escaping = !double.IsFinite(o.ApoapsisAltitude);
        void Apsis(string mark, string altitude, string when, Vector4 color)
        {
            canvas.Text(Fonts.Strong, new(x, y + 9), mark, Theme.Color(Theme.Orbit), new(0, .5f)); canvas.Text(Fonts.Number, new(x + 30, y + 9), altitude, Theme.Color(color), new(0, .5f));
            canvas.Text(Fonts.Small, new(x + w, y + 9), when, Theme.Color(Theme.Dim), new(1, .5f)); y += 27;
        }
        Apsis("Ap", escaping ? "Escape" : Format.Distance(o.ApoapsisAltitude), escaping ? "" : "in " + calendar.Duration(o.TimeToApoapsis), Theme.Text);
        Apsis("Pe", Format.Distance(o.PeriapsisAltitude), o.TimeToPeriapsis < 0 ? "passed" : "in " + calendar.Duration(o.TimeToPeriapsis), o.PeriapsisAltitude < 0 ? Theme.Dim : o.PeriapsisAltitude < air ? Theme.Warning : Theme.Text);
        canvas.Rule(new(x, y), w, Theme.Color(Theme.Line)); y += 5;
        y = Kit.Row(canvas, new(x, y), w, "Inclination", Format.Degrees(o.InclinationRadians)); y = Kit.Row(canvas, new(x, y), w, "Period", escaping ? "—" : calendar.Duration(o.PeriodSeconds)); Kit.Row(canvas, new(x, y), w, "Eccentricity", o.Eccentricity.ToString("0.000"));
        Kit.EndPanel(); return min.Y;
    }
    internal static string Position(FlightTelemetry t) => $"{Math.Abs(t.LatitudeDegrees):0.0}° {(t.LatitudeDegrees < 0 ? 'S' : 'N')}, {Math.Abs(t.LongitudeDegrees):0.0}° {(t.LongitudeDegrees < 0 ? 'W' : 'E')}";

    // ---- dialogue, left -------------------------------------------------

    private void DrawComms(Vector2 min)
    {
        if (_speaking is not { } m) return;
        const float width = 388; var lines = Fonts.Body.Wrap(m.Text, width - 98); float height = Math.Max(84, 42 + lines.Count * 19), opacity = (float)Math.Min(Math.Clamp(_spoken / .25, 0, 1), Math.Clamp((Duration(m) - _spoken) / .4, 0, 1)); min.X -= (1 - opacity) * 14; min.Y += 18;
        var canvas = Kit.BeginPanel("comms", min, new(width, height), opacity: opacity); Vector2 face = min + new Vector2(12, 12), box = new(60, 60);
        canvas.Gradient(face, face + box, new(.19f, .26f, .35f, opacity), new(.09f, .125f, .18f, opacity), 4); canvas.Text(Fonts.Number, face + box / 2, Initials(m.Speaker), Theme.Color(Theme.Accent, opacity), new(.5f, .5f)); canvas.Outline(face, face + box, Theme.Color(Theme.Line, opacity), 4);
        float x = min.X + 86, end = canvas.Text(Fonts.Strong, new(x, min.Y + 15), m.Speaker, Theme.Color(Theme.Accent, opacity)); if (m.Role.Length > 0) canvas.Text(Fonts.Small, new(end + 8, min.Y + 15 + Fonts.Strong.CapHeight), m.Role, Theme.Color(Theme.Dim, opacity), new(0, 1));
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Body, new(x, min.Y + 36 + i * 19), lines[i], Theme.Color(Theme.Text, opacity));
        if (Kit.Hit("skip", min, new(width, height), out _, out _, "Click to dismiss")) _spoken = Math.Max(_spoken, Duration(m) - .4); Kit.EndPanel();
    }
    internal static string Initials(string name) => string.Concat(name.Split(' ', '-').Where(w => w.Length > 1 && !w.EndsWith('.')).Take(2).Select(w => char.ToUpperInvariant(w[0])));
}
