using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Flight;
using CultureInfo = System.Globalization.CultureInfo;

namespace Game.Core.World;

/// <summary>How far a craft can take a trip on what it carries.</summary>
public enum TripReach { TooFar, PassBy, OneWay, ThereAndBack }

/// <summary>The craft as far as a trip is concerned.</summary>
/// <param name="DeltaV">All it has, staging on the way, m/s.</param>
/// <param name="LastStageKg">Mass with which its last engine starts work.</param>
/// <param name="Shielded">Carries a heat shield, and so can be stopped by air.</param>
public sealed record TripCraft(double DeltaV, double LastStageKg, double ExhaustVelocity, bool Shielded)
{
    public static TripCraft Of(FlightSession flight)
    {
        ArgumentNullException.ThrowIfNull(flight); var last = flight.StagesForBurn.LastOrDefault(s => s.DeltaV > 1);
        return new(flight.DeltaVForBurn, last?.StartMassKg ?? flight.Telemetry.MassKg, last?.ExhaustVelocity ?? 0, flight.Active.Loadout.AblatorKg > 0);
    }
}

/// <param name="Spare">What is left over at that point, m/s; what is missing for the next one is in <paramref name="Missing"/>.</param>
/// <param name="Verdict">One sentence on what the craft can do.</param>
/// <param name="Help">What would let it do more; empty when nothing is lacking.</param>
public sealed record TripJudgement(TripReach Reach, double Spare, double Missing, string Verdict, IReadOnlyList<string> Help);

/// <summary>Whether a craft can afford a trip, and if not, what would change that. Plain words, honest numbers.</summary>
public static class TripAdvice
{
    /// <summary>Cost up to and including each stage of the trip: passing by, stopping, and coming home.</summary>
    public static (double PassBy, double OneWay, double Both) Needs(TripPlan plan, TripOption option)
    {
        ArgumentNullException.ThrowIfNull(plan); ArgumentNullException.ThrowIfNull(option);
        // Between worlds something is kept back for steering; a meeting is close enough that the thrusters do that.
        double reserve = plan.Meeting is null && plan.Step is (TripStep.Leave or TripStep.Launch) ? TripPlanner.Reserve : 0, go = option.LeaveDeltaV + reserve + plan.AscentDeltaV;
        double stop = go + (plan.Arrival == TripArrival.Orbit ? option.StopDeltaV : 0); return (go, stop, stop + option.HomeDeltaV + (option.HomeDeltaV > 0 ? TripPlanner.Reserve : 0));
    }

    public static TripReach Reach(TripPlan plan, TripOption option, double deltaV)
    {
        var (pass, one, both) = Needs(plan, option);
        return deltaV >= both ? TripReach.ThereAndBack : deltaV >= one ? TripReach.OneWay : deltaV >= pass ? TripReach.PassBy : TripReach.TooFar;
    }

    public static TripJudgement Judge(TripPlan plan, TripOption option, TripCraft craft, Calendar calendar)
    {
        ArgumentNullException.ThrowIfNull(craft); ArgumentNullException.ThrowIfNull(calendar);
        var (pass, one, both) = Needs(plan, option); var reach = Reach(plan, option, craft.DeltaV);
        (double have, double next) = reach switch { TripReach.ThereAndBack => (both, both), TripReach.OneWay => (one, both), TripReach.PassBy => (pass, one), _ => (0, pass) };
        double spare = craft.DeltaV - have, missing = Math.Max(0, next - craft.DeltaV); bool homeward = option.HomeDeltaV == 0;
        string verdict = reach switch
        {
            TripReach.ThereAndBack when homeward => $"Enough to get there, with {Speed(spare)} to spare.",
            TripReach.ThereAndBack => $"Enough to go there and come home, with {Speed(spare)} to spare.",
            TripReach.OneWay when plan.Swing?.Star is not null => $"Enough to get away, with {Speed(spare)} left for the other end. That is all there will be.",
            TripReach.OneWay when plan.Swing is { By: { } by } => $"Enough for {by}, with {Speed(spare)} to spare. What {plan.To} takes shows once you are past.",
            TripReach.OneWay when plan.Arrival == TripArrival.Pass => $"Enough to be there when it goes by, with {Speed(spare)} to spare. Nobody has worked out a way home.",
            TripReach.OneWay when plan.GoneAhead is not null => $"Enough for that, with {Speed(spare)} to spare.",
            TripReach.OneWay when double.IsNaN(both) => $"Enough to get there and stay, with {Speed(spare)} to spare.",
            TripReach.OneWay => $"Enough to get there and stay. Coming home as well takes {Speed(missing)} more.",
            TripReach.PassBy => $"Enough to fly past. Stopping there takes {Speed(missing)} more.",
            _ => plan.AscentDeltaV > 0 && craft.DeltaV < plan.AscentDeltaV ? $"Not enough to reach orbit from here: {Speed(plan.AscentDeltaV - craft.DeltaV)} short." : $"Not enough to get there: {Speed(missing)} short.",
        };
        var help = new List<string>(); if (!(missing > 0) || plan.Swing is not null && reach == TripReach.OneWay) return new(reach, spare, 0, verdict, help);
        // Nobody can bring anything else out there. What is left to say is what it could still do.
        if (plan.Abroad)
        {
            if (plan.Air && plan.Arrival == TripArrival.Orbit && craft.Shielded) help.Add($"Let the air at {plan.To} do the stopping.");
            else if (reach == TripReach.PassBy) help.Add("A long, thin orbit takes less than a round one. If there is enough for that, it is offered when you get there.");
            return new(reach, spare, missing, verdict, help);
        }
        var later = plan.Options.Where(o => o != option && Reach(plan, o, craft.DeltaV) > reach).OrderBy(o => o.DepartureSeconds).FirstOrDefault();
        if (later is not null)
            help.Add($"{(later.DepartureSeconds > option.DepartureSeconds ? "Wait for" : "Leave earlier, on")} {calendar.Day(later.DepartureSeconds)}: that is within reach{(Reach(plan, later, craft.DeltaV) == TripReach.ThereAndBack ? ", and so is the way home" : "")}.");
        if (plan.Air && plan.Arrival == TripArrival.Orbit && option.StopDeltaV > 60)
            help.Add(craft.Shielded ? $"Let the air at {plan.To} do the stopping. That saves about {Speed(option.StopDeltaV)}." : $"Bring a heat shield, and the air at {plan.To} can do the stopping. That saves about {Speed(option.StopDeltaV)}.");
        if (craft.ExhaustVelocity > 0 && missing < 3 * craft.ExhaustVelocity)
            help.Add($"Carry at least {Mass(craft.LastStageKg * (Math.Exp(missing / craft.ExhaustVelocity) - 1))} more propellant in the last stage, or leave weight behind.");
        else if (craft.ExhaustVelocity > 0) help.Add("This is a trip for a bigger craft: another stage, not another tank.");
        else help.Add("Nothing on this craft can push it. It needs an engine and something to burn.");
        return new(reach, spare, missing, verdict, help);
    }

    private static string Speed(double v) => string.Create(CultureInfo.InvariantCulture, $"{Math.Ceiling(v):#,0} m/s");
    private static string Mass(double kg) => kg < 1000 ? string.Create(CultureInfo.InvariantCulture, $"{Math.Ceiling(kg / 10) * 10:0} kg") : string.Create(CultureInfo.InvariantCulture, $"{Math.Ceiling(kg / 100) / 10:0.0} t");
}
