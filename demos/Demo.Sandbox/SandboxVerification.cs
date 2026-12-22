using System;
using System.Text.Json;
using System.Diagnostics;
using System.Linq;
using Engine.Sim;

namespace Demo.Sandbox;

internal static class SandboxVerification
{
    internal static void Run()
    {
        var launch = new SandboxSession(FlightStart.Surface) { Throttle = 1 };
        Require(launch.Ship.Mode == VesselMode.Landed, "surface start");
        foreach (var body in launch.System.Bodies)
            SandboxApp.CreateSurfaceGeometry(body).BuildPatch(new Engine.Rendering.LodPatchId(0, 0, 0, 0));
        for (int i = 0; i < 500; i++) launch.Tick();
        Require(launch.Altitude > 100 && launch.Fuel < 2000, "powered takeoff");
        var resumed = SandboxSession.Load(launch.Save());
        Require(resumed.Save() == launch.Save(), "save round trip");
        for (int i = 0; i < 100; i++) { launch.Tick(); resumed.Tick(); }
        Require(resumed.Save() == launch.Save(), "powered continuation");
        var landing = new SandboxSession(FlightStart.Landing);
        for (int i = 0; i < 5000 && landing.Ship.Mode != VesselMode.Landed; i++) landing.Tick();
        Require(landing.Ship.Mode == VesselMode.Landed, "touchdown");
        var orbit = new SandboxSession { RequestedWarp = 100 };
        for (int i = 0; i < 10000 && orbit.Clock.CurrentSeconds < 600; i++) orbit.Tick();
        Require(orbit.Clock.CurrentSeconds >= 600 && orbit.System["Terra"].Craters.Count > 0, "authored impact");
        Require(SandboxSession.Load(orbit.Save()).Save() == orbit.Save(), "aftermath persistence");
        var staged = new SandboxSession(FlightStart.Surface, blueprint: SandboxSession.LoadCatalog()
            .Assemble(PartSize.S, EngineRole.Vacuum, 1, true, PartSize.S, EngineRole.HeavyLift, 1))
            { Throttle = 1, RequestedWarp = 10 };
        for (int i = 0; i < 100; i++) staged.Tick();
        Require(staged.Altitude > 100 && staged.Stage(), "booster separation");
        staged.Throttle = 1;
        var stagedCopy = SandboxSession.Load(staged.Save());
        for (int i = 0; i < 100; i++) { staged.Tick(); stagedCopy.Tick(); }
        Require(staged.Save() == stagedCopy.Save(), "staged continuation");
        foreach (var part in staged.Craft.Parts)
            foreach (var section in PartModels.Create(part)) section.Mesh.Validate();
        var radial = VerifyRadial();
        var mission = MissionVerification.Run();
        Console.WriteLine(JsonSerializer.Serialize(new { verified = true, launchAltitude = launch.Altitude,
            touchdownSpeed = landing.Ship.TouchdownSpeed, eventTime = orbit.Clock.CurrentSeconds,
            craters = orbit.System["Terra"].Craters.Count, separatedStages = staged.StageCount, radial, mission }));
    }
    private static object VerifyRadial()
    {
        var catalog = SandboxSession.LoadCatalog();
        var design = catalog.Assemble(PartSize.S, EngineRole.Vacuum, 1, true, PartSize.S, EngineRole.Starter, 2)
            .WithRadials(catalog, 4, PartSize.XS, EngineRole.HeavyLift, 1);
        var samples = new double[3]; int vessels = 0;
        for (int run = 0; run < samples.Length; run++)
        {
            var flight = new SandboxSession(FlightStart.Surface, blueprint: CraftLoadout.LoadBlueprint(design.SaveBlueprint())) { Throttle = 1 };
            for (int i = 0; i < 100; i++) flight.Tick();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 500; i++) flight.Tick();
            samples[run] = watch.Elapsed.TotalMilliseconds;
            Require(flight.Stage(), "radial separation");
            Require(flight.Detached.Count == 4, "four detached branches");
            flight.Throttle = .8;
            var copy = SandboxSession.Load(flight.Save());
            for (int i = 0; i < 20; i++) { flight.Tick(); copy.Tick(); }
            Require(copy.Save() == flight.Save(), "radial save continuation");
            Require(flight.Stage(), "axial separation after radial stage");
            Require(SandboxSession.Load(flight.Save()).Save() == flight.Save(), "all components persist");
            vessels = flight.Controller.Vessels.Count;
        }
        return new { parts = design.Parts.Count, triangles = design.Parts.Sum(p => PartModels.Create(p).Sum(s => s.Mesh.TriangleCount)),
            physicsTicksPerSample = 500, burnMilliseconds = samples, finalVessels = vessels, graphicsMeasured = false };
    }
    private static void Require(bool condition, string name)
    { if (!condition) throw new InvalidOperationException($"Sandbox verification failed: {name}."); }
}
