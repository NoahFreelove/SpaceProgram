using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;

namespace Game.Tests;

// What turns up between worlds, and whether it is worth the way.
internal sealed partial class CareerPlayer
{
    /// <summary>A player who never goes by way of anything, to see what that costs.</summary>
    internal bool StraightOn => _answers.Contains("straight-on");

    /// <param name="Quoted">What the map asked for it, and <paramref name="Left"/> what was in the tanks at that moment, m/s.</param>
    internal sealed record WentBy(int Flight, string Name, string Kind, double Quoted, double Left, double Distance, double Science, bool Regretted);
    /// <summary>Times the clock was stopped for one, and everything that was gone by.</summary>
    internal int Calls; internal readonly List<WentBy> Passed = [];
    private bool _called; private double _nearest, _read;

    private void Meets(CampaignNotice n)
    {
        if (n.Kind == NoticeKind.StrayPassed) { _nearest = n.Amount; return; }
        _called = true; Calls++; Write($"        ? day {Today:0}: {n.Text}, {C.Strays.Find(n.Subject!)!.Kind.About}, {n.Amount:0} m/s of the {C.SpareFor(F!):0} there are to spare");
    }

    /// <summary>What this one is still wanted for once it has got there, m/s.</summary>
    /// <remarks>At Rust there is something extra for arriving with plenty, the ship at Veil goes on to Cinder, and at Goliath this player stops for less than the map says, wants a thousand left and has moons to see.</remarks>
    private double Keeps => _sortie?.Id switch { "past Rust" => 2330, "a stone on a string" => 1600, "Goliath" or "the larger piece" => -290, _ => 300 };

    /// <summary>The careful look at what the instruments make of it and at what the craft has to do later. The others like the name.</summary>
    private bool Tempting(FlightSession f, StrayOffer offer)
    {
        double cost = offer.Detour.Cost; var reach = C.ReachOf(f, offer); if (reach == StrayReach.TooDear) return false; if (_clumsiness > 0) return _dice.NextDouble() < .5;
        bool wanted = C.State.Active.ContainsKey("lost-property"), likes = C.FavouredBy(f, offer.Stray.Kind) is not null;
        return reach == StrayReach.Spare && cost <= C.SpareFor(f) - Keeps && cost <= (likes || wanted || Passed.Count == 0 ? 200 : 90);   // the first one ever is worth a look
    }

    /// <summary>Between worlds, after leaving and whenever the clock has been stopped.</summary>
    private bool Weigh()
    {
        _called = false; var f = F!; if (StraightOn || Lost || C.Visiting is not null || C.Strays.Offers.FirstOrDefault(o => !_refused.Contains(o.Stray.Id) && (Tempting(f, o) || !_refused.Add(o.Stray.Id))) is not { } offer) return false;
        double left = T.TotalDeltaV, before = C.State.Science; string id = offer.Stray.Id, kind = offer.Stray.Kind.About; _nearest = double.NaN; _read = 0;
        for (int n = 0; n < 3 && !Lost; n++)
        {
            if (C.Visit(f, id) is { } trouble) { P.Journal.Add($"{offer.Name}: {trouble}"); return n > 0; }
            var node = f.Plan.Next!; if (!P.Fly(new(node, $"by way of {offer.Name}", node.DeltaVPnr.Length, 0))) { C.DropVisit(); return true; }
            for (int i = 0; i < 100; i++) P.Tick(); if (C.Visiting?.Pass is { } way && way.Distance < offer.Stray.Family.Pass * .5) break;
        }
        // The clock comes down by itself before it is near enough. From then on it is a minute or two of looking.
        for (int i = 0; i < 400000 && !Lost && C.State.Strays[id].PassedAt is null && C.Visiting is { } v; i++) { f.RequestedWarp = v.Pass is { } p && p.At - f.Clock.CurrentSeconds < offer.Stray.Family.Pass / p.Speed + 200 ? 50 : 100000; P.Tick(); }
        f.RequestedWarp = 1; for (int i = 0; i < 100 && !Lost; i++) P.Tick();
        if (C.State.Strays[id].PassedAt is null) { P.Journal.Add($"missed {offer.Name}"); return true; }
        Passed.Add(new(Flights.Count + 1, offer.Name, kind, offer.Detour.Cost, left, _nearest, _read, false));
        P.Journal.Add($"day {Today:0}: went by {offer.Name}, {kind}, {_nearest / 1000:0} km away; quoted {offer.Detour.Cost:0} of {left:0} m/s, {T.TotalDeltaV:0} left, {_read:0.#} science read"); return true;
    }
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);

    /// <summary>Whoever has been past one and is well off has the shelf made.</summary>
    private void Build()
    {
        if (StraightOn || _clumsiness > 0) return;
        foreach (var f in C.Facilities.Where(f => f.Definition.Id == "lost-property-office" && f.Status == FacilityStatus.Available && C.State.Funds - f.Price > 110000).ToArray())
        { Write($"  BUILDS {f.Definition.Name}, {f.Price:N0} cr"); C.OpenFacility(f.Definition.Id); Listen(); }
    }
}
