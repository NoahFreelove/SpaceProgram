using System;
using System.Linq;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.World;
using Game.Craft;

namespace Game.Tests;

/// <summary>The chapter after the epilogue: thrown out by the Visitor or straight, caught at the other end, and a bell set down where it gets dark twice.</summary>
internal sealed partial class CareerPlayer
{
    /// <summary>The Plumb Line with two solar wings as well. Beyond Sable only its generator is of any use, and three million years later only the wings are.</summary>
    internal static CraftDesign Postscript(ContentDatabase content)
    {
        var whole = content.Get<CraftDesign>("crafts", "plumb-line"); var generator = whole.Find("generator")!;
        return whole with { Id = "postscript", Name = "Postscript", Parts = [.. whole.Parts, generator with { Id = "wing", Part = "solar-wing", Angle = 90, Symmetry = 2 }] };
    }

    /// <summary>Where the ship is after each part of the way, and what is left in it.</summary>
    internal double Left => T.TotalDeltaV;
    private static readonly string Star = "The Kitchen";

    /// <summary>From the pad until it is gone.</summary>
    internal bool Throw(bool straight)
    {
        if (C.State.Completed.ContainsKey("ps") is false && !C.State.Active.ContainsKey("ps")) { C.State.Opened.Add("ps"); C.Changed(); C.Accept("ps"); }
        var design = Postscript(_content); string name = C.UnusedName(design.Name); var request = new FlightRequest(C.Content.Parts.Catalog.Build(design), name); var plan = C.PlanFlight(request); Write($"day {Today:0.0}: {name}, {plan.Cost:N0} of {C.State.Funds:N0} cr. {string.Join(" ", plan.Problems)}");
        if (!plan.CanLaunch) return false; F = C.BeginFlight(request); P = Pilot(F);
        using var desk = new TripDesk { Beyond = C.Beyond }; bool there = Orbit(97000) && Do(() => Write($"        in orbit with {Left:0} m/s")) && Watch("throw") && Do(() => P.Computer = ByProgram ? ScriptLibrary.Programs(_content).Single(p => p.Id == "burn") : null) && P.Travel(desk, Star, TripArrival.Orbit, o => o.Past is null == straight); foreach (string line in P.Journal) Write("        - " + line);
        Write($"        day {Today:0.0}, {T.BodyName}, {Left:0} m/s left, {C.DepartureProblem(F!) ?? "gone"}"); if (!there || C.DepartureProblem(F!) is not null) return false;
        var report = C.Depart(F!); F = null; Listen(); Write($"     => {report.Entry.Outcome}, {C.State.Places["kitchen"].YearsLater:N0} years"); Reload(); _name = name; return true;
    }
    /// <summary>Whether the way out is flown by the program that comes with the game, burn by burn as the map plans them.</summary>
    internal bool ByProgram { get; set; }
    private string _name = "";
    /// <summary>Receives a save at every stop worth a picture, under a name.</summary>
    internal Action<string, string>? Kept { get; set; }
    private void Keep(string name) => Kept?.Invoke(name, C.Save());
    private bool Watch(string part) { int stops = 0; if (Kept is not null) P.Stopped = plan => Keep($"{part}-{++stops:00}-{plan.Step}"); return true; }
    private static bool Do(Action action) { action(); return true; }

    /// <summary>Wakes at the other end and is caught.</summary>
    internal bool Catch()
    {
        F = C.ResumeFlight(_name); P = Pilot(F); P.Tick(); Keep("wakes"); Watch("catch"); using var desk = new TripDesk { Abroad = C.IsAway }; bool there = P.Travel(desk, "Elevenses", TripArrival.Air); foreach (string line in P.Journal) Write("        - " + line); P.Journal.Clear();
        Write($"        day {F.Clock.CurrentSeconds / Day:0.0}, {T.BodyName}, {Left:0} m/s left, lowest point {T.Orbit?.PeriapsisAltitude / 1000:0.0} km, speed {T.Velocity.Length:0}"); Listen(); return there && T.BodyName == "Elevenses";
    }

