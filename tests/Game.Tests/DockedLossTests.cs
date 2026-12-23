using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Craft that are docked when something happens to one of them: what is still whole flies on.</summary>
public sealed class DockedLossTests(ITestOutputHelper output)
{
    private static void Run(FlightSession s, double seconds, Func<bool>? until = null) { for (int i = 0; i < seconds * 50 && until?.Invoke() != true; i++) s.Tick(); }
    private static FlightSession Pair(string port = "top", CraftLoadout? ship = null, CraftLoadout? store = null)
    { var s = DockingFlightTests.Meet(port, 1, 0, .2, ship: ship, store: store); Run(s, 60, () => s.Crafts.Count == 1); Assert.Single(s.Crafts); Run(s, 2); return s; }
    private static List<FlightEvent> Listen(FlightSession s) { var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; return heard; }
    /// <summary>Burns one part away in the next tick.</summary>
    internal static void Burn(FlightSession s, int part) { var l = s.Active.Loadout; l.Status[part].TemperatureK = 9000; l.Warm = true; s.Tick(); }
    private static int Seat(CraftLoadout l, int section) => l.Assembly.Sections[section].Parts.First(i => l.Parts[i].Definition.IsCommand);
    private void Tell(IEnumerable<FlightEvent> heard, FlightSession s) =>
        output.WriteLine(string.Join(" | ", heard.Select(e => $"{e.Kind} {e.Subject}: {e.Message}")) + "\n" + string.Join(", ", s.Crafts.Select(c => $"{c.VesselName} {c.Loadout.Parts.Count} parts {c.Condition}{(c.IsDebris ? " debris" : "")}")));

    [Theory, InlineData("top"), InlineData("side"), InlineData("bottom")]
    public void WhenTheFlownCraftIsLostTheOtherOneFliesOn(string port)
    {
        var s = Pair(port); var heard = Listen(s); var l = s.Active.Loadout; var store = l.Assembly.Sections[1].Parts.Select(i => l.Parts[i].Definition.Id).Order().ToArray();
        var twin = FlightSession.Load(TestWorld.Content, s.Save()); Assert.True(twin.Undock("door")); double mass = twin.Crafts.Single(c => c.VesselName == "Store").Vessel.MassKg; Vec3d velocity = s.Telemetry.Velocity; s.Controls.Sas = SasMode.Prograde;
        Burn(s, 0); Tell(heard, s);
        Assert.Equal("Store", s.Active.VesselName); Assert.Equal("Store", s.Vessel.Name); Assert.NotEqual(HullCondition.Destroyed, s.Active.Condition); Assert.True(s.Active.HasControl);
        Assert.Equal(store, s.Active.Loadout.Parts.Select(p => p.Definition.Id).Order()); Assert.Equal(mass, s.Vessel.MassKg, 3); Assert.Empty(s.DockedHere); Assert.Null(s.Active.Loadout.Assembly.Blueprint.Docks);
        Assert.All(s.Crafts.Where(c => c != s.Active), c => Assert.True(c.IsDebris && c.VesselName.StartsWith("Ship debris", StringComparison.Ordinal), c.VesselName)); Assert.Equal(1, s.Crafts.Count(c => !c.IsDebris));
        Assert.Contains(heard, e => e is { Kind: FlightEventKind.Destroyed, Subject: "Ship" }); Assert.Contains(heard, e => e is { Kind: FlightEventKind.CraftSwitched, Subject: "Store", Data: "Ship" });
        Assert.True((s.Telemetry.Velocity - velocity).Length < 5); Assert.NotEmpty(s.Active.Loadout.ActiveEngines);
        // And it does fly: it answers the stick, its engines light, and a save changes nothing.
        s.Controls.Sas = SasMode.Off; s.Controls.Pitch = 1; Run(s, 2); Assert.True(s.Telemetry.AngularVelocityBody.Length > .001); s.Controls.Pitch = 0; s.Controls.Throttle = 1; Run(s, 1); Assert.True(s.Telemetry.ThrustNewtons > 0);
        string text = s.Save(); twin = FlightSession.Load(TestWorld.Content, text); Assert.Equal(text, twin.Save()); Run(s, 1); Run(twin, 1); Assert.Equal(s.Save(), twin.Save());
    }

    [Fact]
    public void WhenAGuestIsLostTheHostFliesOn()
    {
        var s = Pair(); var heard = Listen(s); var l = s.Active.Loadout; int own = l.Assembly.Sections[0].Parts.Count; Burn(s, Seat(l, 1)); Tell(heard, s);
        Assert.Equal("Ship", s.Active.VesselName); Assert.Equal(own, s.Active.Loadout.Parts.Count); Assert.Equal(HullCondition.Intact, s.Active.Condition); Assert.True(s.Active.HasControl); Assert.Empty(s.DockedHere);
        Assert.Contains(heard, e => e is { Kind: FlightEventKind.Destroyed, Subject: "Store" }); Assert.All(s.Crafts.Where(c => c != s.Active), c => Assert.True(c.IsDebris)); Assert.DoesNotContain(s.Crafts, c => c.VesselName == "Store");
    }

