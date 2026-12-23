using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using ImGuiNET;

namespace Game.Client.Flight;

// Small bodies that turn up on the way: what going by one of them costs, and the way there once somebody has decided to.
internal sealed partial class MapView
{
    /// <summary>The career this flight belongs to. Outside of one nobody keeps a list.</summary>
    internal Campaign? Career { get; set; }
    /// <summary>Leaves the map for the telescope.</summary>
    internal Action? LookAt { get; set; }
    private string? _stray;

    /// <summary>Something has just been found: the list is open when the pilot looks.</summary>
    internal void ShowStrays(FlightSession session)
    {
        // The desk may never have been asked, after a save was loaded for instance. The craft knows where it is going.
        if (_tripOf != session || _desk.Destination is null) { if (session.System.Bodies.Any(b => b.Name == session.Target)) TravelTo(session, session.Target!); else { _tripOf = session; _desk.Go(null); ShowTrip(true); } }
        else if (!_tripOpen) ShowTrip(true);
    }
    /// <summary>Picks one from the list; used by captures.</summary>
    internal void PickStray(string id) => _stray = id;

    private StrayOffer? Picked(Campaign career) => career.Strays.Offers.FirstOrDefault(o => o.Stray.Id == _stray) ?? career.Strays.Offers.FirstOrDefault();
    private static Vector4 InkOf(StrayReach reach) => reach switch { StrayReach.Spare => Theme.Good, StrayReach.NoStop => Theme.Warning, _ => Theme.Danger };
    private static Vector4 InkOf(StrayKind kind) => Theme.Mix(Ink.Hex(kind.Color), Theme.Text, .12f);

    /// <returns>How much room it took.</returns>
    private float DrawStrayButton(Vector2 at)
    {
        if (Career is not { } career) return 0; string? label = career.Visiting is { } visit ? $"By way of {visit.Name}" : career.Strays.Offers.Count switch { 0 => null, 1 => career.Strays.Offers[0].Name, var n => $"{n} strays on the way" };
        if (label is null) return 0; var size = new Vector2(Math.Max(140, Fonts.Strong.Width(label) + 28), 30);
        Kit.BeginArea("strays-open", at, size + new Vector2(0, 2)); ImGui.SetCursorScreenPos(at); if (Kit.Button(label, size, tip: "Something small, and what going by it would cost")) ShowTrip(true);
        Kit.EndPanel(); return 38;
    }

