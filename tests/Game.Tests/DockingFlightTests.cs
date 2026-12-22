using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Two craft in one sky: meeting, bumping, docking, sharing and parting, all through the session's own controls.</summary>
public class DockingFlightTests(ITestOutputHelper output)
{
    /// <summary>A ship that is flown and a store that is not, in low orbit, port to port.</summary>
    /// <param name="gap">Metres between the two faces.</param>
    /// <param name="aside">Offset of the ship across the port's axis, metres.</param>
    /// <param name="closing">m/s.</param>
    /// <param name="tilt">Ship's nose off the axis, radians.</param>
    internal static FlightSession Meet(string port = "top", double gap = 3, double aside = 0, double closing = 0, double tilt = 0, double roll = 0,
        double spin = 0, CraftLoadout? ship = null, CraftLoadout? store = null)
    {
        var alone = new FlightSession(TestWorld.Content, TestWorld.World, store ?? DockedCraftTests.Store(), LaunchKind.Orbit, "Store");
        Assert.True(alone.Stage());
        var own = new FlightSession(TestWorld.Content, TestWorld.World, ship ?? DockedCraftTests.Ship(), LaunchKind.Orbit, "Ship"); Assert.True(own.Stage());
        var session = Universe.Launch(own, alone.Save(), 0, [], out _); Put(session, "Store", port, "door", gap, aside, closing, tilt, roll);
        if (spin != 0)
        {
            var other = session.Crafts.Single(c => c.VesselName == "Store").Vessel;
            QuatD turn = other.ParentRelativeAttitude(session.Clock.CurrentSeconds).Orientation;
            session.Controller.SwitchToPhysics(other); session.Controller.SetAttitude(other, turn, new(0, spin, 0));
        }
        return session;
    }

    /// <summary>Moves the craft being flown in front of a port of another one.</summary>
    internal static void Put(FlightSession session, string target, string port, string ownPort, double gap, double aside = 0, double closing = 0,
        double tilt = 0, double roll = 0)
    {
        var other = session.Crafts.Single(c => c.VesselName == target); double now = session.Clock.CurrentSeconds;
        if (other.Vessel.Mode == VesselMode.Physics) session.Controller.SwitchToRails(other.Vessel);
        var at = other.Vessel.ParentRelativeState(now); QuatD turn = other.Vessel.ParentRelativeAttitude(now).Orientation;
        var face = other.Loadout.Assembly.FaceOf(other.Loadout[port].Index)!.Value;
        Vec3d axis = turn.Rotate(face.Axis), side = turn.Rotate(face.Up), mouth = turn.Rotate(face.Position - other.Vessel.CenterOfMass);
        var mine = session.Active.Loadout.Assembly.FaceOf(session.Active.Loadout[ownPort].Index)!.Value; QuatD facing = QuatD.FromToRotation(mine.Axis, -axis);
        facing = QuatD.FromAxisAngle(side, tilt) * QuatD.FromAxisAngle(axis, roll) * facing;
        Vec3d place = at.Position + mouth + axis * gap + side * aside - facing.Rotate(mine.Position - session.Vessel.CenterOfMass);
        if (session.Vessel.Mode == VesselMode.Physics) session.Controller.SwitchToRails(session.Vessel);
        session.Controller.SetRailsOrbit(session.Vessel,
            OrbitalMechanics.FromStateVectors(place, at.Velocity - axis * closing, session.Vessel.Parent.GravitationalParameter, now));
        session.Controller.SetAttitude(session.Vessel, facing.Normalized(), Vec3d.Zero); session.Controls.Sas = SasMode.Hold;
        session.SelectTarget(target, port);
    }
    private static List<FlightEvent> Listen(FlightSession s) { var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; return heard; }
    private static void Run(FlightSession s, double seconds, Func<bool>? until = null)
    { for (int i = 0; i < seconds * 50 && until?.Invoke() != true; i++) s.Tick(); }

    /// <summary>Linear momentum relative to a moving frame, and angular momentum about a point moving with it.</summary>
    private static (Vec3d Linear, Vec3d Angular) Momentum(FlightSession s, Vec3d origin, Vec3d frame)
    {
        double now = s.Clock.CurrentSeconds; Vec3d linear = Vec3d.Zero, angular = Vec3d.Zero;
        foreach (var c in s.Crafts)
        {
            var state = c.Vessel.ParentRelativeState(now); var pose = c.Vessel.ParentRelativeAttitude(now);
            Vec3d p = (state.Velocity - frame) * c.Vessel.MassKg; linear += p;
            angular += Vec3d.Cross(state.Position - origin, p) + pose.Orientation.Rotate(c.Vessel.Inertia!.Value.Multiply(pose.AngularVelocityBody));
        }
        return (linear, angular);
    }

