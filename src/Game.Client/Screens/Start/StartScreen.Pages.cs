using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;
using ImGuiNET;

namespace Game.Client.Screens.Start;

// What stands on the right: the ways to begin, and a page behind each of them for whoever wants it otherwise.
internal sealed partial class StartScreen
{
    private static readonly StartWay[] Ways = Enum.GetValues<StartWay>();

    private void DrawWays(Canvas canvas, Vector2 at, Vector2 size)
    {
        float y = at.Y, right = at.X + size.X, bottom = at.Y + size.Y; canvas.Text(Fonts.Big, new(at.X, y), Choice.Body.Name, Theme.Color(Theme.Text)); canvas.Text(Fonts.Small, new(right, y + 13), Choice.Kind, Theme.Color(Theme.Dim), new(1, 0)); y += 46;
        foreach (string line in Fonts.Body.Wrap(Choice.Sentence, size.X)) { canvas.Text(Fonts.Body, new(at.X, y), line, Theme.Color(Theme.Text, .86f)); y += 20; }
        y += 12; var figures = Choice.Figures; float cell = size.X / figures.Count;
        for (int i = 0; i < figures.Count; i++) { canvas.Label(new(at.X + i * cell, y), figures[i].Label, Theme.Color(Theme.Dim)); canvas.Text(Fonts.Strong, new(at.X + i * cell, y + 15), figures[i].Value, Theme.Color(Theme.Text)); }
        y += 50; Kit.Caption(canvas, new(at.X, y), size.X, "Start"); y += 22;
        foreach (var way in Ways)
        {
            if (!Choice.Allows(way)) continue; const float tall = 56, side = 76; bool last = way == Offered;
            if (last) canvas.Fill(new(at.X - 8, y + 9), new(at.X - 6, y + tall - 9), Theme.Color(Theme.Accent, .55f), 1);
            ImGui.SetCursorScreenPos(new(at.X - 8, y)); if (Kit.MenuItem(StartChoice.Name(way), size.X - side + 4, Choice.About(way), height: tall)) { Go(way); return; }
            ImGui.SetCursorScreenPos(new(right - side + 4, y + 12)); if (Kit.Button((way == StartWay.Orbit ? "Height" : "Where") + "##" + way, new(side, 32), ButtonKind.Quiet, tip: way == StartWay.Orbit ? "How high, and how tilted" : "Which spot, and what time of day")) Open(way);
            y += tall + 2;
        }
        if (Choice.WhyOnlyOrbit is { } why) y = Note(canvas, new(at.X, y + 8), size.X, why, Theme.Dim, false);
        else if (Choice.Verdict(StartWay.Ground, _services.IsCapture && _services.Renderer?.WaitForTerrain != false) is { } up) y = Note(canvas, new(at.X, y + 8), size.X, up.Text, up.Hint ? Theme.Dim : up.Bad ? Theme.Danger : Theme.Warning, !up.Hint);
        else if (Choice.Verdict(StartWay.Descent) is { } down) y = Note(canvas, new(at.X, y + 8), size.X, down.Text, Theme.Danger, true);
        if (Choice.Sets().Count == 0) return; int events = Choice.Events.Count; ImGui.SetCursorScreenPos(new(at.X - 8, bottom - 26));
        if (Kit.Button(events == 0 ? "Unusual events: none" : events == 1 ? $"Unusual events: {Choice.Sets().First(s => Choice.Events.Contains(s.Id)).Name}" : $"Unusual events: {events}", new(size.X + 16, 32), ButtonKind.Quiet, tip: "Asteroids and worse, if you like")) Overlays.Push(new StartEventsOverlay(Choice));
    }

    private static float Note(Canvas canvas, Vector2 at, float width, string text, Vector4 color, bool sign)
    {
        float inset = sign ? 24 : 0; if (sign) Icons.Draw(canvas, Icon.Warning, at + new Vector2(8, 8), 8, Theme.Color(color), 1.5f);
        foreach (string line in Fonts.Small.Wrap(text, width - inset)) { canvas.Text(Fonts.Small, at + new Vector2(inset, 0), line, Theme.Color(sign ? Theme.Text : color)); at.Y += 17; }
        return at.Y;
    }

    /// <summary>The two buttons under a page.</summary>
    private void DrawFoot(Vector2 at, Vector2 size, string go)
    {
        float y = at.Y + size.Y - 38; ImGui.SetCursorScreenPos(new(at.X, y)); if (Kit.Button("Back##page", new(96, 38))) { Current = Page.Ways; return; }
        ImGui.SetCursorScreenPos(new(at.X + 106, y)); if (Kit.Button(go, new(size.X - 106, 38), ButtonKind.Primary)) Go(_opened);
    }

    // ---- how high --------------------------------------------------------------

