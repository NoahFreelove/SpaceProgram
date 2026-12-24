using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;
using ImGuiNET;

namespace Game.Client.Flight;

// Going to another world: a panel that says one thing to do at a time, and does the arithmetic. The searching is TripDesk's.
internal sealed partial class MapView : IDisposable
{
    private const float TripWidth = 336;
    private readonly TripDesk _desk = Desked(); private bool _tripOpen, _choosing; private float _tripHeight = 200; private double _chosen = double.NaN;
    private FlightSession? _tripOf; private string? _askedFrom, _around; private readonly List<Goal> _places = [];
    /// <summary>One line of the list of destinations.</summary>
    /// <param name="Cost">From a low orbit here to a low orbit there, roughly; NaN when it takes more than one trip to tell.</param>
    private sealed record Goal(string Name, string About, double Cost);

    /// <summary>Worlds the missions in hand are about, with the mission that names them and when it has to be done, clock seconds.</summary>
    internal IReadOnlyList<(string Body, string Mission, double? Due)> Wanted { get; set; } = [];
    internal bool TripOpen => _tripOpen;
    internal TripDesk Desk => _desk;
    private static TripDesk Desked() { var desk = new TripDesk(); desk.Failed += Watchman.Report; return desk; }
    public void Dispose() => _desk.Dispose();

    internal void ShowTrip(bool open) { _tripOpen = open; _choosing = _desk.Destination is null; _askedFrom = null; if (open) _hud?.CloseDrawer(); }
    /// <summary>Opens the planner on a destination.</summary>
    internal void TravelTo(FlightSession session, string name)
    {
        string home = HomeOf(session); bool air = session.System.Bodies.Any(b => b.Name == name && b.Atmosphere is not null);
        _tripOf = session; ShowTrip(true); _choosing = false; _chosen = double.NaN; _desk.Go(name, air && (name == home || Abroad && session.Active.Loadout.AblatorKg > 0) ? TripArrival.Air : TripArrival.Orbit);
        _desk.Beyond = Career?.Beyond; _desk.Abroad = Abroad; bool star = name == _desk.Beyond?.Name; if (name != session.Vessel.Parent.Name) session.Target = star ? null : name; ShowWay(session, star ? session.Vessel.Parent.Centre.Name : name); Lead("trip", true);
    }
    /// <summary>The world there is a way home to; nowhere for a craft that has left for good.</summary>
    private string HomeOf(FlightSession session) => Abroad ? "" : session.World.Site().Body;
    private bool Abroad => Career?.IsAway == true;
    /// <summary>Backs off until both ends of the trip are in the picture.</summary>
    private void ShowWay(FlightSession session, string name)
    {
        var here = session.Vessel.Parent; var there = session.System.Bodies.FirstOrDefault(b => b.Name == name);
        if (there is null && session.Crafts.FirstOrDefault(c => c.VesselName == name) is { } craft && session.VesselOf(craft) is { Mode: Engine.Sim.VesselMode.Rails } vessel && vessel.Parent == here)
        {
            double wide = Math.Max(vessel.Orbit.ApoapsisRadius, session.Telemetry.Orbit is { } o && double.IsFinite(o.Elements.ApoapsisRadius) ? o.Elements.ApoapsisRadius : here.Radius);
            FocusOn(session, here.Name); _goal = Math.Clamp(wide * 3.4, here.Radius * 3.2, 1e13); if (!_framed) { _framed = true; Camera.Distance = _goal; }
        }
        if (there is null && here.IsCentre || there == here && here.IsCentre) { FocusOn(session, here.Name); _goal = Math.Clamp((session.Vessel.AbsolutePosition(session.Clock.CurrentSeconds) - here.AbsolutePosition(session.Clock.CurrentSeconds)).Length * 3.4, here.Radius * 3.2, 1e13); if (!_framed) { _framed = true; Camera.Distance = _goal; } }
        if (there is null || there == here) return;
        var line = new HashSet<CelestialBody>(); for (var b = here; b is not null; b = b.Parent) line.Add(b); var end = there; double reach = 0;
        for (var b = there; b is not null && !line.Contains(b); b = b.Parent) end = b; var centre = line.Contains(there) ? there : end.Parent!;
        for (var b = here; b is not null && b != centre; b = b.Parent) if (b.Parent == centre) reach = b.Orbit!.Value.SemiMajorAxis; if (end != centre) reach = Math.Max(reach, end.Orbit!.Value.ApoapsisRadius);
        FocusOn(session, centre.Name); _goal = Math.Clamp(reach * 3.4, centre.Radius * 3.2, 1e13); if (!_framed) { _framed = true; Camera.Distance = _goal; }
    }

