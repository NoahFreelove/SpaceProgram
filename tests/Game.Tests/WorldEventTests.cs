using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>The authored universe events do what docs/UNIVERSE-EVENTS.md says, whenever they are begun.</summary>
public class WorldEventTests
{
    private const double Day = 21600;
    private static readonly string[] Story = ["first-light", "strays", "ring-maker", "visitor"];
    private static ContentDatabase Content => TestWorld.Content;
    private static WorldDefinition Sol => Content.Get<WorldDefinition>("systems", "sol");
    private static WorldEventSet Set(string id) => Content.Get<WorldEventSet>("events", id);

    private sealed record Sky(StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies)
    {
        internal void RunTo(double seconds)
        {
            while (Clock.CurrentSeconds < seconds) Vessels.Advance(Math.Clamp((long)Math.Ceiling((seconds - Clock.CurrentSeconds) / .02), 1, 1000000));
        }
        internal string Phases() => string.Join(' ', Bodies.Events!.States.Select(s => $"{s.Id}:{s.Phase}{s.Detail}"));
    }
    private static Sky Empty() { var system = Sol.Build(); var clock = new SimClock(.02); var vessels = new SimulationModeController(clock); return new(system, clock, vessels, new(system, clock, vessels, 0x14)); }
    private static Sky Play(string set, double startDay, double days, string? flag = null)
    {
        var sky = Empty(); sky.RunTo(startDay * Day);
        double start = Set(set).StartFor(sky.System["Terra"], sky.Clock.CurrentSeconds);
        sky.Bodies.AddEvents(Set(set).Build(sky.System, start)); if (flag is not null) sky.Bodies.Events!.SetFlag(flag);
        sky.RunTo(start + days * Day);
        Assert.DoesNotContain(sky.Bodies.Events!.States, s => s.Phase == ScenarioEventPhase.Failed);
        return sky;
    }
    private static double FromCape(Vec3d direction) => Math.Acos(Math.Clamp(Vec3d.Dot(direction, Sol.Site().BodyFixedDirection), -1, 1)) * 600;