    [Theory]
    [InlineData("top", 0, 0, 0)] [InlineData("side", .12, .05, .3)] [InlineData("bottom", -.15, -.08, 1.2)]
    public void AGentleApproachIsCaughtPulledInAndLocked(string port, double aside, double tilt, double roll)
    {
        var s = Meet(port, 1, aside, .25, tilt, roll); var heard = Listen(s); double mass = s.Crafts.Sum(c => c.Loadout.MassKg);
        Run(s, 60, () => s.Crafts.Count == 1);
        output.WriteLine($"{port}: locked after {s.MissionSeconds:F1} s; " + string.Join(" | ", heard.Select(e => e.Message)));
        Assert.Single(s.Crafts); Assert.Contains(heard, e => e.Kind == FlightEventKind.PortsCaught);
        Assert.Contains(heard, e => e is { Kind: FlightEventKind.Docked, Data: "Store" });
        Assert.DoesNotContain(heard, e => e.Kind is FlightEventKind.Collision or FlightEventKind.Damaged);
        Assert.Equal("Ship", s.Active.VesselName); Assert.Equal(["Store"], s.DockedHere); Assert.Equal(mass, s.Active.Loadout.MassKg, 3); Assert.Null(s.Target);
        Run(s, 5); Assert.True(s.Telemetry.AngularVelocityBody.Length < .05);
    }

    /// <summary>The stated tolerance: a billionth of the pair's mass times a metre (and a metre per second).</summary>
    [Theory]
    [InlineData("top", 0)] [InlineData("side", .05)] [InlineData("bottom", -.04)]
    public void MomentumSurvivesDockingAndUndocking(string port, double spin)
    {
        var s = Meet(port, .9, .06, .3, .05, .5, spin); s.Controls.Sas = SasMode.Off;
        s.Crafts.Single(c => c.VesselName == "Store").Loadout.SetCharge(0);   // no wheels anywhere: they would take spin out
        double linear = 0, angular = 0, mass = s.Crafts.Sum(c => c.Vessel.MassKg); int pulled = 0;
        for (int i = 0; i < 1500 && s.Crafts.Count == 2; i++)
        {
            // The same tick again with ports that do not work: gravity and all else are the same, so any difference is made by docking.
            var twin = FlightSession.Load(TestWorld.Content, s.Save());
            foreach (var c in twin.Crafts) foreach (var p in c.Loadout.Parts) if (p.Definition.Docking is not null) c.Loadout.Status[p.Index].Broken = true;
            twin.Tick(); s.Tick(); Compare(s, twin); if (s.Telemetry.Docking?.Held == true) pulled++;
        }
        Assert.Single(s.Crafts); Assert.True(pulled > 20);
        output.WriteLine($"{port}: {pulled} ticks of pulling and the lock change momentum by {linear:E1} and angular momentum by {angular:E1}");
        Assert.True(linear < 1e-9 && angular < 1e-9, $"{linear:E2} {angular:E2}");

        for (int i = 0; i < 100; i++) s.Tick();
        linear = angular = 0; var before = FlightSession.Load(TestWorld.Content, s.Save());
        Assert.True(s.Undock(s.Active.Loadout.Assembly.Blueprint.Docks![0].HostPortId)); Assert.Equal(2, s.Crafts.Count); Compare(s, before);
        output.WriteLine($"{port}: letting go changes them by {linear:E1} and {angular:E1}");
        Assert.True(linear < 1e-9 && angular < 1e-9, $"{linear:E2} {angular:E2}");

        void Compare(FlightSession one, FlightSession two)
        {
            var at = two.Crafts[0].Vessel.ParentRelativeState(two.Clock.CurrentSeconds); var (p, l) = Momentum(one, at.Position, at.Velocity);
            var (q, m) = Momentum(two, at.Position, at.Velocity);
            linear = Math.Max(linear, (p - q).Length / mass); angular = Math.Max(angular, (l - m).Length / mass);
        }
    }

