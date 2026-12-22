using System;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Client.Flight;

// The trip planner when the trip goes to another craft: the same panel and the same buttons, in other words.
internal sealed partial class MapView
{
    /// <summary>What to do next, for each step of a meeting.</summary>
    internal static (string Heading, string Text) MeetingWords(TripPlan plan, Calendar calendar, double now)
    {
        var m = plan.Meeting!; string who = plan.To; double degrees = m.Tilt * 180 / Math.PI;
        string until = plan.NextSeconds is { } next ? calendar.Duration(next - now) : "a moment";
        switch (plan.Step)
        {
            case TripStep.Launch when m.Heading is { } way:
                if (degrees < 2) return ("Launch when you like",
                    $"{who} goes round above the equator, so any time is as good as another. Head east, stay a little lower or higher than it, and the rest is found from up there.");
                return ("Launch into its orbit", $"{who} goes round at a slant of {degrees:0}°. Its path crosses this place in {until}: lift off a few minutes before and head for {way:0}°, or pay for the turn later.");
            case TripStep.Launch: return ("First, get into orbit", $"This path comes down again. Get both ends of it out of the air, and then look for {who}.");
            case TripStep.Settle: return ("Come back first", "This path leads away. One burn at the lowest point makes it a closed orbit.");
            case TripStep.Tilt: return ("Match its slant",
                $"The two orbits lean {degrees:0.0}° apart. Where they cross, a sideways burn of {Format.DeltaV(plan.Burn?.DeltaV ?? 0)} lays them flat on each other.");
            case TripStep.Leave when plan.Options.Count > 1: return ("Pick a way",
                "You will both be in the same place at the end of each of these. The quick way costs more; the cheap one takes more turns.");
            case TripStep.Leave: return ("Set out", $"One burn in {calendar.Duration(plan.Options[0].DepartureSeconds - now)}, and {calendar.Duration(plan.Options[0].FlightSeconds)} later you are both in the same place.");
            case TripStep.Correct: return ("Steer a little",
                $"You will pass {Format.Distance(m.Pass?.Distance ?? 0)} from it. A small push now brings that down to a stone's throw.");
            case TripStep.Stop when plan.NextSeconds - now < 90: return ("Lose the difference",
                $"You are as near as this path brings you. Take off the last {Format.DeltaV(plan.Burn?.DeltaV ?? 0)} between you, and you will hang next to it.");
            case TripStep.Stop: return ("On the way",
                $"You pass {Format.Distance(m.Pass?.Distance ?? 0)} from it in {until}, {Format.Speed(m.Pass?.RelativeSpeed ?? 0)} m/s too fast to stay. Brake there.");
            case TripStep.Approach: return ("Go closer",
                $"You are flying side by side, {Format.Distance(m.Distance)} apart. A gentle push gets you there in {until}. The thrusters will do as well as the engine.");
            default: return ("You are there", $"{who} is {Format.Distance(m.Distance)} away and going nowhere. From here it is thrusters and patience: leave the map, face its port and drift in.");
        }
    }

    /// <summary>Leaves the map for the last hundred metres.</summary>
    internal Action? TakeOver { get; set; }

    /// <summary>Craft to go to, above the list of worlds.</summary>
    private float DrawNeighbours(Canvas canvas, FlightSession session, Vector2 at, float w)
    {
        var near = Neighbours(session); if (near.Length == 0) return at.Y; float y = at.Y;
        foreach (var (name, distance) in near.Take(4))
        {
            var min = new Vector2(at.X - 8, y);
            if (Kit.Hit("meet-" + name, min, new(w + 16, 30), out _, out float glow, $"Plan how to meet {name}")) TravelTo(session, name);
            if (glow > 0) canvas.Fill(min, min + new Vector2(w + 16, 30), Theme.Color(Theme.Raised, glow), 4);
            canvas.Diamond(new(at.X + 4, y + 15), 5, Theme.Color(Theme.Target));
            float end = canvas.Text(Fonts.Strong, new(at.X + 18, y + 15), Fonts.Strong.Fit(name, w - 110), Theme.Color(Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, new(end + 10, y + 15), Fonts.Small.Fit("Craft", at.X + w - 82 - end), Theme.Color(Theme.Dim), new(0, .5f));
            canvas.Text(Fonts.Small, new(at.X + w, y + 15), Format.Distance(distance), Theme.Color(Theme.Dim), new(1, .5f)); y += 31;
        }
        canvas.Rule(new(at.X, y + 3), w, Theme.Color(Theme.Line)); return y + 10;
    }

    /// <summary>The other craft round the same world, nearest first.</summary>
    private static (string Name, double Distance)[] Neighbours(FlightSession session)
    {
        double now = session.Clock.CurrentSeconds; var here = session.Vessel.AbsolutePosition(now);
        return session.Crafts.Where(c => c != session.Active && !c.IsDebris && session.VesselOf(c).Parent == session.Vessel.Parent).Select(c =>
            (Name: c.VesselName, Distance: (session.VesselOf(c).AbsolutePosition(now) - here).Length)).OrderBy(c => c.Distance).ToArray();
    }

    /// <summary>The cheapest way that the craft can afford; between two that cost about the same, the quicker one.</summary>
    private static TripOption BestWay(TripPlan plan) =>
        plan.Options.MinBy(o => o.LeaveDeltaV + o.StopDeltaV + (o.ArrivalSeconds - plan.Options[0].DepartureSeconds) / 2000)!;

    /// <summary>The pair has become one craft, or the other one is gone: nothing is left to plan.</summary>
    private void EndMeeting(FlightSession session)
    {
        if (_desk.Destination is not { } to || !session.DockedHere.Contains(to)) return;
        _desk.Go(null); _choosing = true; _askedFrom = null; _tripOpen = false;
    }
}
