using System;
using System.Linq;
using System.Numerics;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

// The right-hand column: objectives under the systems, the target and the orbit at the bottom.
internal sealed partial class FlightHud
{
    private const float GoalsWidth = 280;

    /// <summary>The goal of the moment; all of them on the pad, for a while after one is met, and for whoever asks.</summary>
    /// <param name="floor">Nothing may reach further down: goals already met make room first, then the last ones.</param>
    private void DrawObjectives(Vector2 topRight, float floor, float width)
    {
        if (Objectives.Count == 0 && Programme is null) return; bool full = Panels.Of(Instrument.Goals) == Extent.Full; const float foot = 34; string? now = Objectives.FirstOrDefault(o => !o.Done).Text; bool door = Programme is not null && (full || Readings > 0) && _drawer != Drawer.Programme, any = full || now is not null || door;
        // It glides when what is above it comes or goes.
        _goalsTop = _goalsTop is { } was && Math.Abs(was - topRight.Y) > .5f ? was + (topRight.Y - was) * (1 - MathF.Exp(-_seconds * 13)) : topRight.Y; topRight.Y = MathF.Round(_goalsTop.Value);
        float shown = Panels.Shown(Instrument.Goals, any); if (shown < 1) Mark(Instrument.Goals, topRight - new Vector2(24, 0), Icon.List, 1 - shown); if (shown <= 0) return;
        // Nothing but the button: then there is no need for a panel round it.
        if (!full && now is null) { if (!door) return; const float across = 190; var spot = topRight - new Vector2(across, 0); Kit.Faded = shown; Kit.BeginArea("objectives", spot, new(across, 28)); Panels.At(Instrument.Goals, spot, new(across, 28)); Door(spot, new(across, 28)); Shut(Instrument.Goals, false); return; }
        var lines = Objectives.Where(o => full || o.Text == now).Take(full ? 99 : 1).Select(o => (Text: Fonts.Small.Wrap(o.Text, width - 56), o.Done)).ToList(); int hidden = 0; float head = full ? 36 : 12;
        float Height() => head + 2 + lines.Sum(l => l.Text.Count * 16 + 8) + (hidden > 0 ? 20 : 0) + (door ? foot : 0);
        while (lines.Count > 1 && topRight.Y + Height() > floor) { int met = lines.FindIndex(l => l.Done); lines.RemoveAt(met < 0 ? lines.Count - 1 : met); hidden++; }
        float height = Panels.Tall(Instrument.Goals, Height()); var min = new Vector2(topRight.X - width, topRight.Y);
        var canvas = Open(Instrument.Goals, "objectives", min, new(width, height), ObjectivesTitle); float y = min.Y + head; bool first = true;
        foreach (var (text, done) in lines)
        {
            var box = new Vector2(min.X + 22, y + 6); bool current = !done && first; if (!done) first = false;
            if (done) { canvas.Disc(box, 7, Theme.Color(Theme.Good, .22f)); Icons.Draw(canvas, Icon.Check, box, 5.5f, Theme.Color(Theme.Good), 1.6f); }
            else canvas.Ring(box, 6, Theme.Color(current ? Theme.Accent : Theme.Faint), 1.4f);
            foreach (string line in text) { canvas.Text(Fonts.Small, new(min.X + 40, y + 6), line, Theme.Color(done ? Theme.Faint : current ? Theme.Text : Theme.Dim), new(0, .5f)); y += 16; }
            y += 8;
        }
        if (hidden > 0) { canvas.Text(Fonts.Small, new(min.X + 40, y + 4), $"and {hidden} more", Theme.Color(Theme.Faint), new(0, .5f)); y += 20; }
        if (door)
        {
            Door(new(min.X + 12, y), new(width - 24, 26));
        }
        Shut(Instrument.Goals);
    }
    private float? _goalsTop;

    /// <summary>The way to what can be measured here. It used to be a key that nothing on the screen named.</summary>
    private void Door(Vector2 at, Vector2 size)
    {
        ImGui.SetCursorScreenPos(at); string found = Wanted is { } name ? $"Take the {name.ToLowerInvariant()}" : Readings == 1 ? "1 reading to take" : $"{Readings} readings to take";
        if (Kit.Button($"{(Readings > 0 ? found : Programme!.Title)}  ·  {KeyOf(GameAction.Programme)}###programme", size, Wanted is not null ? ButtonKind.Primary : ButtonKind.Normal)) ToggleDrawer(Drawer.Programme);
    }