    private void DrawOrbit(Canvas canvas, Vector2 at, Vector2 size)
    {
        double low = FlightStart.LowestAltitude(Choice.Body), high = FlightStart.HighestAltitude(Choice.Body), height = Choice.OrbitAltitude; float y = at.Y; canvas.Text(Fonts.Number, new(at.X, y), $"In orbit round {Choice.Body.Name}", Theme.Color(Theme.Text)); y += 50;
        void Heading(string label, string value) { canvas.Text(Fonts.Small, new(at.X, y), label, Theme.Color(Theme.Dim)); canvas.Text(Fonts.Strong, new(at.X + size.X, y - 2), value, Theme.Color(Theme.Text), new(1, 0)); y += 20; ImGui.SetCursorScreenPos(new(at.X, y)); }
        // Even steps of the slider are even factors of the height above the lowest, which leaves room for both a low orbit and a far one.
        float place = (float)(Math.Log(1 + (height - low) / low * 9) / Math.Log(1 + (high - low) / low * 9)); Heading("Height", Format.Distance(height));
        if (Kit.Slider("height", ref place, 0, 1, size.X + 58, _ => "", .02f)) Choice.Altitude = place <= 0 ? null : low + low / 9 * (Math.Pow(1 + (high - low) / low * 9, place) - 1);
        y += 46; float tilt = (float)Choice.Inclination; Heading("Tilt", $"{tilt:0}°"); if (Kit.Slider("tilt", ref tilt, 0, 180, size.X + 58, _ => "", 5)) Choice.Inclination = tilt;
        y += 40; string over = tilt == 0 ? "Round the middle, the way the worlds go." : tilt < 80 ? "Swinging north and south on every round." : tilt <= 100 ? "Over the poles, so that all of it passes below." : "Backwards, against the way the worlds go.";
        foreach (string line in Fonts.Small.Wrap($"{over} Once round takes {Choice.About(StartWay.Orbit).Split(" in ")[^1]}.", size.X)) { canvas.Text(Fonts.Small, new(at.X, y), line, Theme.Color(Theme.Dim)); y += 17; }
        DrawFoot(at, size, "Start in orbit");
    }

    /// <summary>The orbit round the globe, dim where it passes behind.</summary>
    private void DrawOrbitLine(Canvas canvas)
    {
        const int points = 160; double radius = 1 + Choice.OrbitAltitude / Choice.Body.Radius, tilt = Choice.Inclination * Math.PI / 180; Vec3d ahead = new(0, 0, -1), across = new(-Math.Cos(tilt), Math.Sin(tilt), 0);
        Vector2? before = null; bool hidden = false;
        for (int i = 0; i <= points; i++)
        {
            double a = i * 2 * Math.PI / points; Vec3d at = (ahead * Math.Cos(a) + across * Math.Sin(a)) * radius; var now = _globe.Project(at, out bool behind);
            if (before is { } from && now is { } to) canvas.Line(from, to, Theme.Color(Theme.Orbit, behind || hidden ? .16f : .9f), behind || hidden ? 1 : 1.8f); before = now; hidden = behind;
        }
    }

    // ---- which spot ----------------------------------------------------------------

    private static readonly (StartHour Hour, string Name)[] Hours = [(StartHour.Daylight, "Day"), (StartHour.Dawn, "Dawn"), (StartHour.Noon, "Noon"), (StartHour.Dusk, "Dusk"), (StartHour.Night, "Night")];