    [Fact]
    public void Every_event_set_is_valid_and_no_two_share_an_event()
    {
        foreach (var set in Content.All<WorldEventSet>("events")) { set.Validate(); Assert.NotEmpty(set.Build(Sol.Build()).EventIds); }
        var ids = Story.SelectMany(s => Set(s).Events.OfType<JsonObject>().Select(e => (string)e["id"]!)).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3.7)]
    [InlineData(411.2)]
    public void First_light_crosses_the_dusk_sky_and_spares_the_cape(double startDay)
    {
        var sky = Play("first-light", startDay, 1.02); var terra = sky.System["Terra"];
        var crater = Assert.Single(terra.Craters);
        Assert.InRange(FromCape(crater.BodyFixedDirection), 45, 70); Assert.InRange(crater.RadiusMeters, 600, 1000);
        Assert.True(terra.Terrain!.Value.HeightAt(crater.BodyFixedDirection) > 50);
        double at = sky.Bodies.Events!.States[1].FinishedTick!.Value.Ticks * .02;
        Vec3d up = terra.Rotation!.Value.ToParentRelative(Sol.Site().BodyFixedDirection, at), sun = -terra.AbsolutePosition(at).Normalized();
        Assert.InRange(Math.Asin(Vec3d.Dot(up, sun)) * 180 / Math.PI, -14, -4);
        Assert.Empty(sky.Vessels.Vessels);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(230.4, true)]
    public void The_strays_scar_luna_and_terra_and_the_last_can_be_called_off(double startDay, bool deflected)
    {
        var sky = Play("strays", startDay, 90, deflected ? "stray-five-deflected" : null);
        Assert.Equal(3, sky.System["Luna"].Craters.Count); Assert.Equal(deflected ? 1 : 2, sky.System["Terra"].Craters.Count);
        Assert.All(sky.System["Terra"].Craters, c => { Assert.True(FromCape(c.BodyFixedDirection) > 400); Assert.True(sky.System["Terra"].Terrain!.Value.HeightAt(c.BodyFixedDirection) > 0); });
        Assert.All(sky.System["Luna"].Craters, c => Assert.InRange(c.RadiusMeters, 3000, 9100));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(77.7)]
    [InlineData(640.1)]
    public void Morsel_becomes_a_ring_clear_of_goliath_and_forge(double startDay)
    {
        var sky = Play("ring-maker", startDay, 12); var goliath = sky.System["Goliath"];
        Assert.DoesNotContain(sky.System.Bodies, b => b.Name == "Morsel"); Assert.Contains(sky.System.Bodies, b => b.Name == "Crumb");
        var ring = Assert.Single(sky.Bodies.DebrisFields); Assert.Same(goliath, ring.Parent); Assert.Equal(1000, ring.Particles.Count);
        Assert.All(ring.Particles, p => { Assert.True(p.Orbit.PeriapsisRadius > goliath.AtmosphereTopRadius); Assert.True(p.Orbit.ApoapsisRadius < sky.System["Forge"].Orbit!.Value.PeriapsisRadius); });
        sky.RunTo(sky.Clock.CurrentSeconds + 2000 * Day); Assert.Equal(1000, ring.Particles.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(333.3)]
    public void The_visitor_breaks_luna_and_changes_the_year(double startDay)
    {
        var sky = Play("visitor", startDay, 850); var terra = sky.System["Terra"];
        Assert.DoesNotContain(sky.System.Bodies, b => b.Name == "Luna");
        Assert.Equal(["Luna Minor"], terra.Children.Select(b => b.Name));
        var ring = Assert.Single(sky.Bodies.DebrisFields); Assert.Same(terra, ring.Parent); Assert.Equal(900, ring.Particles.Count);
        Assert.All(ring.Particles, p => Assert.True(p.Orbit.PeriapsisRadius > 5 * terra.Radius));
        double year = terra.Orbit!.Value.Period / Sol.Build()["Terra"].Orbit!.Value.Period - 1;
        Assert.InRange(year, .003, .02); Assert.InRange(terra.Orbit.Value.Eccentricity, .001, .01);
        var visitor = sky.System["Visitor"]; Assert.Same(sky.System.Root, visitor.Parent); Assert.True(visitor.Orbit!.Value.PeriapsisRadius > 4 * sky.System.Root.Radius);
        Assert.Empty(sky.Bodies.NBodyWindows);
        sky.RunTo(sky.Clock.CurrentSeconds + 3000 * Day);
        string save = SaveGame.Save(sky.System, sky.Clock, sky.Vessels, sky.Bodies); var loaded = SaveGame.Load(save);
        Assert.Equal(save, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));
    }

    /// <summary>The epilogue is read over views of whatever sky a career ends with: a camera inside a world or turned away from its subject shows nothing.</summary>
    [Theory]
    [InlineData(null, 0, null)]
    [InlineData(null, 211.4, null)]
    [InlineData("strays", 90, null)]
    [InlineData("visitor", 850, null)]
    [InlineData("visitor", 850, "luna-pushed")]
    public void Every_ending_has_something_to_look_at(string? set, double days, string? flag)
    {
        Sky sky; if (set is null) { sky = Empty(); sky.RunTo(days * Day); } else sky = Play(set, 0, days, flag);
        foreach (string? moon in new[] { "Luna", null, "Never Heard Of It" })
            for (int hour = 0; hour < 12; hour++)
            {
                sky.RunTo(sky.Clock.CurrentSeconds + Day * .21); var views = new EndingViews(sky.System, sky.Clock, sky.Bodies.DebrisFields, "Terra", moon);
                var subject = views.Moon ?? (views.Ring > 0 ? views.Home : views.Piece ?? views.Home); double now = sky.Clock.CurrentSeconds;
                Assert.Equal(moon == "Luna" && sky.System.Bodies.Any(b => b.Name == "Luna"), views.Moon is not null); Assert.Equal(sky.Bodies.DebrisFields.Count > 0, views.Ring > 0);
                foreach (double aspect in new[] { 4 / 3.0, 16 / 9.0, 64 / 27.0 }) foreach (double seconds in new[] { 0.0, 30, 300 })
                {
                    Seen(views.Luna(seconds, aspect), subject, aspect); Seen(views.Away(seconds, aspect), views.Home, aspect); Whole(views.Ground(seconds, aspect));
                }
                void Whole(Framing f)
                {
                    Assert.Equal(1, f.Look.Length, 9); Assert.Equal(1, f.Up.Length, 9); Assert.Equal(0, Vec3d.Dot(f.Look, f.Up), 9);
                    foreach (var body in sky.System.Bodies) Assert.True((f.Eye - body.AbsolutePosition(now)).Length > body.Radius * 1.01, body.Name);
                }
                void Seen(Framing f, CelestialBody body, double aspect)
                {
                    Whole(f); Vec3d to = body.AbsolutePosition(now) - f.Eye; double ahead = Vec3d.Dot(to, f.Look), half = ahead * Math.Tan(f.FieldOfView / 2);
                    Assert.True(ahead > 0); Assert.InRange(Vec3d.Dot(to, Vec3d.Cross(f.Look, f.Up)) / half / aspect, .2, .6); Assert.InRange(Vec3d.Dot(to, f.Up) / half, -.5, .5);
                }
            }
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(0, 700)]
    [InlineData(333.3, 400)]
    public void A_push_in_time_saves_luna(double startDay, double pushedAfterDays)
    {
        var sky = Empty(); sky.RunTo(startDay * Day); double start = sky.Clock.CurrentSeconds;
        sky.Bodies.AddEvents(Set("visitor").Build(sky.System, start));
        sky.RunTo(start + pushedAfterDays * Day); sky.Bodies.Events!.SetFlag("luna-pushed"); sky.RunTo(start + 850 * Day);
        var luna = sky.System["Luna"]; Assert.Equal("Terra", luna.Parent!.Name); Assert.InRange(luna.Orbit!.Value.Eccentricity, 0, .6);
        Assert.Equal("event-expired", sky.Bodies.Events.States.Single(s => s.Id == "luna-breaks").Rule);
        Assert.InRange(luna.Orbit.Value.PeriapsisRadius, 2e6, 2e7); Assert.Empty(sky.Bodies.DebrisFields);
    }

    [Fact]
    public void All_four_sets_share_one_world_with_a_craft_in_it_and_survive_a_save()
    {
        var session = new FlightSession(Content, Sol, TestWorld.Launcher(), LaunchKind.Orbit); var news = new List<FlightEvent>();
        void Listen(FlightSession s) => s.EventRaised += e => { if (e.Kind is FlightEventKind.WorldEvent or FlightEventKind.BodyImpact) news.Add(e); };
        Listen(session); foreach (string set in Story) { Assert.False(session.HasEvents(set)); session.AddEvents(set); Assert.True(session.HasEvents(set)); }
        Assert.Throws<System.IO.InvalidDataException>(() => session.AddEvents("strays"));
        void Run(double days) { while (session.Clock.CurrentSeconds < days * Day) { session.RequestedWarp = 1000000; session.Tick(); } }
        Run(40); string save = session.Save(); session = FlightSession.Load(Content, save); Assert.Equal(save, session.Save()); Listen(session);
        // The last of them brings the Visitor in; CampaignStoryTests rides through what it does.
        Run(830); Assert.Contains(session.System.Bodies, b => b.Name == "Visitor");
        Assert.Equal(Story.SelectMany(s => Set(s).Headlines!.Keys).Except(["luna-pushed", "visitor-passes", "luna-breaks", "visitor-gone"]).Order(), news.Select(n => n.Subject).Order());
        Assert.Equal(["first-light", "first-light-strike"], news.Take(3).Select(n => n.Subject).Where(n => n.StartsWith("first")));
        Assert.Contains(news, n => n is { Subject: "first-light-strike", Kind: FlightEventKind.BodyImpact });
        Assert.Equal(VesselMode.Rails, session.Vessel.Mode); Assert.Equal("Terra", session.Vessel.Parent.Name);
    }

    [Fact]
    public void News_worth_seeing_drops_out_of_warp()
    {
        var session = new FlightSession(Content, Sol, TestWorld.Launcher(), LaunchKind.Orbit); session.AddEvents("first-light");
        while (session.Clock.CurrentSeconds < Day) { if (session.RequestedWarp == 1) session.RequestedWarp = 100; session.Tick(); if (session.RequestedWarp == 1) break; }
        Assert.InRange(session.Clock.CurrentSeconds, 9000, 9900);
        var set = Set("first-light"); var terra = Sol.Build()["Terra"]; double day = set.StartFor(terra, 1.5 * Day);
        Assert.InRange(day / Day, 2.0, 2.02); Assert.Equal(0, set.StartFor(terra, 5000)); Assert.Equal(day / 2, set.StartFor(terra, 9200), 3); Assert.Equal(777, Set("strays").StartFor(terra, 777));
    }
}