    /// <summary>What has been found within reach, under whatever the panel has to say about the trip itself.</summary>
    private float DrawStrays(Canvas canvas, FlightSession session, FlightHud hud, Vector2 at, float w, double now, bool first = false)
    {
        if (Career is not { } career || Picked(career) is not { } picked) return at.Y;
        float x = at.X, y = at.Y; var calendar = hud.CalendarOf(session); if (!first) { y += 9; canvas.Rule(new(x, y), w, Theme.Color(Theme.Line)); } canvas.Label(new(x, y + 9), "On the way", Theme.Color(Theme.Dim)); y += 27;
        foreach (var offer in career.Strays.Offers.Take(4))
        {
            var (stray, name, way) = offer; var min = new Vector2(x - 8, y); bool on = offer == picked; var reach = career.ReachOf(session, offer);
            if (Kit.Hit("stray-" + stray.Id, min, new(w + 16, 38), out _, out float glow, $"{Format.DeltaV(way.Push)} now" + (way.Back > 1 ? $", and {Format.DeltaV(way.Back)} there to go on. What you would have needed anyway is taken off." : "."))) _stray = stray.Id;
            if (on || glow > 0) canvas.Fill(min, min + new Vector2(w + 16, 38), Theme.Color(Theme.Raised, on ? 1 : glow * .7f), 4);
            canvas.Diamond(new(x + 4, y + 12), 5, Theme.Color(InkOf(stray.Kind)));
            canvas.Text(Fonts.Strong, new(x + 18, y + 12), Fonts.Strong.Fit(name, w - 100), Theme.Color(Theme.Text), new(0, .5f)); canvas.Text(Fonts.Strong, new(x + w, y + 12), Format.DeltaV(Math.Ceiling(way.Cost)), Theme.Color(InkOf(reach)), new(1, .5f));
            canvas.Text(Fonts.Small, new(x + 18, y + 28), $"{Capital(stray.Kind.About)}, {Format.Distance(2 * stray.Radius)} across, {calendar.Duration(way.PassAt - now)} away", Theme.Color(Theme.Dim), new(0, .5f)); y += 40;
        }
        y += 4; string to = career.Strays.Route?.To?.Name ?? ""; double left = session.Telemetry.TotalDeltaV - picked.Detour.Cost, stop = career.Strays.Route?.Stop ?? 0; var fits = career.ReachOf(session, picked);
        string words = fits switch
        {
            StrayReach.TooDear => "That is more than this craft has left.",
            StrayReach.NoStop => $"You could go by, and then not stop at {to}. That takes {Format.DeltaV(stop)}.",
            _ when stop > 1 && left > stop => $"Leaves {Format.DeltaV(left)}, and stopping at {to} takes {Format.DeltaV(stop)} of it.",
            _ => $"Leaves {Format.DeltaV(left)}.",
        };
        if (fits != StrayReach.TooDear && career.FavouredBy(session, picked.Stray.Kind) is { } likes) words += $" The {likes} gets twice as much out of {picked.Stray.Kind.About}.";
        y = Wrapped(canvas, new(x, y), w, words, fits == StrayReach.Spare ? Theme.Dim : InkOf(fits)) + 8; ImGui.SetCursorScreenPos(new(x, y)); bool moving = session.Telemetry.ThrustNewtons > 0;
        if (Kit.Button($"Go by way of {picked.Name}", new(w, 32), ButtonKind.Normal, fits != StrayReach.TooDear && !moving, moving ? "Wait until the engine stops" : "Puts the burn into your flight plan. You fly it."))
        { if (career.Visit(session, picked.Stray.Id) is { } trouble) hud.Notify(trouble, Theme.Warning); else Lead("trip", true); }
        return y + 33;
    }

    /// <summary>The panel while the craft is on its way to one: this comes first, and the world at the end of the trip after it.</summary>
    private float DrawVisit(Canvas canvas, FlightSession session, FlightHud hud, Vector2 at, float w, double now)
    {
        var career = Career!; var (stray, name, pass) = career.Visiting!.Value; float x = at.X, y = at.Y; var calendar = hud.CalendarOf(session); string to = career.Strays.Route?.To?.Name ?? session.Target ?? "";
        var node = session.Plan.Next; string heading, text; string later = to == "" ? "" : $" Afterwards the course for {to} is set again.";
        if (node is not null)
        {
            double until = session.Clock.ToSeconds(new(node.Tick)) - now; string size = Format.DeltaV(node.Burn?.Remaining.Length ?? node.DeltaVPnr.Length);
            (heading, text) = until > 0 ? ("The burn is set", $"{size}, in {calendar.Duration(until)}. Point at the burn mark and open the throttle when the clock says so.") : ("Burn now", $"{size} to go.");
        }
        else if (career.Beside is { } near && near.Stray.Id == stray.Id)
            (heading, text) = ("Here it is", $"{Format.Distance(near.Distance)} away" + (pass is { } p && p.At > now ? $", and closest in {calendar.Duration(p.At - now)}" : ", and going") + $". Whatever you came to measure, measure it now ({services.Keys.NameOf(GameAction.Programme)}).");
        else if (pass is null) (heading, text) = ("On the way to it", "Working out how near this course comes...");
        else if (pass.Distance < stray.Family.Pass * .8)
            (heading, text) = ("On the way to it", $"You pass it in {calendar.Duration(pass.At - now)}, {Format.Distance(pass.Distance)} away, at {pass.Speed / 1000:0.0} km/s. It is near enough to measure for {calendar.Duration(2 * Math.Sqrt(stray.Family.Pass * stray.Family.Pass - pass.Distance * pass.Distance) / Math.Max(1, pass.Speed))}.{later}");
        else (heading, text) = ("Wide of it", $"As things stand you pass {Format.Distance(pass.Distance)} away, and nothing can be measured from further than {Format.Distance(stray.Family.Pass)}. The sooner you push, the less it takes.");
        canvas.Text(Fonts.Small, new(x, y + 7), $"{Capital(stray.Kind.About)}, {Format.Distance(2 * stray.Radius)} across", Theme.Color(Theme.Dim), new(0, .5f)); y += 22;
        canvas.Text(Fonts.Strong, new(x, y + 8), heading, Theme.Color(Theme.Accent), new(0, .5f)); y = Wrapped(canvas, new(x, y + 20), w, text, Theme.Text) + 10;
        ImGui.SetCursorScreenPos(new(x, y)); if (Kit.Button("Never mind", new(100, 32), tip: to == "" ? "Forget about it" : $"Forget about it and see to {to}")) { if (node is not null) session.Plan.Clear(); career.DropVisit(); return y + 33; }
        ImGui.SetCursorScreenPos(new(x + 108, y)); var wide = new Vector2(w - 108, 32);
        if (node is not null)
        {
            double until = session.Maneuver?.TimeToIgnition ?? 0;
            if (Kit.Button("Warp to the burn", wide, ButtonKind.Primary, until > 40, "Stops half a minute before the engine has to light")) { session.Controls.Sas = SasMode.Maneuver; session.WarpTo(now + until - 30); }
        }
        else if (pass is not null && career.Beside is null && pass.Distance >= stray.Family.Pass * .8)
        { if (Kit.Button("Steer again", wide, ButtonKind.Primary, session.Telemetry.ThrustNewtons <= 0, "Puts another burn into your flight plan") && career.Visit(session, stray.Id) is { } trouble) hud.Notify(trouble, Theme.Warning); }
        else if (career.Beside?.Stray.Id == stray.Id) { if (Kit.Button("Look at it", wide, ButtonKind.Primary, tip: $"Through the camera ({services.Keys.NameOf(GameAction.WatchEvent)})")) LookAt?.Invoke(); }
        else if (Kit.Button("Warp to it", wide, ButtonKind.Primary, pass is not null, "Stops a minute before it is near enough to measure")) session.WarpTo(pass!.At);
        return y + 33;
    }