    [Fact]
    public void UndockingGivesBothCraftBack()
    {
        var s = Meet("top", 1, .05, .2); var heard = Listen(s); var ship = Resources(s.Active.Loadout);
        var store = Resources(s.Crafts.Single(c => c != s.Active).Loadout);
        string[] ids = s.Crafts.Single(c => c != s.Active).Loadout.Parts.Select(p => p.Definition.Id).ToArray();
        Run(s, 60, () => s.Crafts.Count == 1); Assert.Single(s.Crafts); Run(s, 2); Assert.True(s.Undock("door"));
        var other = s.Crafts.Single(c => c != s.Active); Assert.Equal("Ship", s.Active.VesselName); Assert.Equal("Store", other.VesselName);
        Assert.False(other.IsDebris); Assert.Equal("Store", s.Target);
        Assert.Equal(ids, other.Loadout.Parts.Select(p => p.Definition.Id)); Near(ship, Resources(s.Active.Loadout)); Near(store, Resources(other.Loadout));
        Assert.True(other.Loadout.ActiveEngines.Any(), "Its engines were armed before and are again."); Assert.Null(s.Active.Loadout.Assembly.Blueprint.Docks);
        Assert.Contains(heard, e => e is { Kind: FlightEventKind.Undocked, Data: "Store" });
        // They leave each other alone until they are clear, and drift apart meanwhile.
        double At() => (other.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Position - s.Telemetry.Position).Length;
        double then = At(); Run(s, 10); Assert.Equal(2, s.Crafts.Count); Assert.InRange(At() - then, 1.5, 4);
        Assert.DoesNotContain(heard, e => e.Kind == FlightEventKind.Collision);
        Assert.Equal(HullCondition.Intact, other.Condition); Assert.True(s.SwitchTo("Store")); Assert.Equal("Store", s.Active.VesselName);

        static (double, double, int) Resources(CraftLoadout l) => (l.FuelKg, l.MonopropellantKg, l.RemainingStages.Count);
        static void Near((double Fuel, double Gas, int Stages) a, (double Fuel, double Gas, int Stages) b)
        { Assert.Equal(a.Fuel, b.Fuel, 6); Assert.Equal(a.Gas, b.Gas, 6); Assert.Equal(a.Stages, b.Stages); }
    }

    [Theory]
    [InlineData("top", 2)] [InlineData("side", 1)] [InlineData("bottom", 25)] [InlineData("top", 400)]
    public void WhatComesInTooFastHitsInsteadOfPassingThrough(string port, double closing)
    {
        var s = Meet(port, 3 + closing / 5, 0, closing); s.Controls.Sas = SasMode.Off; var heard = Listen(s); var other = s.Crafts.Single(c => c != s.Active);
        Vec3d start = Between(); Run(s, 6);
        output.WriteLine($"{port} at {closing} m/s: " + string.Join(" | ", heard.Take(6).Select(e => $"{e.Subject}: {e.Message}")));
        Assert.Equal(2, s.Crafts.Count(c => !c.IsDebris));
        Assert.Contains(heard, e => e.Kind == FlightEventKind.Collision && Math.Abs(e.Magnitude - closing) < .05 * closing + .1);
        Assert.True(Vec3d.Dot(Between(), start) > 0, "It went through.");
        var hulls = s.Crafts.Select(c => c.Condition).ToArray();
        if (closing < 7) Assert.All(hulls, h => Assert.Equal(HullCondition.Intact, h)); else Assert.All(hulls, h => Assert.NotEqual(HullCondition.Intact, h));
        if (closing > 100) Assert.All(hulls, h => Assert.Equal(HullCondition.Destroyed, h));
        Vec3d Between() => other.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Position - s.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Position;
    }

    [Fact]
    public void LeaningOnAnotherCraftIsCalm()
    {
        // Thrusters push the ship's flank against the store for ten seconds; nothing may shake, sink in or fly off.
        var s = Meet("side", 1.2, 0, .1, Math.PI / 2); s.ToggleThrusters(); var other = s.Crafts.Single(c => c != s.Active); double fastest = 0;
        for (int i = 0; i < 1500; i++) { s.Controls.Translate = new(0, 0, 0); s.Tick(); fastest = Math.Max(fastest,
            (s.Telemetry.Velocity - other.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Velocity).Length); }
        output.WriteLine($"fastest {fastest:F3} m/s"); Assert.True(fastest < .2); Assert.All(s.Crafts, c => Assert.Equal(HullCondition.Intact, c.Condition));
    }

    [Fact]
    public void TheSameApproachGivesTheSameBitsAlsoAcrossASave()
    {
        FlightSession Fly() => Meet("side", 1, .1, .25, .04, .3); var a = Fly(); var b = Fly(); Run(a, 2.2); Run(b, 2.2); Assert.Equal(a.Save(), b.Save());
        for (int leg = 0; leg < 4; leg++)
        {
            string text = b.Save(); b = FlightSession.Load(TestWorld.Content, text); Assert.Equal(text, b.Save());
            Run(a, leg == 3 ? 4 : .6); Run(b, leg == 3 ? 4 : .6); Assert.Equal(a.Save(), b.Save());
        }
        Assert.Single(b.Crafts); Assert.True(a.Undock(a.Active.Loadout.Assembly.Blueprint.Docks![0].HostPortId));
        Assert.True(b.Undock(b.Active.Loadout.Assembly.Blueprint.Docks![0].HostPortId));
        Run(a, .4); Run(b, .4); b = FlightSession.Load(TestWorld.Content, b.Save()); Run(a, 6); Run(b, 6); Assert.Equal(a.Save(), b.Save());
    }

