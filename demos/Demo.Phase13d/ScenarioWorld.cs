using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Demo.Phase13d;

internal sealed class ScenarioWorld
{
    internal StarSystem System { get; }
    internal SimClock Clock { get; }
    internal SimulationModeController Vessels { get; }
    internal BodyStateController Bodies { get; }
    internal ScenarioEventController Events => Bodies.Events!;
    internal Vessel Ranger => Vessels.Vessels.First(v => v.Name == "Ranger");
    internal ScenarioWorld(string directory, bool broken = false)
    {
        directory = ContentDirectory(directory);
        System = StarSystem.LoadFromJson(File.ReadAllText(Path.Combine(directory, "system.json")));
        Clock = new(.02); Vessels = new(Clock); Bodies = new(System, Clock, Vessels, 0x13D);
        Vessels.Register(new Vessel("Ranger", System["Terra"], new(5e5, .01, .2, 0, 0, Math.PI, 0, 1e14), 1000, 3000) { DragArea = Math.PI * 25 });
        Bodies.InstallEvents(EventScenario.LoadFromJson(File.ReadAllText(Path.Combine(directory, broken ? "events-broken.json" : "events.json")), System));
    }
    private static string ContentDirectory(string fallback)
    {
        for (var ancestor = new DirectoryInfo(fallback); ancestor is not null; ancestor = ancestor.Parent)
        {
            string source = Path.Combine(ancestor.FullName, "demos", "Demo.Phase13d");
            if (File.Exists(Path.Combine(source, "events.json"))) return source;
        }
        return fallback;
    }
    private ScenarioWorld(SaveGame.LoadResult saved)
    { System = saved.System; Clock = saved.Clock; Vessels = saved.Controller; Bodies = saved.BodyController; }
    internal string Save() => SaveGame.Save(System, Clock, Vessels, Bodies);
    internal static ScenarioWorld Load(string saved)
    {
        var candidate = new ScenarioWorld(SaveGame.Load(saved));
        if (candidate.Bodies.Events is null || !candidate.System.Bodies.Any(b => b.Name == "Terra") || !candidate.Vessels.Vessels.Any(v => v.Name == "Ranger"))
            throw new InvalidDataException("This demo requires its authored world, Terra and Ranger.");
        return candidate;
    }
    // Demo-owned fuel policy; the engine deliberately has no parts/fuel model.
    internal const double DryMassKg = 500;
    private const double BurnThrustNewtons = 10000;
    private double FuelPerTick => BurnThrustNewtons / Ranger.ExhaustVelocity * Clock.FixedDeltaTime;
    internal double FuelRemainingKg => Math.Max(0, Ranger.MassKg - DryMassKg);
    internal bool CanBurn => FuelRemainingKg >= FuelPerTick && Ranger.Mode != VesselMode.Landed;
    internal string WarpStatus => Bodies.NBodyWindows.Count > 0
        ? "Encounter gravity: adaptive warp limit; integrated vessels cap at 100x."
        : Vessels.Vessels.Any(v => v.Mode == VesselMode.Physics)
            ? "Integrated vessel physics: maximum 100x (burn, approach or surface proximity)."
            : "Analytic orbits: full warp available.";
    internal long Advance(long ticks)
    {
        if (Ranger.ThrustNewtons > 0)
        {
            long burnTicks = (long)Math.Floor(FuelRemainingKg / FuelPerTick);
            if (burnTicks < 1) Ranger.ThrustNewtons = 0;
            else ticks = Math.Min(ticks, burnTicks);
        }
        long advanced = Vessels.Advance(ticks);
        if (!CanBurn) Ranger.ThrustNewtons = 0;
        return advanced;
    }
    internal bool Burn(bool on)
    {
        var ranger = Ranger;
        ranger.ThrustNewtons = 0;
        if (!on || !CanBurn) return false;
        Vec3d velocity = ranger.ParentRelativeState(Clock.CurrentSeconds).Velocity;
        if (velocity.LengthSquared == 0) return false;
        ranger.ThrustDirection = velocity.Normalized();
        ranger.ThrustNewtons = BurnThrustNewtons;
        return true;
    }
    internal bool Intercept()
    {
        var target = Vessels.Vessels.FirstOrDefault(v => v.Name == "Bolide" && v.Mode != VesselMode.Landed);
        if (target is null || target.Parent != Ranger.Parent || Bodies.NBodyWindows.Count != 0) return false;
        var state = target.ParentRelativeState(Clock.CurrentSeconds);
        Vec3d side = Vec3d.Cross(state.Position, Math.Abs(state.Position.Normalized().Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
        if (Ranger.Mode == VesselMode.Physics) Vessels.SwitchToRails(Ranger);
        Vessels.SetRailsOrbit(Ranger, OrbitalMechanics.FromStateVectors(state.Position + side * 500, state.Velocity - side * 100, Ranger.Parent.GravitationalParameter, Clock.CurrentSeconds));
        Vessels.SwitchToPhysics(Ranger); return true;
    }
}