    /// <summary>Lets the bell go, sends it ahead and rides it down.</summary>
    internal bool Bell()
    {
        var f = F!; string bell = f.Active.VesselName; string? ship = null; var before = f.Crafts.Select(c => c.VesselName).ToHashSet();
        while (ship is null && f.Active.Loadout.HasNextStage) { f.Stage(); for (int i = 0; i < 50; i++) P.Tick(); ship = f.Crafts.FirstOrDefault(c => !c.IsDebris && !before.Contains(c.VesselName))?.VesselName; }
        Write($"        let go: {bell} and {ship}"); Keep("bell-off"); if (ship is null || !f.SwitchTo(ship)) return false; for (int i = 0; i < 500; i++) P.Tick();
        Keep("ship-steers"); using (var desk = new TripDesk { Abroad = C.IsAway })
        {
            desk.Go("Elevenses", TripArrival.Air); desk.Finish(f); var plan = desk.Plan!; Write($"        ship: [{plan.Step}] {plan.Burn?.DeltaV:0.0} m/s, ahead {plan.GoneAhead}, {plan.Problem}"); desk.Accept(f); desk.Finish(f); if (desk.Placed is not { } burn || !P.Fly(burn)) return false; Keep("ship-steered");
            Write($"        ship passes {T.Orbit!.PeriapsisAltitude / 1000:0} km up at {f.Clock.CurrentSeconds + T.Orbit.TimeToPeriapsis:0}, {Left:0} m/s left");
        }
        if (!f.SwitchTo(bell)) return false; P.Tick(); Keep("bell-goes"); f.Controls.Sas = SasMode.Retrograde; double low = f.Clock.CurrentSeconds + T.Orbit!.TimeToPeriapsis; Write($"        bell at {T.Orbit.PeriapsisAltitude / 1000:0.0} km at {low:0}"); if (!P.Coast(() => T.AltitudeDatum < 100000, 50)) return false;
        f.Controls.Frame = SpeedFrame.Surface; f.Controls.Sas = SasMode.Retrograde; double worst = 0; for (int i = 0; i < 4000 * 50 && !Lost && T.Chutes != ChuteSafety.Safe; i++) { P.Tick(); worst = Math.Max(worst, T.GForce); }
        double opened = f.Clock.CurrentSeconds; f.DeployParachutes(); for (int i = 0; i < 4000 * 50 && !Lost && f.Vessel.Mode != VesselMode.Landed; i++) P.Tick();
        Write($"        bell {T.Condition} {T.Situation}, {worst:0.0} g, cloth after {opened - low:0} s, down after {f.Clock.CurrentSeconds - low:0} s at {T.LatitudeDegrees:0.0}, {T.LongitudeDegrees:0.0}"); Listen(); Keep("bell-down"); return !Lost && Finished("ps-bell");
    }

    /// <summary>The ship comes past: it stops beside the bell or keeps what it has.</summary>
    internal bool Then(bool stay)
    {
        // Whoever warps on beside the bell is stopped in time, once.
        var f = F!; string ship = f.Flyable.First(c => c != f.Active).VesselName; string? called = null; void Hear(CampaignNotice n) { if (n.Kind == NoticeKind.ComesPast) called = n.Subject; }
        C.Noticed += Hear; for (int i = 0; i < 5000 && called is null; i++) { f.RequestedWarp = 100; P.Tick(); } C.Noticed -= Hear; if (called != ship) { Write($"        nobody said that {ship} comes past"); return false; }
        if (f.RequestedWarp > 1) { Write("        the clock ran on"); return false; } if (!f.SwitchTo(ship)) return false; for (int i = 0; i < 50; i++) P.Tick(); Write($"        ship: {T.Orbit!.TimeToPeriapsis:0} s before its lowest point, {Left:0} m/s left");
        if (stay) { using var desk = new TripDesk { Abroad = C.IsAway }; bool there = P.Travel(desk, "Elevenses"); foreach (string line in P.Journal) Write("        - " + line); if (!there) return false; for (int i = 0; i < 50; i++) P.Tick(); }
        else if (!P.Coast(() => T.BodyName != "Elevenses", 1000)) return false; else for (int i = 0; i < 50; i++) P.Tick();
        Listen(); Write($"        {(stay ? "stays" : "goes on")}: round {T.BodyName}, {T.Orbit!.PeriapsisAltitude / 1000:0} x {T.Orbit.ApoapsisAltitude / 1000:0} km, {Left:0} m/s left, {C.State.Flag("ps-ship")}"); return C.State.Flag("ps-ship") == (stay ? "stayed" : "on");
    }
}