    [Fact]
    public void ABurnedPortLetsGoOfItsGuest()
    {
        var s = Pair(); var heard = Listen(s); var l = s.Active.Loadout; int parts = l.Parts.Count; Burn(s, l["door"].Index); Tell(heard, s);
        Assert.Equal(["Ship", "Store"], s.Flyable.Select(c => c.VesselName).Order()); Assert.Equal(parts - 1, s.Crafts.Sum(c => c.Loadout.Parts.Count)); Assert.Equal("Ship", s.Active.VesselName);
        Assert.DoesNotContain(heard, e => e.Kind == FlightEventKind.Destroyed); Assert.True(s.SwitchTo("Store"));
    }

    /// <summary>The tank with the port on it burns: the port stays with the ship, its craft does not, and a leftover is not mistaken for it.</summary>
    [Fact]
    public void ALeftoverPortIsNotTheCraftItCameFrom()
    {
        var s = Pair("side"); var heard = Listen(s); var l = s.Active.Loadout; int tank = l.Assembly.Sections[1].Parts.Single(i => l.Parts[i].Definition.Id == "tank-S-long"); Burn(s, tank); Tell(heard, s);
        Assert.Equal(["Ship", "Store"], s.Flyable.Select(c => c.VesselName).Order()); Assert.Equal("Ship", s.Active.VesselName); Assert.Equal(["Store"], s.DockedHere); Assert.True(s.SwitchTo("Store")); Assert.Equal("Store", s.Active.VesselName); Assert.Equal(2, s.Active.Loadout.Parts.Count);
    }

    [Fact]
    public void WhenNobodyIsLeftItIsOver()
    {
        var s = Pair(); var l = s.Active.Loadout; l.Status[Seat(l, 1)].Broken = true; Burn(s, 0); Assert.Equal(HullCondition.Destroyed, s.Active.Condition);
    }

    /// <summary>Crushed by a blow instead of burned: the wreck is let go, whichever of the two it is.</summary>
    [Theory, InlineData(0, "Store"), InlineData(1, "Ship")]
    public void AWreckIsLetGoAtThePorts(int section, string left)
    {
        var s = Pair(); var heard = Listen(s); var l = s.Active.Loadout; int seat = Seat(l, section), whole = l.Assembly.Sections[1 - section].Parts.Count;
        double hard = 1.05 * PartRules.ImpactSpeed(l.Parts[seat].Definition); s.Crush(s.Active, hard, l.Parts.Select(p => p.Index == seat ? 0.0 : 1 + p.Index).ToArray(), 1); s.Tick(); Tell(heard, s);
        Assert.Equal(left, s.Active.VesselName); Assert.Equal(whole, s.Active.Loadout.Parts.Count); Assert.True(s.Active.HasControl); Assert.Contains(heard, e => e.Kind == FlightEventKind.Destroyed && e.Subject != left && e.Magnitude == hard);
        Assert.Single(s.Flyable);
    }

    [Theory, InlineData("top"), InlineData("side")]
    public void APairThatIsTornApartReallyComesApart(string port)
    {
        var s = Pair(port); var heard = Listen(s); int parts = s.Active.Loadout.Parts.Count; s.Controls.Sas = SasMode.Off;
        s.Controller.SetAttitude(s.Vessel, s.Vessel.Orientation, new(0, 0, 14)); Run(s, .1); Tell(heard, s);
        Assert.Contains(heard, e => e.Kind == FlightEventKind.StructuralFailure); Assert.True(s.Crafts.Count > 1); Assert.Equal(parts, s.Crafts.Sum(c => c.Loadout.Parts.Count)); Assert.True(s.Active.Loadout.Parts.Count < parts);
        Assert.Equal(s.Crafts.Count - 1, heard.Count(e => e.Kind == FlightEventKind.StructuralFailure));
    }

    /// <summary>Three in a row, and the one in the middle goes.</summary>
    [Fact]
    public void LosingTheOneInTheMiddleLeavesTheOthersApart()
    {
        var s = Pair("top"); var third = new FlightSession(TestWorld.Content, TestWorld.World, DockedCraftTests.Ship(), LaunchKind.Orbit, "Third"); Assert.True(third.Stage());
        s = Universe.Launch(third, s.Save(), 0, [], out _); DockingFlightTests.Put(s, "Ship", "side", "door", 1, 0, .2); Run(s, 60, () => s.Crafts.Count == 1); Assert.Single(s.Crafts); var heard = Listen(s);
        Assert.Equal(["Ship", "Store"], s.DockedHere.Order()); var l = s.Active.Loadout; Burn(s, Seat(l, l.Assembly.Sections.Single(x => x.Name == "Store").Index)); Tell(heard, s);
        Assert.Equal(["Ship", "Third"], s.Flyable.Select(c => c.VesselName).Order()); Assert.Equal("Third", s.Active.VesselName); Assert.Empty(s.DockedHere);
    }
}
