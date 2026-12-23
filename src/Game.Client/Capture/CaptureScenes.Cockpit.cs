using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Client.Capture;

// The cockpit in the situations it has to explain.
internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> CockpitScenes()
    {
        void Hold(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        void Fly(IScreen screen, int _) { var s = (FlightScreen)screen; Ascend(s.Session); s.FixedTick(); }
        yield return new("pad-clamps", s => Cockpit(s, "first-light", LaunchKind.Pad, f =>
        {
            f.Hud.Coach!.Enabled = true; f.Session.Controls.Throttle = 1; f.FixedTick();
        }), Hold);
        yield return new("pad-ferry", s => Cockpit(s, "lunar-ferry", LaunchKind.Pad), Hold);
        yield return new("pad-weak", s => Cockpit(s, "first-light", LaunchKind.Pad, f =>
        {
            f.Session.Stage(); foreach (var e in f.Session.Stages[0].Engines) f.Session.SetThrustLimit(e.Id, .35);
            f.Session.Controls.Throttle = 1; f.FixedTick();
        }), Hold);
        yield return new("climb", s => Cockpit(s, "first-light", LaunchKind.Pad, f =>
        {
            f.Session.Stage(); for (int i = 0; i < 2400; i++) { Ascend(f.Session); f.FixedTick(); }
        }), Fly);
        yield return new("max-q", s => Cockpit(s, "lunar-ferry", LaunchKind.Pad, f =>
        {
            var c = f.Session.Controls; f.Session.Stage(); c.Throttle = 1; while (f.Session.Telemetry.DynamicPressure < 14000) f.FixedTick();
            c.Sas = SasMode.Off; c.Yaw = 1; for (int i = 0; i < 1500 && f.Session.Telemetry.Stress < .5; i++) f.FixedTick();
        }), Hold, 2);
        yield return new("reentry-heat", s => Cockpit(s, "first-light", LaunchKind.Orbit, f =>
        {
            FallFromOrbit(f, 20000, 2, SasMode.Prograde); Until(f, t => t.HeatLoad > .87);
        }), Hold, 4);
        yield return new("reentry-shield", s => Cockpit(s, "first-light", LaunchKind.Orbit, f =>
        {
            FallFromOrbit(f, 20000); Until(f, t => t.AltitudeDatum < 38000);
        }), Hold, 6);
        yield return new("chute-wait", s => Cockpit(s, "first-light", LaunchKind.Orbit, f =>
        { FallFromOrbit(f, -150000, 2, SasMode.Prograde); f.Session.DeployParachutes(); Until(f, t => t.AltitudeDatum < 34000); }), Hold, 4);
        yield return new("chute-descent", s => Cockpit(s, "first-light", LaunchKind.Orbit, f =>
        {
            FallFromOrbit(f, 20000); Until(f, t => t.Chutes == ChuteSafety.Safe && t.AltitudeDatum < 6000);
            f.Session.DeployParachutes(); Until(f, t => t.AltitudeTerrain < 700); f.Camera.Distance = 26;
            f.Camera.Pitch = .2;
        }), Hold);
        yield return new("powered-landing", s => LunarDescent(s, 900, 48, 9, t => t.AltitudeTerrain < 560), Hold);
        yield return new("landing-late", s => LunarDescent(s, 2600, 70, 4, t => t.AltitudeTerrain < 330), Hold);
        yield return new("landing-steep", s =>
        {
            FlightScreen f; double turn = 1;
            do f = LunarDescent(s, 260, 9, .1, t => t.AltitudeTerrain < 240, turn += .05, 13); while (f.Session.Flatter is not { AwayMeters: > 30 and < 100 } && turn < 3);
            f.Camera.Distance = 45; f.Camera.Pitch = 1.42; return f;
        }, Hold);
        // Flown by the marks: the nose follows by itself, the throttle is put where the mark is.
        void ByTheMarks(FlightScreen f) { if (f.Session.Guide is { } cue) f.Session.Controls.Throttle = cue.Throttle; f.FixedTick(); }
        yield return new("guide-landing", s =>
        {
            var f = LunarDescent(s, 2600, 70, 24, t => t.AltitudeTerrain < 1500);
            for (int i = 0; i < 20000 && f.Session.Telemetry.AltitudeTerrain > 95; i++) ByTheMarks(f); return f;
        }, (screen, _) => ByTheMarks((FlightScreen)screen), 100);
        yield return new("landed-moon", s => LunarDescent(s, 9, 1, .3, t => t.Situation == FlightSituation.Landed), Hold);
        yield return new("power-loss", s => Cockpit(s, "switchboard", LaunchKind.Orbit, f =>
        {
            StageAll(f.Session, 1); f.FixedTick(); var status = f.Session.Active.Loadout.Status;
            for (int i = 0; i < status.Length; i++) status[i].ChargeJoules = 0; for (int i = 0; i < 100; i++) f.FixedTick();
            f.Camera.Distance = 16; f.Camera.Pitch = .4;
        }), Hold);
        yield return new("part-card", s => Cockpit(s, "long-letter", LaunchKind.Orbit, f =>
        {
            StageAll(f.Session, 1); f.FixedTick(); f.Camera.Distance = 18; f.Camera.Pitch = .3;
            Inspect(f, p => p.Definition.Solar is { Deployable: true } || p.Definition.Science is not null);
        }), Hold);
        yield return new("part-engine", s => Cockpit(s, "first-light", LaunchKind.Pad, f =>
        {
            f.Hud.ToggleDrawer(Drawer.Parts); f.Session.Stage(); f.Session.Controls.Throttle = .6;
            Inspect(f, p => p.Definition.Kind == Craft.PartKind.Engine);
        }), Hold);
        yield return new("craft-list", s => Cockpit(s, "lunar-ferry", LaunchKind.Orbit, f =>
        {
            StageAll(f.Session, 2); for (int i = 0; i < 600; i++) f.FixedTick(); f.Hud.ToggleDrawer(Drawer.Craft);
            f.Hud.ShowDebris = true; f.Session.Target = "Luna"; f.Camera.Distance = 60;
        }), Hold);
        yield return new("flight-log", s => Cockpit(s, "first-light", LaunchKind.Pad, f => { Launch(f, 9000); f.Hud.ToggleDrawer(Drawer.Log); }), Hold);
        yield return new("spinning", s => Cockpit(s, "first-light", LaunchKind.Orbit, f =>
        {
            StageAll(f.Session, 2); f.Session.Controls.Sas = SasMode.Off; f.Session.Controls.Pitch = 1;
            for (int i = 0; i < 20000 && f.Session.Telemetry.SpinLoad < 16; i++) f.FixedTick(); f.Session.Controls.Pitch = 0;
        }), Hold, 2);
        yield return new("news", s => Cockpit(s, "switchboard", LaunchKind.Orbit, f =>
        {
            var flight = f.Session; StageAll(flight, 0); GoOnRails(flight); flight.AddEvents("visitor");
            for (int i = 0; i < 4000000 && flight.Bodies.NBodyWindows.Count == 0; i++) { flight.RequestedWarp = 1000000; flight.Tick(); }
            flight.RequestedWarp = 100000; f.FixedTick(); f.Camera.Distance = 12; f.Camera.Pitch = .3;
        }), Hold, 30);
        yield return new("summary-success", s => Cockpit(s, "firefly", LaunchKind.Pad, f =>
        {
            f.Session.Stage(); Until(f, t => t.VerticalSpeed > 50); Until(f, t => t.StageFuelKg < 1e-6); f.Session.Stage(); Until(f, t => t.VerticalSpeed < 0);
            f.Session.Controls.Frame = SpeedFrame.Surface; f.Session.Controls.Sas = SasMode.Retrograde;
            Until(f, t => t.Chutes == ChuteSafety.Safe && t.AltitudeDatum < 5000); f.Session.DeployParachutes();
            Until(f, t => t.Mode == VesselMode.Landed); for (int i = 0; i < 200; i++) f.FixedTick(); f.ShowSummary();
        }), Hold);
        yield return new("summary-crash", s => Cockpit(s, "lunar-ferry", LaunchKind.Pad, f =>
        {
            var c = f.Session.Controls; f.Session.Stage(); c.Throttle = 1;
            while (f.Session.Telemetry.DynamicPressure < 14000) f.FixedTick(); c.Sas = SasMode.Off; c.Yaw = 1;
            for (int i = 0; i < 12000 && f.Session.Active.Condition != HullCondition.Destroyed; i++) f.FixedTick(); f.ShowSummary();
        }), Hold);
    }

    private static FlightScreen Cockpit(GameServices services, string craft, LaunchKind launch, Action<FlightScreen>? frame = null) =>
        StageCraft(services, craft, launch, 0, null, f => { f.Camera.Yaw = .5; f.Camera.Pitch = .12; frame?.Invoke(f); f.Hud.SettleAdvice(f.Session); });

    /// <summary>Presses the stage key until a number of stages is left.</summary>
    private static void StageAll(FlightSession flight, int left) { while (flight.Active.Loadout.RemainingStages.Count > left)
    {
        flight.Stage(); flight.Tick();
    } }
    private static void Until(FlightScreen f, Func<FlightTelemetry, bool> done, int ticks = 80000)
    {
        for (int i = 0; i < ticks && !done(f.Session.Telemetry) && f.Session.Active.Condition != HullCondition.Destroyed; i++) f.FixedTick();
    }
    private static void Launch(FlightScreen f, int ticks, Func<FlightTelemetry, bool>? done = null)
    {
        f.Session.Stage(); f.Session.Controls.Throttle = 1;
        for (int i = 0; i < ticks && (i < 100 || done?.Invoke(f.Session.Telemetry) != true); i++) { Ascend(f.Session); f.FixedTick(); }
    }

    /// <summary>Only a warping craft leaves the integrator.</summary>
    private static void GoOnRails(FlightSession flight)
    {
        flight.Controls.Sas = SasMode.Off; flight.RequestedWarp = 5;
        for (int i = 0; i < 2000 && flight.Vessel.Mode != VesselMode.Rails; i++) flight.Tick(); flight.RequestedWarp = 1;
    }

    private static Vec3d TowardsSun(FlightSession flight)
    { double now = flight.Clock.CurrentSeconds; return (flight.System.Root.AbsolutePosition(now) - flight.Vessel.Parent.AbsolutePosition(now)).Normalized(); }

    /// <summary>The top of the craft on its way down from orbit, over the day side.</summary>
    private static void FallFromOrbit(FlightScreen f, double periapsis, int stages = 1, SasMode hold = SasMode.Retrograde)
    {
        var flight = f.Session; var body = flight.Vessel.Parent; StageAll(flight, stages); GoOnRails(flight);
        double top = body.Radius + 120000, low = body.Radius + periapsis, now = flight.Clock.CurrentSeconds;
        var fall = new OrbitalElements((top + low) / 2, (top - low) / (top + low), 0, 0, 0, Math.PI, now, body.GravitationalParameter);
        Vec3d along = OrbitalMechanics.PositionAtEccentricAnomaly(fall, 0).Normalized(),
            across = OrbitalMechanics.PositionAtEccentricAnomaly(fall, Math.PI / 2);
        across = (across - along * Vec3d.Dot(across, along)).Normalized(); Vec3d sun = TowardsSun(flight);
        double noon = Math.Atan2(Vec3d.Dot(sun, across), Vec3d.Dot(sun, along));
        flight.Controller.SetRailsOrbit(flight.Vessel, fall with { ArgumentOfPeriapsis = OrbitalMechanics.Wrap2Pi(noon + (periapsis < 0 ? 1.1 : .3)) });
        flight.Controls.Frame = SpeedFrame.Surface; flight.Controls.Sas = hold; flight.RequestedWarp = 50;
        Until(f, t => t.AltitudeDatum < 75000); flight.RequestedWarp = 1;
        f.Camera.Distance = 14; f.Camera.Yaw = 1.1;
    }

    /// <summary>The ferry's lander falling towards Luna in the morning.</summary>
    private static FlightScreen LunarDescent(GameServices services, double altitude, double down, double across, Func<FlightTelemetry, bool> until, double turn = 1, double slope = 0)
    {
        var world = services.Content.Get<WorldDefinition>("systems", "sol");
        world = world with { LaunchSites = [.. world.LaunchSites, new LaunchSite("sea", "Sea", "Luna", 5, 20)] };
        var ferry = services.Parts.Build(services.Content.Get<Craft.CraftDesign>("crafts", "lunar-ferry"));
        var flight = new FlightSession(services.Content, world, ferry, LaunchKind.Orbit, "Lunar Ferry", "sea");
        var body = flight.Vessel.Parent; StageAll(flight, 2); GoOnRails(flight);
        double now = flight.Clock.CurrentSeconds;
        Vec3d axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY, sun = TowardsSun(flight), up = QuatD.FromAxisAngle(axis, turn).Rotate(sun);
        while (StartSpots.Slope(body, body.Rotation?.ToBodyFixed(up, now) ?? up) < slope) up = QuatD.FromAxisAngle(axis, turn += .003).Rotate(sun);
        Vec3d east = Vec3d.Cross(axis, up).Normalized(), north = Vec3d.Cross(up, east), slide = east * across + north * (across * .4);
        Vec3d position = up * (body.SurfaceRadiusAt(body.Rotation?.ToBodyFixed(up, now) ?? up) + altitude + 6);
        flight.Controller.SetRailsOrbit(flight.Vessel,
            OrbitalMechanics.FromStateVectors(position, (body.Rotation?.SurfaceVelocityAt(position) ?? Vec3d.Zero) - up * down + slide,
            body.GravitationalParameter, now));
        flight.Controller.SetAttitude(flight.Vessel, QuatD.FromToRotation(Vec3d.UnitY, (up * down - slide).Normalized()), Vec3d.Zero);
        flight.Controls.Frame = SpeedFrame.Surface; flight.Controls.Sas = SasMode.Retrograde;
        var screen = new FlightScreen(services, flight); Until(screen, until);
        screen.Camera.Distance = 26; screen.Camera.Yaw = .6; screen.Camera.Pitch = .35; screen.Hud.SettleAdvice(flight); return screen;
    }

    private static void Inspect(FlightScreen f, Func<InstalledPart, bool> which)
    { if (f.Session.Active.Loadout.Parts.FirstOrDefault(which) is { } part) f.Hud.OpenPart(part.Id, new Vector2(1000, 330)); }
}