    /// <summary>Where they are, and for the one being looked at also its orbit and the place where the craft would meet it.</summary>
    private void DrawStrayMarks(Canvas canvas, in MapProjection view, FlightSession session, double now)
    {
        if (Career is not { } career) return; var visit = career.Visiting; var chosen = visit is null && _tripOpen ? Picked(career) : null; var calendar = _hud!.CalendarOf(session);
        void Mark(in MapProjection view, Stray stray, string name, bool special, double? passAt, string detail)
        {
            var anchor = session.Vessel.Parent.AbsolutePosition(now); var ink = InkOf(stray.Kind);
            if (special)
            {
                DrawLine(canvas, view, new(stray.Orbit), anchor, stray.Orbit, now, ink with { W = .42f }, 1.1f, 2 * Math.PI, true);
                if (passAt is { } t && view.TryProject(anchor + stray.At(t).Position, out var meet)) { canvas.Ring(meet, 7, Theme.Color(ink), 1.4f); canvas.Disc(meet, 2, Theme.Color(ink)); Tag(canvas, meet, calendar.Day(t), ink, true); }
            }
            if (!view.TryProject(anchor + stray.At(now).Position, out var at) || !view.OnScreen(at, 20)) return;
            canvas.Diamond(at, special ? 6 : 4.5f, Theme.Color(new Vector4(.01f, .02f, .03f, .8f))); canvas.Diamond(at, special ? 4.5f : 3.2f, Theme.Color(ink)); Tag(canvas, at, name, ink, false, special);
            _marks.Add(new("stray:" + stray.Id, at, name, $"{Capital(stray.Kind.About)}, {Format.Distance(2 * stray.Radius)} across\n{detail}", ink));
        }
        if (visit is { } v) Mark(view, v.Stray, v.Name, true, v.Pass?.At ?? career.State.Detour?.PassAt, "You are on your way to it");
        foreach (var o in career.Strays.Offers) if (o.Stray.Id != visit?.Stray.Id) Mark(view, o.Stray, o.Name, o == chosen, o == chosen ? o.Detour.PassAt : null, $"{Format.DeltaV(Math.Ceiling(o.Detour.Cost))} to go by");
        if (_picked?.StartsWith("stray:", StringComparison.Ordinal) == true) { if (visit is null) { _stray = _picked[6..]; ShowStrays(session); } _picked = null; }
    }
}