    private void DrawSpot(Canvas canvas, Vector2 at, Vector2 size)
    {
        float y = at.Y, bottom = at.Y + size.Y; var spot = Choice.SpotFor(_opened); canvas.Text(Fonts.Number, new(at.X, y), $"{(_opened == StartWay.Descent ? "Coming down on" : _opened == StartWay.Pad ? "A pad on" : "Standing on")} {Choice.Body.Name}", Theme.Color(Theme.Text)); y += 28;
        canvas.Text(Fonts.Small, new(at.X, y), "Click the globe, or pick a place by name.", Theme.Color(Theme.Dim)); y += 24;
        float list = Math.Max(120, bottom - y - 236); ImGui.SetCursorScreenPos(new(at.X - 10, y)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("places", new(size.X + 20, list), ImGuiChildFlags.None, ImGuiWindowFlags.NavFlattened); ImGui.PopStyleVar(); Focus.Region();
        var inner = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float row = 0;
        if (PlaceRow(inner, origin, size.X + 12, ref row, "The usual spot", "", "", Choice.Asked is null)) { Choice.UsualSpot(); var usual = Choice.SpotFor(_opened); _globe.GoTo(usual.Latitude, usual.Longitude); }
        foreach (var place in Choice.Places) if (PlaceRow(inner, origin, size.X + 12, ref row, place.Name, place.Kind, place.Description, Choice.Asked == (place.Latitude, place.Longitude))) { Choice.PointAt(place.Latitude, place.Longitude); _globe.GoTo(place.Latitude, place.Longitude); }
        ImGui.SetCursorScreenPos(origin + new Vector2(0, row)); ImGui.Dummy(new(1, 1)); ImGui.EndChild(); y = bottom - 222;

        canvas.Rule(new(at.X, y), size.X, Theme.Color(Theme.Line)); y += 12; canvas.Text(Fonts.Strong, new(at.X, y), Fonts.Strong.Fit(Choice.NamedPlace(spot) ?? "No name yet", size.X - 110), Theme.Color(Theme.Text)); canvas.Text(Fonts.Small, new(at.X + size.X, y + 2), StartChoice.Coordinates(spot.Latitude, spot.Longitude), Theme.Color(Theme.Dim), new(1, 0)); y += 22;
        if (Choice.AboutSpot(_opened) is { } wrong) y = Note(canvas, new(at.X, y), size.X, wrong, Theme.Warning, true);
        else canvas.Text(Fonts.Small, new(at.X, y), spot.SlopeDegrees < 1.5 ? "Level ground." : $"Firm ground, {spot.SlopeDegrees:0}° of slope.", Theme.Color(Theme.Dim));
        y = bottom - 136; canvas.Text(Fonts.Small, new(at.X, y), "Time of day", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(new(at.X, y + 20)); int hour = Array.FindIndex(Hours, h => h.Hour == Choice.Hour), chosen = Kit.Segmented("hour", Hours.Select(h => h.Name).ToArray(), hour, size.X, 30); if (chosen != hour) Choice.Hour = Hours[chosen].Hour;
        DrawFoot(at, size, _opened switch { StartWay.Descent => "Come down here", StartWay.Pad => "Launch from here", _ => "Stand here" });
    }

    private static bool PlaceRow(Canvas canvas, Vector2 origin, float width, ref float row, string name, string kind, string about, bool on)
    {
        var at = origin + new Vector2(0, row); const float tall = 28; row += tall; bool clicked = Kit.Hit(name, at, new(width, tall), out _, out float glow, about.Length > 0 ? about : null);
        if (on || glow > 0) canvas.Fill(at, at + new Vector2(width, tall), Theme.Color(on ? new Vector4(.15f, .205f, .28f, 1) : new Vector4(.5f, .7f, .9f, .09f * glow)), 4);
        canvas.Text(Fonts.Body, at + new Vector2(10, tall / 2), Fonts.Body.Fit(name, width - 90), Theme.Color(on ? Theme.Accent : Theme.Text), new(0, .5f)); if (kind.Length > 0) canvas.Text(Fonts.Small, at + new Vector2(width - 10, tall / 2), kind, Theme.Color(Theme.Dim), new(1, .5f)); return clicked;
    }

    /// <summary>Known places on the side that can be seen, and the spot itself. Names give way to each other.</summary>
    private void DrawPlaces(Canvas canvas, bool pointing)
    {
        var spot = Choice.SpotFor(_opened); var taken = new System.Collections.Generic.List<(Vector2 Min, Vector2 Max)>();
        if (_globe.TryPlace(spot.Latitude, spot.Longitude, out var here))
        {
            canvas.Ring(here, 9, Theme.Color(Theme.Accent), 2); canvas.Disc(here, 2.5f, Theme.Color(Theme.Accent)); taken.Add((here - new Vector2(12), here + new Vector2(12)));
            if (Choice.NamedPlace(spot) is { } name) { canvas.TextOver(Fonts.Strong, here + new Vector2(16, 0), name, Theme.Color(Theme.Accent), new(0, .5f)); taken.Add((here - new Vector2(0, 9), here + new Vector2(16 + Fonts.Strong.Width(name), 9))); }
        }
        // Where somebody pointed, if that was no good.
        if (Choice.Asked is { } asked && spot.MovedMeters > 0 && _globe.TryPlace(asked.Latitude, asked.Longitude, out var wrong) && Vector2.Distance(wrong, here) > 14)
        { canvas.Line(wrong - new Vector2(4), wrong + new Vector2(4), Theme.Color(Theme.Warning), 1.8f); canvas.Line(wrong + new Vector2(-4, 4), wrong + new Vector2(4, -4), Theme.Color(Theme.Warning), 1.8f); canvas.Line(wrong, here, Theme.Color(Theme.Warning, .5f)); }
        foreach (var place in Choice.Places.OrderByDescending(p => p.Radius))
        {
            if (!_globe.TryPlace(place.Latitude, place.Longitude, out var at)) continue; bool near = pointing && Vector2.Distance(ImGui.GetIO().MousePos, at) < 12, sea = place.Kind == "sea";
            canvas.Disc(at, near ? 4 : 2.6f, Theme.Color(sea ? Theme.Orbit : Theme.Text, near ? 1 : .8f)); float width = Fonts.Small.Width(place.Name); bool left = at.X + width + 12 > ImGui.GetIO().DisplaySize.X - Margin - RightWidth; Vector2 min = at + new Vector2(left ? -8 - width : 8, -8), max = min + new Vector2(width, 16); if (!near && taken.Any(t => t.Min.X < max.X && t.Max.X > min.X && t.Min.Y < max.Y && t.Max.Y > min.Y)) continue;
            taken.Add((min, max)); canvas.TextOver(Fonts.Small, new(min.X, at.Y), place.Name, Theme.Color(sea ? Theme.Orbit : Theme.Text, near ? 1 : .85f), new(0, .5f));
        }
    }
}
