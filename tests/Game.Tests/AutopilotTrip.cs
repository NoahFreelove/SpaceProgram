using System.Linq;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Tests;

/// <summary>Travelling the way a player does: name a world, take what the trip panel offers, press its buttons.</summary>
internal sealed partial class Autopilot
{
    /// <summary>Told at every stop of a trip what the panel says there.</summary>
    internal System.Action<TripPlan>? Stopped { get; set; }

    /// <summary>Follows the trip desk from wherever the craft is until it says that it has arrived, or until only the air is left to do its work.</summary>
    /// <param name="pick">Which of the ways on offer to take; the first one that leads as far as any unless given.</param>
    internal bool Travel(TripDesk desk, string to, TripArrival arrival = TripArrival.Orbit, System.Func<TripOption, bool>? pick = null)
    {
        desk.Go(to, arrival);
        for (int steps = 0; steps < 16 && !Dead; steps++)
        {
            do Tick(); while (T.ThrustNewtons > 0); desk.Finish(flight); if (desk.Plan is not { } plan) { Journal.Add($"no plan: {desk.Problem}"); return false; }
            Journal.Add($"day {Day:0.0}: [{plan.Step}] {plan.From} to {to}{(plan.PassAltitude is { } p ? $", passing at {p / 1000:0} km (want {plan.WantedAltitude / 1000:0})" : "")} {plan.Problem ?? desk.Problem}");
            Stopped?.Invoke(plan);
            switch (plan.Step)
            {
                case TripStep.Arrived: return true;
                case TripStep.Launch: return false;
                case TripStep.Coast when plan.Route.Count == 0 && plan.Arrival != TripArrival.Pass && plan.Swing is null: return true;
                case TripStep.Coast:
                    string here = T.BodyName; if (plan.NextSeconds is not { } next || !flight.WarpTo(next + .1)) return false;
                    while (flight.WarpTarget is not null && !Dead) Tick(); for (int i = 0; i < 100 && T.BodyName == here; i++) Tick();
                    break;
                default:
                    // The first date on which the craft can do all it can do on any.
                    var best = plan.Options.OrderByDescending(o => pick?.Invoke(o) ?? true).ThenByDescending(o => TripAdvice.Reach(plan, o, T.TotalDeltaV)).ThenBy(o => o.DepartureSeconds).FirstOrDefault();
                    desk.Accept(flight, best); desk.Finish(flight); if (flight.Plan.Next is null || desk.Placed is not { } burn) { Journal.Add($"no burn: {desk.Problem}"); return false; }
                    if (!Fly(burn)) return false;
                    break;
            }
        }
        return false;
    }
}