    private void DrawTrip(FlightSession session, FlightHud hud, double now)
    {
        if (_tripOf != session) { _tripOf = session; _desk.Go(null); _chosen = double.NaN; _choosing = true; _askedFrom = null; }
        EndMeeting(session);
        // The view goes along: once a world takes hold, that is where the next step is flown.
        string around = session.Vessel.Parent.Name; if (_around is not null && _around != around && around == _desk.Destination) { FocusOn(session, around); _goal = session.Vessel.Parent.Radius * 9; }
        if (_around is not null && _around != around && _desk.Plan?.Swing is { } pass) { if (pass.By == around) ShowPass(session, pass); else if (pass.By == _around) FocusOn(session, around); } _around = around;
        if (hud.DrawerOpen) _tripOpen = false;
        hud.MapSide = _tripOpen ? TripWidth : 0; if (_tripOpen || _desk.Preparing) { _desk.Due = DueAt(_desk.Destination); _desk.Beyond = Career?.Beyond; _desk.Abroad = Abroad; _desk.Update(session); }
        var min = new Vector2(14, hud.SideTop);
        if (!_tripOpen)
        {
            if (hud.DrawerOpen || !hud.Visible) return;
            Kit.BeginArea("trip-open", min, new(140, 32)); ImGui.SetCursorScreenPos(min);
            if (Kit.Button("Plan a trip", new(140, 30), tip: $"Pick a world and see when to leave and what it takes ({services.Keys.NameOf(GameAction.PlanTrip)})")) ShowTrip(true);
            Kit.EndPanel(); hud.MapButtons = DrawStrayButton(min + new Vector2(0, 38)); return;
        }
        float room = hud.MapSideBottom - min.Y, height = Math.Clamp(_tripHeight, 90, Math.Max(200, room));
        var canvas = Kit.BeginPanel("trip", min, new(TripWidth, height)); float x = min.X + 14, w = TripWidth - 28;
        bool list = _choosing || _desk.Destination is null, byWay = !_choosing && Career?.Visiting is not null; list &= !byWay; string title = byWay ? $"By way of {Career!.Visiting!.Value.Name}" : list ? "Where to?" : $"{session.Vessel.Parent.Name} → {_desk.Destination}";
        if (byWay) { } else if (!list && _desk.Destination == session.Vessel.Parent.Name) title = _desk.Destination!; else if (!list && _desk.Plan?.Meeting is not null) title = $"Meet {_desk.Destination}";
        canvas.Text(Fonts.Number, new(x, min.Y + 21), Fonts.Number.Fit(title, w - 96), Theme.Color(Theme.Text), new(0, .5f));
        if (Kit.Hit("trip-close", new(min.X + TripWidth - 32, min.Y + 10), new(22, 22), out _, out float glow, "Close")) _tripOpen = false;
        Icons.Draw(canvas, Icon.Close, new(min.X + TripWidth - 21, min.Y + 21), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));
        if (_desk.Destination is not null)
        {
            ImGui.SetCursorScreenPos(new(min.X + TripWidth - 98, min.Y + 9));
            if (Kit.Button(list ? "Back##trip" : "Change", new(62, 24), ButtonKind.Quiet)) { _choosing = !_choosing; _askedFrom = null; }
        }
        ImGui.SetCursorScreenPos(new(min.X + 2, min.Y + 40)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        ImGui.BeginChild("trip-body", new(TripWidth - 4, height - 48)); var inner = Canvas.Window; Ui.Focus.Region(); int first = Ui.Focus.Mark(); var top = ImGui.GetCursorScreenPos(); top.X = x; float began = top.Y;
        // Somebody who is going nowhere in particular sees first what there is, and then where else to go.
        if (list && _desk.Destination is null && Career?.Strays.Offers.Count > 0) { top.Y = DrawStrays(inner, session, hud, new(x, top.Y - 4), w, now, true) + 12; inner.Rule(new(x, top.Y - 4), w, Theme.Color(Theme.Line)); }
        float end = byWay ? DrawVisit(inner, session, hud, top, w, now) : list ? DrawPlaces(inner, session, top, w) : DrawPlan(inner, session, hud, top, w, now);
        if (!byWay && !list) end = DrawStrays(inner, session, hud, new(x, end), w, now);
        ImGui.SetCursorScreenPos(new(x, end)); ImGui.Dummy(new(1, 1)); _tripHeight = end - began + 50; Lead("trip", first); ImGui.EndChild(); ImGui.PopStyleVar(2); Kit.EndPanel();
    }

    private double? DueAt(string? name) { foreach (var w in Wanted) if (w.Body == name) return w.Due; return null; }

    // ---- where to -------------------------------------------------------

    private void ListPlaces(FlightSession session)
    {
        var here = session.Vessel.Parent; if (_askedFrom == here.Name) return; _askedFrom = here.Name; _places.Clear();
        var costs = here.IsCentre ? [] : TransferEstimates.From(session.System, here, TransferEstimates.LowOrbitRadius(here) - here.Radius, session.Clock.CurrentSeconds).ToDictionary(c => c.Body, c => c.Total);
        string home = HomeOf(session); if (Career?.Beyond is { } star) _places.Add(new(star.Name, $"Another star, {star.LightYears:0.0} light years", double.NaN));
        int Rank(CelestialBody b) => b.Name == home ? 0 : Wanted.Any(w => w.Body == b.Name) ? 1 : b.Parent == here ? 2 : b.Parent == here.Parent ? 3 : 4;
        foreach (var body in session.System.Bodies.Where(b => !b.IsCentre && b != here && (b.Orbit is { IsHyperbolic: false } || Passage.IsPassing(b))).OrderBy(Rank).ThenBy(b => costs.GetValueOrDefault(b.Name, 1e9)))
        {
            string about = body.Name == home ? "Home" : Wanted.FirstOrDefault(w => w.Body == body.Name) is { Mission: { } mission } ? mission : Passage.IsPassing(body) ? "Comes by once" : body.Parent!.IsCentre ? body.Centre == here.Centre ? "Planet" : $"Planet of {body.Centre.Name}" : $"Moon of {body.Parent.Name}";
            _places.Add(new(body.Name, about, Passage.IsPassing(body) ? double.NaN : costs.GetValueOrDefault(body.Name, double.NaN)));
        }
    }