    [Fact]
    public void PumpsMovePropellantAndNothingIsLost()
    {
        var s = Meet("top", 1, 0, .2); Run(s, 60, () => s.Crafts.Count == 1); var heard = Listen(s); var loadout = s.Active.Loadout;
        double fuel = loadout.FuelKg, gas = loadout.MonopropellantKg, mass = s.Vessel.MassKg;
        // The ship arrives full, so the store takes some first.
        Assert.NotNull(s.TransferProblem(StoreKind.Propellant, 1, 0)); Assert.Null(s.TransferProblem(StoreKind.Monopropellant, 0, 0) is null ? "" : null);
        s.Controls.Throttle = .5; Run(s, 8); s.Controls.Throttle = 0; s.Tick(); double burned = fuel - loadout.FuelKg; Assert.True(burned > 1);
        fuel = loadout.FuelKg; mass = s.Vessel.MassKg;
        double room = loadout.StoresOf(0).Propellant.Room; Assert.True(s.StartTransfer(StoreKind.Propellant, 1, 0)); Run(s, 1);
        Assert.Equal(FlightSession.PropellantRate, s.Transfer!.MovedKg, 6);
        Run(s, 600, () => s.Transfer is null); Assert.Contains(heard, e => e.Kind == FlightEventKind.StoresMoved && Math.Abs(e.Magnitude - room) < 1e-3 * room);
        Assert.Equal(0, loadout.StoresOf(0).Propellant.Room, 6); Assert.Equal(fuel, loadout.FuelKg, 6); Assert.Equal(mass, s.Vessel.MassKg, 6);
        Assert.Equal(gas, loadout.MonopropellantKg, 6);
    }

    [Fact]
    public void EitherCraftCanFlyThePair()
    {
        var s = Meet("side", 1, 0, .2); Run(s, 60, () => s.Crafts.Count == 1); Run(s, 3); double mass = s.Vessel.MassKg; var before = s.Telemetry;
        string[] engines = s.Active.Loadout.ActiveEngines.Select(e => e.Id).ToArray();
        Assert.True(s.SwitchTo("Store")); Assert.Equal("Store", s.Active.VesselName); Assert.Equal("Store", s.Vessel.Name);
        Assert.Equal(["Ship"], s.DockedHere); Assert.Equal(mass, s.Vessel.MassKg, 6);
        Assert.True((before.Position - s.Telemetry.Position).Length < 1e-6); Assert.Empty(s.Active.Loadout.ActiveEngines.Select(e => e.Id).Intersect(engines));
        Assert.NotEmpty(s.Active.Loadout.ActiveEngines);
        string text = s.Save(); Assert.Equal(text, FlightSession.Load(TestWorld.Content, text).Save());
        s.Controls.Throttle = 1; Run(s, 2); Assert.True(s.Telemetry.ThrustNewtons > 0); s.Controls.Throttle = 0; s.Tick();
        Assert.True(s.SwitchTo("Ship")); Assert.Equal(engines, s.Active.Loadout.ActiveEngines.Select(e => e.Id)); Assert.Equal(["Store"], s.DockedHere);
    }

    /// <summary>Old craft drift past a parking orbit all the time. Whoever asked to be woken for a burn in two days still wants to be.</summary>
    [Fact]
    public void PassingAnotherCraftDoesNotCancelTheWayToADate()
    {
        var s = Meet("top", 3000, 150, 40); var heard = Listen(s); s.Tick(); double goal = s.Clock.CurrentSeconds + 40000; Assert.True(s.WarpTo(goal)); int calls = 0;
        while (s.WarpTarget is not null) { s.Tick(); Assert.True(++calls < 5000); }
        Assert.Contains(heard, e => e.Kind == FlightEventKind.WarpLimited && e.Message.Contains("Store")); Assert.Equal(goal, s.Clock.CurrentSeconds, 6); Assert.Equal(1, s.RequestedWarp);
        s.WarpTo(goal + 40000); s.Tick(); s.ChangeWarp(-1); s.Tick(); Assert.Null(s.WarpTarget);
    }

    [Fact]
    public void WarpStopsShortOfAnotherCraft()
    {
        var s = Meet("top", 60, 0, .8); var heard = Listen(s); s.Tick(); s.RequestedWarp = 10000;
        for (int i = 0; i < 4000 && s.Crafts.Count == 2 && !heard.Any(e => e.Kind == FlightEventKind.Collision); i++)
        { s.Tick(); if (s.RequestedWarp < 10) s.RequestedWarp = 10; }
        output.WriteLine(string.Join(" | ", heard.Select(e => e.Message)));
        Assert.Contains(heard, e => e.Kind == FlightEventKind.WarpLimited && e.Message.Contains("Store"));
        Assert.Contains(heard, e => e.Kind is FlightEventKind.Collision or FlightEventKind.PortsCaught);
    }
}
