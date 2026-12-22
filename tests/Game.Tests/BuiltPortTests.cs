using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Two docking ports built onto each other in the hangar: a mother ship and the lander it carries.</summary>
public sealed class BuiltPortTests
{
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    /// <summary>A pod for one with a lander for two on its nose, each with tanks, engine and thrusters of its own.</summary>
    private static readonly CraftDesign Mother = new("mother", "Mother", [
        new("pod", "command-S"), new("door", "dock-S", "pod", DesignSocket.Top), new("hatch", "dock-S", "door", DesignSocket.Top), new("cabin", "command-S", "hatch", DesignSocket.Top),
        new("larder", "tank-S-short", "cabin", DesignSocket.Top), new("puffs", "rcs-block", "larder", DesignSocket.Side, 45, .3, 4), new("jug", "mono-side", "larder", DesignSocket.Side, 90, .3),
        new("tank", "tank-S", "pod"), new("engine", "vacuum-S", "tank"), new("jets", "rcs-block", "tank", DesignSocket.Side, 45, 1, 4), new("flask", "mono-side", "tank", DesignSocket.Side, 90, .6)]);
    private static CompiledDesign Made(CraftDesign design) { var made = DesignCompiler.Compile(design, CraftDesignTests.Catalog); Assert.True(made.CanFly, string.Join(" ", made.Issues.Select(i => i.Message))); return made; }
    private static FlightSession Flying()
    { var s = new FlightSession(TestWorld.Content, TestWorld.World, new CraftLoadout(Made(Mother).Blueprint!), LaunchKind.Orbit, "Mother"); s.Stage(); s.Tick(); return s; }
    private static void Run(FlightSession s, double seconds, Func<bool>? until = null) { for (int i = 0; i < seconds * 50 && until?.Invoke() != true; i++) s.Tick(); }

    [Fact]
    public void TheHangarSaysWhatWillComeApart()
    {
        var note = Assert.Single(Made(Mother).Issues, i => i.Code == "ports-joined"); Assert.Equal(IssueSeverity.Info, note.Severity); Assert.Equal("hatch", note.PartId);
        // Cabin, tank, four thrusters and a bottle.
        Assert.Contains("7 parts above", note.Message, StringComparison.Ordinal); Assert.Contains("Periwinkle Capsule", note.Message, StringComparison.Ordinal); Assert.Contains("on their own", note.Message, StringComparison.Ordinal);
        var dead = Made(Mother with { Parts = Mother.Parts.Where(p => p.Id is not ("cabin" or "puffs" or "jug")).Select(p => p.Id == "larder" ? p with { Parent = "hatch" } : p).ToArray() });
        Assert.Contains("Nobody can fly", Assert.Single(dead.Issues, i => i.Code == "ports-joined").Message, StringComparison.Ordinal);
    }

    [Theory, InlineData("door"), InlineData("hatch")]
    public void TheyLetGoAndMeetAgain(string port)
    {
        var s = Flying(); var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; double mass = s.Vessel.MassKg; Assert.True(s.Undock(port)); Assert.Equal(2, s.Crafts.Count);
        var other = s.Crafts.Single(c => c != s.Active); Assert.Equal("Mother", s.Active.VesselName); Assert.Equal("Mother B", other.VesselName); Assert.False(other.IsDebris); Assert.Equal(8, other.Loadout.Parts.Count);
        Assert.Equal(mass, s.Vessel.MassKg + other.Vessel.MassKg, 6); Assert.Contains(heard, e => e is { Kind: FlightEventKind.Undocked, Data: "Mother B" }); Assert.Equal("Mother B", s.Target);
        Assert.Single(FlightSession.FreePorts(s.Active)); Assert.Single(FlightSession.FreePorts(other));
        double At() => (other.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Position - s.Telemetry.Position).Length;
        double then = At(); Run(s, 10); Assert.InRange(At() - then, 1.5, 4); Assert.DoesNotContain(heard, e => e.Kind is FlightEventKind.Collision or FlightEventKind.Damaged);
        // Docked again they are an ordinary pair, with names and stores of their own.
        DockingFlightTests.Put(s, "Mother B", "hatch", "door", 1, 0, .2); Run(s, 60, () => s.Crafts.Count == 1); Assert.Equal(["Mother B"], s.DockedHere); Assert.True(s.SwitchTo("Mother B")); Assert.True(s.Undock("hatch"));
        Assert.Equal(["Mother", "Mother B"], s.Crafts.Select(c => c.VesselName).Order()); string text = s.Save(); Assert.Equal(text, FlightSession.Load(TestWorld.Content, text).Save());
    }

    [Fact]
    public void TheBooksOpenALineForTheLander()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site); string other = c.Candidates[0].Id; c.Hire(other);
        var s = c.BeginFlight(new(new CraftLoadout(Made(Mother).Blueprint!), "Mother", ["rendell", other])); double cost = c.State.Flight!.Cost; void Go(double seconds) { for (int i = 0; i < seconds * 50; i++) { s.Tick(); c.Observe(s); } }
        s.Stage(); Go(1); Assert.True(s.Undock("door")); Go(1); var line = Assert.Single(c.State.Vessels).Value;
        // One seat in the pod: whoever was second on the list sat in the lander.
        Assert.Equal(("Mother B", other), (line.Name, line.Crew.Single())); Assert.Equal(["rendell"], c.State.Flight.Crew); Assert.Equal(CrewStatus.Away, c.State.Crew[other].Status); Assert.Equal("Mother B", c.State.Crew[other].Vessel);
        Assert.Equal(cost, c.State.Flight.Cost + line.Cost, 6); Assert.True(line.Cost > 0 && c.State.Flight.Cost > 0);
        Assert.True(s.SwitchTo("Mother B")); Go(.1); Assert.Equal("Mother B", c.State.Flight.Vessel); Assert.Equal([other], c.State.Flight.Crew); Assert.Equal(["Mother"], c.State.Vessels.Keys);
        string save = c.Save(s); c = Campaign.Load(Content, save, out var back); s = back!; Assert.Equal(save, c.Save(s));
        c.EndFlight(s); Assert.Equal(["Mother", "Mother B"], c.State.Vessels.Keys.Order()); s = c.ResumeFlight("Mother"); Assert.Equal(2, s.Crafts.Count); Assert.Equal(["rendell"], c.State.Flight!.Crew);
    }
}