    /// <summary>Highest and lowest point, with the rest above them for whoever asks. Returns the top edge.</summary>
    private float DrawOrbit(FlightSession session, FlightTelemetry t)
    {
        const float width = 232; float bottom = _screen.Y - Margin, shown = Panels.Shown(Instrument.Orbit); var corner = new Vector2(_screen.X - Margin, bottom); bool full = Panels.Of(Instrument.Orbit) == Extent.Full;
        // The burn editor stands here and says what the orbit is going to be. Nothing must push it about.
        if (shown < 1 && !Planning) Mark(Instrument.Orbit, corner - new Vector2(24), Icon.Orbit, 1 - shown); if (shown <= 0) return Planning ? bottom + 10 : bottom - 24;
        // On an arc that comes down again only the top of it matters. The bottom of it is a number far below the ground.
        bool one = !full && !Panels.Now.Map && t.Orbit is { PeriapsisAltitude: < 0 }; float height = Panels.Tall(Instrument.Orbit, t.Orbit is null ? full ? 62 : 34 : full ? 176 : one ? 38 : 65);
        var min = corner - new Vector2(width, height); var canvas = Open(Instrument.Orbit, "orbit", min, new(width, height), $"Orbit · {t.BodyName}"); float x = min.X + 14, w = width - 28; var calendar = CalendarOf(session);
        if (t.Orbit is not { } o) { canvas.Text(Fonts.Small, new(x, bottom - 17), Whereabouts(session, t), Theme.Color(Theme.Dim), new(0, .5f)); Shut(Instrument.Orbit); return min.Y; }
        double air = session.Vessel.Parent.AtmosphereTopRadius - session.Vessel.Parent.Radius; bool escaping = !double.IsFinite(o.ApoapsisAltitude); float y = min.Y + Math.Max(0, height - 65) + 6; if (one) y = min.Y + 6;
        void Apsis(string mark, string altitude, string when, Vector4 color)
        {
            canvas.Text(Fonts.Strong, new(x, y + 13), mark, Theme.Color(Theme.Orbit), new(0, .5f));
            canvas.Text(Fonts.Number, new(x + 28, y + 13), altitude, Theme.Color(color), new(0, .5f));
            canvas.Text(Fonts.Small, new(x + w, y + 13), when, Theme.Color(Theme.Dim), new(1, .5f)); y += 27;
        }
        Apsis("Ap", escaping ? "Escape" : Format.Distance(o.ApoapsisAltitude), escaping ? "" : o.PeriapsisAltitude < 0 && t.VerticalSpeed < 0 ? "passed" : "in " + calendar.Duration(o.TimeToApoapsis), Theme.Text);
        var low = o.PeriapsisAltitude < 0 ? Theme.Dim : o.PeriapsisAltitude < air ? Theme.Warning : Theme.Text;
        if (!one) Apsis("Pe", Format.Distance(o.PeriapsisAltitude), o.TimeToPeriapsis < 0 ? "passed" : "in " + calendar.Duration(o.TimeToPeriapsis), low);
        if (full)
        {
            y = bottom - 65 - 83; y = Kit.Row(canvas, new(x, y), w, "Over", Position(t)); y = Kit.Row(canvas, new(x, y), w, "Inclination", Format.Degrees(o.InclinationRadians));
            y = Kit.Row(canvas, new(x, y), w, "Period", escaping ? "—" : calendar.Duration(o.PeriodSeconds)); Kit.Row(canvas, new(x, y), w, "Eccentricity", o.Eccentricity.ToString("0.000"));
        }
        Shut(Instrument.Orbit); return min.Y;
    }

    private static string Whereabouts(FlightSession session, FlightTelemetry t) =>
        t.Mode != VesselMode.Landed ? session.Bodies.NBodyWindows.Count > 0 ? "Shifting: worlds are pulling at it" : "No stable orbit"
        : $"{t.Situation switch { FlightSituation.Splashed => "Afloat", FlightSituation.Prelaunch => "On the pad", _ => "Landed" }} at {Position(t)}";
    internal static string Position(FlightTelemetry t) =>
        $"{Math.Abs(t.LatitudeDegrees):0.0}° {(t.LatitudeDegrees < 0 ? 'S' : 'N')}, {Math.Abs(t.LongitudeDegrees):0.0}° {(t.LongitudeDegrees < 0 ? 'W' : 'E')}";

    /// <summary>Returns the top edge.</summary>
    private float DrawTarget(FlightSession session, TargetReadout? target, float bottom)
    {
        // How far it is to the middle of the world one is going round helps nobody.
        if (target is null || target.Body == session.Vessel.Parent) return bottom + 10;
        var approach = session.Telemetry.Target;
        bool meets = approach is { ClosestApproachSeconds: > 1 } && approach.ClosestApproachDistance < 1e6;
        bool far = target.Vessel is not null && target.Distance > DockingRange && MeetWith is not null && session.TargetCraft is { IsDebris: false };
        const float width = 232; float height = (meets ? 102 : 82) + (far ? 36 : 0);
        var min = new Vector2(_screen.X - Margin - width, bottom - height);
        var canvas = Kit.BeginPanel("target", min, new(width, height)); float x = min.X + 14, w = width - 28, y = min.Y + 32;
        Icons.Draw(canvas, Icon.Target, new(x + 7, min.Y + 16), 7, Theme.Color(Theme.Target));
        canvas.Text(Fonts.Strong, new(x + 22, min.Y + 16), Fonts.Strong.Fit(target.Name, w - 50), Theme.Color(Theme.Target), new(0, .5f));
        if (Kit.Hit("untarget", new(min.X + width - 30, min.Y + 5), new(22, 22), out _, out float glow, "Clear the target")) session.Target = null;
        Icons.Draw(canvas, Icon.Close, new(min.X + width - 19, min.Y + 16), 5.5f, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));
        double closing = Engine.Core.Vec3d.Dot(target.RelativeVelocity, target.Offset) / Math.Max(1e-9, target.Distance);
        y = Kit.Row(canvas, new(x, y), w, "Distance", Format.Distance(target.Distance));
        y = Kit.Row(canvas, new(x, y), w, closing >= 0 ? "Getting nearer at" : "Moving away at", $"{Format.Speed(Math.Abs(closing))} m/s");
        if (meets)
            y = Kit.Row(canvas, new(x, y), w, "Nearest",
                $"{Format.Distance(approach!.ClosestApproachDistance)} in {CalendarOf(session).Duration(approach.ClosestApproachSeconds)}");
        ImGuiNET.ImGui.SetCursorScreenPos(new(x, y + 5));
        if (far && Kit.Button("Plan how to meet it", new(w, 27), tip: "Works out the burns that bring you next to it")) MeetWith!(target.Name);
        Kit.EndPanel(); return min.Y;
    }
}