    private float DrawPlaces(Canvas canvas, FlightSession session, Vector2 at, float w)
    {
        ListPlaces(session); float y = at.Y; double have = session.DeltaVForBurn;
        y = DrawNeighbours(canvas, session, new(at.X, y), w);
        y = Wrapped(canvas, new(at.X, y), w, $"Rough cost from low orbit to low orbit. You have {Format.DeltaV(have)}.", Theme.Dim) + 6;
        foreach (var place in _places)
        {
            var min = new Vector2(at.X - 8, y); bool wanted = Wanted.Any(m => m.Body == place.Name); var ink = place.Cost <= have ? Theme.Good : double.IsNaN(place.Cost) ? Theme.Faint : Theme.Warning;
            if (Kit.Hit("to-" + place.Name, min, new(w + 16, 30), out _, out float glow, wanted ? $"For: {place.About}" : null)) TravelTo(session, place.Name);
            if (glow > 0) canvas.Fill(min, min + new Vector2(w + 16, 30), Theme.Color(Theme.Raised, glow), 4);
            if (place.Name == Career?.Beyond?.Name) { Star(canvas, new(at.X + 4, y + 15), Theme.Guide, 6.5f); wanted = true; } else canvas.Disc(new(at.X + 4, y + 15), 3.5f, Theme.Color(ink)); float cost = double.IsNaN(place.Cost) ? 0 : 82;
            float name = canvas.Text(Fonts.Strong, new(at.X + 18, y + 15), place.Name, Theme.Color(Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, new(name + 10, y + 15), Fonts.Small.Fit(place.About, at.X + w - cost - name - 14), Theme.Color(wanted ? Theme.Accent : Theme.Dim), new(0, .5f));
            if (cost > 0) canvas.Text(Fonts.Small, new(at.X + w, y + 15), "~" + Format.DeltaV(Math.Round(place.Cost / 10) * 10), Theme.Color(Theme.Dim), new(1, .5f)); y += 31;
        }
        return y;
    }

    // ---- the trip -------------------------------------------------------

    private float DrawPlan(Canvas canvas, FlightSession session, FlightHud hud, Vector2 at, float w, double now)
    {
        float x = at.X, y = at.Y; var calendar = hud.CalendarOf(session);
        if (_desk.Plan is not { } plan)
        {
            if (_desk.Problem is { } trouble) return Wrapped(canvas, at, w, trouble, Theme.Warning);
            canvas.Text(Fonts.Body, at, "Going through the dates ahead...", Theme.Color(Theme.Text)); Bar(canvas, new(x, y + 24), w, _desk.Progress); ImGui.SetCursorScreenPos(new(x, y + 36));
            if (Kit.Button("Stop looking", new(110, 26), ButtonKind.Quiet)) { _desk.Go(null); _choosing = true; _askedFrom = null; }
            return y + 66;
        }
        if (_desk.Searching) Bar(canvas, new(x, y - 3), w, _desk.Progress);
        bool shielded = session.Active.Loadout.AblatorKg > 0;
        if (plan.Air && plan.Swing is null && plan.Step != TripStep.Arrived && !plan.Falls && plan.GoneAhead is null)
        {
            ImGui.SetCursorScreenPos(new(x, y)); int way = Kit.Segmented("arrive", ["Stop with the engine", "Stop in the air"], (int)_desk.Arrival, w, 26); y += 33;
            if (way != (int)_desk.Arrival) { _desk.Go(plan.To, (TripArrival)way); return y; }
            if (_desk.Arrival == TripArrival.Air && !shielded) y = Wrapped(canvas, new(x, y), w, "There is no heat shield on this craft. The air will not be kind to it.", Theme.Danger) + 4;
        }
        if (plan.Problem is { } problem)
        {
            y = Wrapped(canvas, new(x, y), w, problem, Theme.Warning); if (plan.Meeting is not { } apart || apart.Body == plan.From) return y;
            ImGui.SetCursorScreenPos(new(x, y + 8)); if (Kit.Button($"Travel to {apart.Body}", new(w, 32), ButtonKind.Primary)) TravelTo(session, apart.Body); return y + 41;
        }

        var node = session.Plan.Next; bool set = node is not null && _desk.Placed is not null;
        var option = Chosen(session, plan); bool dates = plan.Options.Count > 1;
        var (heading, text) = set ? BurnWords(session, plan, option, node!, calendar, now) : plan.Meeting is null ? SwingWords(session, plan, calendar, now) ?? HalfWords(session, plan, calendar, now) ?? Words(plan, calendar, now) : MeetingWords(plan, calendar, now);
        canvas.Text(Fonts.Strong, new(x, y + 8), heading, Theme.Color(Theme.Accent), new(0, .5f)); y = Wrapped(canvas, new(x, y + 20), w, text, Theme.Text) + 8;
        if (!set && dates && plan.Swing?.Star is null) { y = DrawChart(canvas, session, plan, option, new(x, y), w, now); y = DrawDates(canvas, session, plan, option, calendar, new(x, y), w, now); } else if (!set && dates) y = DrawRoads(canvas, session, plan, option, calendar, new(x, y), w, now);
        if (!set && option is not null && plan.Step != TripStep.Arrived && !Spent(session, plan) && !(plan.GoneAhead is not null && plan.Step == TripStep.Coast) && (plan.Arrival != TripArrival.Pass || plan.Route.Count > 0)) y = DrawPurse(canvas, session, plan, option, calendar, new(x, y), w);
        return DrawTripActions(session, plan, option, new(x, y + 2), w, now, set);
    }

    /// <summary>The date picked, found again by its time after every new search; at first the soonest that takes the craft as far as any.</summary>
    private TripOption? Chosen(FlightSession session, TripPlan plan)
    {
        if (plan.Options.Count == 0) return null;
        if (!double.IsNaN(_chosen) && plan.Options.MinBy(o => Math.Abs(o.DepartureSeconds - _chosen)) is { } near) return near;
        if (plan.Meeting is not null) return BestWay(plan);
        double have = session.DeltaVForBurn; return plan.Options.OrderByDescending(o => TripAdvice.Reach(plan, o, have)).ThenBy(o => o.DepartureSeconds).First();
    }

    private static (string Heading, string Text) Words(TripPlan plan, Calendar calendar, double now)
    {
        string next = plan.Route.Count > 0 ? plan.Route[0].To : plan.To; bool season = plan.Options.Any(o => o.Window is not null);
        string soon = plan.Options.Count > 0 ? calendar.Duration(plan.Options[0].DepartureSeconds - now) : "";
        string passing = plan.PassAltitude switch { null => $"you will miss {next}", < 0 => $"you will hit {next}", { } p => $"you will pass {next} {Format.Distance(p)} up" };
        const string Dips = "Both worlds keep moving, so the trip is only cheap now and then. Every dip below is a good time to leave.";
        if (plan.Arrival == TripArrival.Pass && PassingWords(plan, calendar, now) is { } words) return words;
        return plan.Step switch
        {
            TripStep.Launch => ("First, get into orbit", $"That takes about {Format.DeltaV(plan.AscentDeltaV)} from {plan.From}. " + (season ? "The dates below are for afterwards." : $"From there {plan.To} is one burn away.")),
            TripStep.Settle => ("Round off this orbit", "It is too long and thin to leave from. One burn makes it round, and then the way is open."),
            TripStep.Leave when season => ("Pick a date", Dips),
            TripStep.Leave => ("Any time will do", $"{next} is close enough that there is no season to wait for. The next good moment to burn is in {soon}."),
            TripStep.Coast when plan.PassAltitude is null => ($"On the way out", $"{plan.From} still has hold of you. The course to {plan.To} can be set once you are clear of it."),
            TripStep.Coast => ("On course", $"Leave it alone and {passing}, which is where you want to be."),
            TripStep.Correct => ("Steer a little", $"As things stand {passing}. {Format.Distance(plan.WantedAltitude)} would be right. The sooner you push, the less it takes."),
            TripStep.Stop => ("Slow down, or fly on past", $"The lowest point is {Format.Distance(plan.PassAltitude ?? plan.WantedAltitude)} up. Burn against your motion there and {plan.To} will keep you."),
            _ => ($"You are at {plan.To}", double.IsNaN(plan.LandingDeltaV) ? "There is no ground to land on, but the view is good." : $"Getting down to the ground takes about {Format.DeltaV(plan.LandingDeltaV)}."),
        };
    }

    /// <summary>For something that came apart on the way in: one half has the shield, the other the engine. And for whatever cannot push at all.</summary>
    private static (string Heading, string Text)? HalfWords(FlightSession session, TripPlan plan, Calendar calendar, double now)
    {
        string soon = calendar.Duration((plan.NextSeconds ?? now) - now), low = Format.Distance(Math.Max(0, plan.PassAltitude ?? 0)); double top = session.Vessel.Parent.Atmosphere?.TopAltitude ?? 0;
        if (plan.GoneAhead is { } first) return plan.Step == TripStep.Correct ? ("Stay out of the air", $"{first} goes down first. It has the shield and you have not. Pass {Format.Distance(plan.WantedAltitude)} up and a little later, so that there is time to land it and come back.")
            : ("You will come past later", $"You pass {low} up in {soon}, when {first} is on the ground. Go down with that one first.");
        if (plan.SteerFirst is { } other) return ("Steer the other one first", $"{other} is on the same way down and has no heat shield. Steer it clear of the air now. Then come back and land this one.");
        if (plan.Step == TripStep.Correct && plan.Burn is not null && session.DeltaVForBurn < 1)
            return ("Nothing left to steer with", $"As things stand {(plan.PassAltitude is not { } pass ? $"you miss {plan.To}" : pass < 0 ? $"you hit {plan.To}" : $"you pass {plan.To} {low} up")}, and that cannot be changed any more. Another one can be sent.");
        return !plan.Falls ? null : plan.PassAltitude < top ? ("It comes down by itself", $"There is no engine here, and none is needed. The lowest point of the way in is {low} up, in {soon}. The air does the rest.")
            : ("Nothing to push with", $"It will pass {plan.To} {low} up in {soon} and carry on. Nothing on this craft can change that.");
    }

    /// <summary>For something that comes by once. Null where nothing is different about it.</summary>
    private static (string Heading, string Text)? PassingWords(TripPlan plan, Calendar calendar, double now)
    {
        string near = Format.Distance(Math.Abs(plan.PassAltitude ?? plan.WantedAltitude)), speed = $"{Format.Speed(plan.PassSpeed)} m/s";
        string by = plan.ArriveBy is not { } last ? "" : plan.TooLateForTheJob ? $" The job wanted it sooner, and that can no longer be done. The last day of all is {calendar.Day(last)}."
            : plan.Until is { } end && end.Seconds - last < 2 * TripPlanner.InHand ? $" Be there by {calendar.Day(last)}. After that it runs into {end.World}, and no course holds."
            : $" Be there by {calendar.Day(last)}, or the job is over.";
        return plan.Step switch
        {
            TripStep.Leave => ("Stand in its way", $"This one comes by once. It does not stop, and at that speed neither can you: you will have a few minutes beside it.{by}"),
            TripStep.Coast when plan.Route.Count == 0 => ("Here it comes", $"Closest in {calendar.Duration((plan.NextSeconds ?? now) - now)}, {near} away, at {speed}. Whatever you came to measure, measure it now."),
            TripStep.Arrived => ("There it goes", $"{near} was as close as it got. It is on its way out, and so are you."),
            _ => null,
        };
    }

    private (string Heading, string Text) BurnWords(FlightSession session, TripPlan plan, TripOption? option, PlannedManeuver node, Calendar calendar, double now)
    {
        double at = session.Clock.ToSeconds(new(node.Tick)); string size = Format.DeltaV(node.Burn?.Remaining.Length ?? node.DeltaVPnr.Length), leads = "";
        if (plan.Swing is { } swing) leads = SwingLeads(session, plan, swing, option, at);
        else if (plan.Route.Any(h => h.Kind == TripHopKind.Across)) leads = $" How high it passes {plan.To} is settled on the way, with a small push.";
        else if (Arrival(plan.To) is { } leg) leads = leg.Leg.Elements.PeriapsisRadius - leg.Body.Radius is var up and > 0 ? $" It passes {leg.Body.Name} {Format.Distance(up)} up." : $" As it stands it hits {leg.Body.Name}.";
        if (plan.Meeting is not null && _approach is { } near && near.TimeSeconds > at + 5) leads = $" It brings you to {Format.Distance(near.Distance)} from {plan.To}.";
        return at > now ? ("The burn is set", $"{size}, in {calendar.Duration(at - now)}.{leads} Open the throttle when the clock runs out.") : ("Burn now", $"{size} to go.{leads}");
    }

    private float DrawTripActions(FlightSession session, TripPlan plan, TripOption? option, Vector2 at, float w, double now, bool set)
    {
        float y = at.Y; if (_desk.Problem is { } trouble) y = Wrapped(ImGuiCanvas, new(at.X, y), w, trouble, Theme.Warning) + 6;
        if (plan.Swing is { By: { } passed, Wanted: not null } swing && session.Vessel.Parent.Name != passed)
        {
            ImGui.SetCursorScreenPos(new(at.X, y)); bool near = Focus == passed;
            if (Kit.Button(near ? "Look at the whole way" : "Look at the pass", new(w, 28), ButtonKind.Quiet)) { if (near) ShowWay(session, session.Vessel.Parent.Name); else ShowPass(session, swing); } y += 34;
        }
        ImGui.SetCursorScreenPos(new(at.X, y)); var wide = new Vector2(w, 32); if (!set && plan.Step == TripStep.Correct && Spent(session, plan)) return y;
        if (set)
        {
            if (Kit.Button("Drop it", new(82, 32))) session.Plan.Clear();
            ImGui.SetCursorScreenPos(new(at.X + 90, y));
            if (Kit.Button("Warp to the burn", new(w - 90, 32), ButtonKind.Primary, session.CanWarpToBurn, FlightHud.BurnTip)) session.WarpToBurn();
            return y + 33;
        }
        if (_desk.Preparing) { Kit.Button("Working it out...", wide, enabled: false); return y + 33; }
        bool moving = _desk.Outdated; string home = HomeOf(session);
        switch (plan.Step)
        {
            case TripStep.Launch when plan.Meeting?.Heading is not null && plan.NextSeconds - now > 600:
                if (Kit.Button("Warp to that time", wide, ButtonKind.Primary, tip: "Stops five minutes before")) session.WarpTo(plan.NextSeconds!.Value - 300);
                break;
            case TripStep.Launch: return y;
            case TripStep.Arrived when plan.Meeting is not null:
                if (Kit.Button("Take it from here", wide, ButtonKind.Primary, tip: "Leaves the map, turns the thrusters on and faces the port")) TakeOver?.Invoke();
                break;
            case TripStep.Coast when (plan.SteerFirst ?? plan.GoneAhead) is { } other:
                if (Kit.Button($"Go to {Fonts.Body.Fit(other, w - 80)}", wide, ButtonKind.Primary, tip: "Takes the controls of the other one")) session.SwitchTo(other);
                break;
            case TripStep.Coast:
                if (plan.NextSeconds is not { } next) return y;
                if (Kit.Button("Warp ahead", wide, ButtonKind.Primary, next - now > 5, "Stops where something changes")) session.WarpTo(next + .1);
                break;
            case TripStep.Arrived when plan.Swing?.Star is { } star:
                if (LetGo is not { } go) return y;
                if (Kit.Button("Let it go", wide, ButtonKind.Primary, tip: $"There is nothing left to steer. This flight ends here, on its way to {star.Name}.")) go();
                break;
            case TripStep.Arrived:
                if (plan.To == home || home == "") return y;
                if (Kit.Button("Plan the way home", wide, ButtonKind.Primary)) TravelTo(session, home);
                break;
            default:
                string label = plan.Step switch { TripStep.Correct => "Set the correction", TripStep.Stop => "Set the braking burn", TripStep.Approach => "Set the push", _ => "Set the burn" };
                if (Kit.Button(label, wide, ButtonKind.Primary, !moving && (plan.Burn is not null || option is not null), moving ? "Wait until the engine stops" : "Puts it into your flight plan. You fly it.")) _desk.Accept(session, option);
                break;
        }
        return y + 33;
    }
    /// <summary>There is nothing left that could push, so neither what a push costs nor a way to set one is worth showing.</summary>
    private static bool Spent(FlightSession session, TripPlan plan) => plan.Falls || plan.Step == TripStep.Correct && session.DeltaVForBurn < 1;
    private static Canvas ImGuiCanvas => Canvas.Window;

    // ---- dates ----------------------------------------------------------

    /// <summary>Cost against the date of leaving. Its dips are the windows; below the line is what the craft can do.</summary>
    private float DrawChart(Canvas canvas, FlightSession session, TripPlan plan, TripOption? option, Vector2 at, float w, double now)
    {
        const float height = 58; var costs = plan.Costs; if (costs.Count < 8) return at.Y; double from = costs[0].DepartureSeconds, span = costs[^1].DepartureSeconds - from;
        double least = costs.Min(c => c.DeltaV), most = least * 2.6, floor = least * .8, have = session.DeltaVForBurn - TripPlanner.Reserve - plan.AscentDeltaV;
        Vector2 Spot(double t, double v) => new(at.X + (float)((t - from) / span) * w, at.Y + height - 3 - (float)Math.Clamp((v - floor) / (most - floor), 0, 1) * (height - 8));
        canvas.Fill(at, at + new Vector2(w, height), Theme.Color(new Vector4(.03f, .046f, .075f, .7f)), 3); Span<Vector2> line = new Vector2[costs.Count]; bool whole = plan.Route.Count == 1 && plan.Arrival != TripArrival.Air;
        for (int i = 0; i < costs.Count; i++)
        {
            line[i] = Spot(costs[i].DepartureSeconds, costs[i].DeltaV); bool able = whole && costs[i].DeltaV <= have; float right = i + 1 < costs.Count ? Spot(costs[i + 1].DepartureSeconds, least).X : at.X + w;
            canvas.Fill(line[i], new(right, at.Y + height - 1), Theme.Color(able ? Theme.Good : Theme.Dim, able ? .3f : .13f));
        }
        canvas.Path(line, Theme.Color(Theme.Text, .8f), 1.3f);
        if (whole && have > floor && have < most) { float y = Spot(from, have).Y; canvas.Rule(new(at.X, y), w, Theme.Color(Theme.Good, .6f)); canvas.TextOver(Fonts.Label, new(at.X + ClearOf(line, y - 6, at.X, w), y - 2), "you have", Theme.Color(Theme.Good), new(.5f, 1)); }
        foreach (var o in plan.Options)
        {
            var spot = Spot(o.DepartureSeconds, o.Window?.TotalDeltaV ?? least); bool on = o == option; canvas.Disc(spot, on ? 5 : 3.2f, Theme.Color(on ? Theme.Accent : ReachColor(plan, o, session)));
        }
        if (Kit.Hit("dates", at, new(w, height), out bool over, out _, slides: true) && !Ui.Focus.Shown && plan.Options.MinBy(o => Math.Abs(Spot(o.DepartureSeconds, 0).X - ImGui.GetIO().MousePos.X)) is { } picked) _chosen = picked.DepartureSeconds;
        if (Ui.Focus.Slide(ImGui.GetItemID()) is var step and not 0)
        { var days = plan.Options.OrderBy(o => o.DepartureSeconds).ToList(); _chosen = days[Math.Clamp(days.FindIndex(o => o == option) + step, 0, days.Count - 1)].DepartureSeconds; }
        if (over)
        {
            double when = from + span * Math.Clamp(((Ui.Focus.Shown ? Spot(option.DepartureSeconds, 0).X : ImGui.GetIO().MousePos.X) - at.X) / w, 0, 1); var c = costs.MinBy(k => Math.Abs(k.DepartureSeconds - when));
            Kit.Tooltip(double.IsFinite(c.DeltaV) ? $"{Format.DeltaV(c.DeltaV)} to get there{(plan.Arrival == TripArrival.Pass ? "" : " and stop")}" : "No way there", Capital(_hud!.CalendarOf(session).Day(c.DepartureSeconds)));
        }
        return at.Y + height + 5;
    }

    /// <summary>Where along the chart a small label at one height is furthest from the curve.</summary>
    private static float ClearOf(ReadOnlySpan<Vector2> line, float height, float left, float width)
    {
        float best = 0, at = width - 28;
        for (float x = 28; x <= width - 28; x += 6)
        {
            float room = 99;
            for (int i = 1; i < line.Length; i++)
            {
                var (a, b) = (line[i - 1], line[i]); if (Math.Abs(b.X - left - x) > 28) continue;
                room = Math.Min(room, a.Y < height != b.Y < height ? 0 : Math.Min(Math.Abs(a.Y - height), Math.Abs(b.Y - height)));
            }
            if (room > best) { best = room; at = x; }
        }
        return at;
    }

    private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    private static Vector4 ReachColor(TripPlan plan, TripOption option, FlightSession session) => TripAdvice.Reach(plan, option, session.DeltaVForBurn) switch
    { TripReach.ThereAndBack => Theme.Good, TripReach.OneWay when plan.Arrival == TripArrival.Pass || plan.Swing is not null || plan.Abroad => Theme.Good, TripReach.OneWay => Theme.Warning, TripReach.PassBy => new(1, .6f, .3f, 1), _ => Theme.Danger };

    /// <summary>What a window says of the sky. The angle of the burn belongs to an orbit round the planet; from one of its moons it means nothing.</summary>
    internal static string WindowWords(TransferWindow k, string from) => $"Phase angle {k.PhaseAngle:0}°, "
        + (k.From == from ? $"burn {k.EjectionAngle:0}° round from the way {from} travels, " : "") + $"arrives at {Format.Speed(k.ArrivalSpeed)} m/s.";

    private float DrawDates(Canvas canvas, FlightSession session, TripPlan plan, TripOption? option, Calendar calendar, Vector2 at, float w, double now)
    {
        float y = at.Y, flight = at.X + w - 132, leave = at.X + w - 62, stop = at.X + w; uint faint = Theme.Color(Theme.Dim);
        void Head(float right, string text) => canvas.Text(Fonts.Small, new(right, y + 7), text, faint, new(1, .5f));
        canvas.Text(Fonts.Small, new(at.X + 16, y + 7), plan.Meeting is null ? "Leave" : "Leave in", faint, new(0, .5f)); Head(flight, "Takes"); Head(leave, "Go, m/s"); bool passing = plan.Arrival == TripArrival.Pass; Head(stop, passing ? "Past, km/s" : "Stop, m/s"); y += 17;
        foreach (var o in plan.Options.Take(4))
        {
            var min = new Vector2(at.X - 8, y); bool on = o == option; string tip = $"In {calendar.Duration(o.DepartureSeconds - now)}. Arrives {calendar.Day(o.ArrivalSeconds)}.";
            if (o.Window is { } k) tip += "\n" + WindowWords(k, plan.From);
            if (Kit.Hit($"date{o.DepartureSeconds:0}", min, new(w + 16, 23), out _, out float glow, tip)) _chosen = o.DepartureSeconds;
            if (on || glow > 0) canvas.Fill(min, min + new Vector2(w + 16, 23), Theme.Color(Theme.Raised, on ? 1 : glow * .7f), 4);
            canvas.Disc(new(at.X + 4, y + 11.5f), 3.5f, Theme.Color(ReachColor(plan, o, session))); uint ink = Theme.Color(on ? Theme.Text : Theme.Dim);
            canvas.Text(Fonts.Strong, new(at.X + 16, y + 11.5f), plan.Meeting is null ? Capital(calendar.Day(o.DepartureSeconds)) : calendar.Duration(o.DepartureSeconds - now), ink, new(0, .5f));
            canvas.Text(Fonts.Small, new(flight, y + 11.5f), calendar.Duration(o.FlightSeconds), ink, new(1, .5f)); canvas.Text(Fonts.Small, new(leave, y + 11.5f), o.LeaveDeltaV.ToString("N0"), ink, new(1, .5f));
            canvas.Text(Fonts.Small, new(stop, y + 11.5f), _desk.Arrival == TripArrival.Air ? "air" : passing ? ((o.Window?.ArrivalSpeed ?? 0) / 1000).ToString("N1") : o.StopDeltaV.ToString("N0"), ink, new(1, .5f)); y += 24;
        }
        return y + 6;
    }

    // ---- what it costs --------------------------------------------------

    /// <summary>The whole trip as one bar against what the craft has, and in words underneath.</summary>
    private float DrawPurse(Canvas canvas, FlightSession session, TripPlan plan, TripOption option, Calendar calendar, Vector2 at, float w)
    {
        var (go, one, both) = TripAdvice.Needs(plan, option); double have = session.DeltaVForBurn, all = double.IsNaN(both) ? one : both, scale = Math.Max(all, have) * 1.02; float y = at.Y, x = at.X;
        var judged = TripAdvice.Judge(plan, option, TripCraft.Of(session), calendar);
        if (all > 1)
        {
            float Along(double v) => x + (float)(v / scale) * w; const float thick = 9;
            canvas.Fill(new(x, y), new(x + w, y + thick), Theme.Color(new Vector4(.45f, .6f, .75f, .12f)), 2);
            void Part(double a, double b, Vector4 color, string tip, string id)
            {
                float l = Along(a), r = Along(b); if (r - l < 1.5f) return; canvas.Fill(new(l, y), new(r - 1.5f, y + thick), Theme.Color(color, b <= have ? .95f : .45f), 1.5f);
                Kit.Hit(id, new(l, y - 3), new(r - l, thick + 6), out _, out _, tip, true);
            }
            Part(0, go, Theme.Plan, $"Leaving: {Format.DeltaV(go)}" + (plan.Meeting is null && plan.Step is (TripStep.Leave or TripStep.Launch) ? $", {TripPlanner.Reserve:0} of it kept back for steering" : "") + (plan.AscentDeltaV > 0 ? $", of which {Format.DeltaV(plan.AscentDeltaV)} is the climb to orbit" : ""), "purse-go"); Part(go, one, Theme.Encounter, $"Stopping: {Format.DeltaV(one - go)}", "purse-stop");
            Part(one, all, Theme.Orbit, $"Coming home: {Format.DeltaV(all - one)}", "purse-home"); float mark = Along(have); canvas.Fill(new(mark - 1, y - 4), new(mark + 1, y + thick + 4), Theme.Color(Theme.Text)); y += thick + 11;
            float lx = x; void Legend(string name, double v, Vector4 color) { if (v < 1) return; canvas.Fill(new(lx, y - 3), new(lx + 6, y + 3), Theme.Color(color), 1); lx = canvas.Text(Fonts.Small, new(lx + 10, y), $"{name} {v:N0}", Theme.Color(Theme.Dim), new(0, .5f)) + 12; }
            Legend("Go", go, Theme.Plan); Legend("Stop", one - go, Theme.Encounter); Legend("Home", all - one, Theme.Orbit); canvas.Text(Fonts.Small, new(x + w, y), $"You have {have:N0}", Theme.Color(Theme.Text), new(1, .5f)); y += 13;
        }
        y = Wrapped(canvas, new(x, y), w, judged.Verdict, ReachColor(plan, option, session)) + 2;
        foreach (string help in judged.Help) { canvas.Disc(new(x + 3, y + 8), 1.6f, Theme.Color(Theme.Dim)); y = Wrapped(canvas, new(x + 12, y), w - 12, help, Theme.Dim) + 1; }
        return y + 5;
    }

    private static float Wrapped(Canvas canvas, Vector2 at, float width, string text, Vector4 color)
    { float y = at.Y; foreach (string line in Fonts.Small.Wrap(text, width)) { canvas.Text(Fonts.Small, new(at.X, y + 8), line, Theme.Color(color), new(0, .5f)); y += 16; } return y; }
    private static void Bar(Canvas canvas, Vector2 at, float width, double done)
    { canvas.Fill(at, at + new Vector2(width, 3), Theme.Color(new Vector4(.45f, .6f, .75f, .16f)), 1.5f); canvas.Fill(at, at + new Vector2(Math.Max(3, width * (float)Math.Clamp(done, 0, 1)), 3), Theme.Color(Theme.Accent), 1.5f); }

    // ---- the target -----------------------------------------------------

    /// <summary>How the craft's orbit and the target's lie to each other: what a pilot has to change to get there.</summary>
    private void DrawTargetPanel(FlightSession session, FlightHud hud, double now)
    {
        if (!hud.Visible || hud.MapPanelsBottom is not { } floor || session.TargetInfo is not { } target || target.Body == session.Vessel.Parent) return; var calendar = hud.CalendarOf(session); var rows = new List<(string Label, string Value, Vector4? Color)> { ("Distance", Format.Distance(target.Distance), null) };
        if (target.Parent == session.Vessel.Parent && target.Orbit is { } its && session.Telemetry.Orbit is { } o)
            rows.Add(("Tilt between orbits", Format.Degrees(Math.Acos(Math.Clamp(Engine.Core.Vec3d.Dot(Normal(o.Elements), Normal(its)), -1, 1))), null));
        if (Arrival(target.Name) is { } leg)
        {
            double low = leg.Leg.Elements.PeriapsisRadius - leg.Body.Radius, air = leg.Body.AtmosphereTopRadius - leg.Body.Radius, start = session.Clock.ToSeconds(new(leg.StartTick));
            rows.Add(("Passes it at", low < 0 ? "Hits the ground" : Format.Distance(low), low < 0 ? Theme.Danger : low < air ? Theme.Warning : Theme.Encounter)); rows.Add(("Arrives in", calendar.Duration(start - now), null));
        }
        else if (_approach is { } a)
        {
            rows.Add(("Nearest", Format.Distance(a.Distance), Theme.Target)); rows.Add(("That is in", calendar.Duration(a.TimeSeconds - now), null)); rows.Add(("Speed past it", $"{Format.Speed(a.RelativeSpeed)} m/s", null));
        }
        var size = new Vector2(232, 38 + rows.Count * 20); var min = new Vector2(ImGui.GetIO().DisplaySize.X - 14 - size.X, floor - 10 - size.Y); hud.MapStackTop = min.Y; var canvas = Kit.BeginPanel("map-target", min, size); float x = min.X + 14, y = min.Y + 32;
        Icons.Draw(canvas, Icon.Target, new(x + 7, min.Y + 16), 7, Theme.Color(Theme.Target)); canvas.Text(Fonts.Strong, new(x + 22, min.Y + 16), Fonts.Strong.Fit(target.Name, 170), Theme.Color(Theme.Target), new(0, .5f));
        if (Kit.Hit("map-untarget", new(min.X + size.X - 30, min.Y + 5), new(22, 22), out _, out float glow, "Clear the target")) session.Target = null;
        Icons.Draw(canvas, Icon.Close, new(min.X + size.X - 19, min.Y + 16), 5.5f, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));
        foreach (var (label, value, color) in rows) y = Kit.Row(canvas, new(x, y), size.X - 28, label, value, color); Kit.EndPanel();
    }

    /// <summary>The stretch of the present course, burns included, that goes round a world the craft is not at yet.</summary>
    private PlannedLeg? Arrival(string name) => _plan?.Arrival(name);
}
