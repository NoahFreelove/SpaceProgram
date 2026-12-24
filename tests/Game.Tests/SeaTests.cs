using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Sim;
using Game.Client;
using Game.Client.Flight;
using Game.Client.Visuals;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Game.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The sea moves in the picture and nowhere else. What is drawn has to be the same water for the hull and for the eye, wherever and whenever one looks.</summary>
public sealed class SeaTests(ITestOutputHelper output)
{
    private const double Radius = 6.0e5; private static readonly OceanAppearance Look = new([.1f, .35f, .45f], [.03f, .12f, .28f]);
    private static SeaSwell Sea(double time, Vec3d? at = null, OceanAppearance? look = null) { var sea = new SeaSwell("Terra", look ?? Look, Radius, 9.81); sea.Set((at ?? Vec3d.UnitZ).Normalized(), time, 1); return sea; }
    private static readonly Vec3d[] Places = [new Vec3d(.1, .2, 1).Normalized() * Radius, new Vec3d(-1, .3, .4).Normalized() * Radius, new Vec3d(.3, -1, .2).Normalized() * Radius, new Vec3d(1, .2, 1.0002).Normalized() * Radius];

    [Fact]
    public void ShadersAndCodeAgreeOnTheSea()
    {
        string all = ShaderProgram.Load("waves.comp") + ShaderProgram.Load("sea.frag"); double Number(string name) => double.Parse(Regex.Match(all, $@"\b{name} = ([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.Equal(SeaSwell.Each, Number("EACH")); Assert.Equal(SeaSwell.Choppy, Number("CHOPPY")); Assert.Equal(SeaSwell.Choppy, Number("STRETCH")); Assert.Equal(SeaSwell.Groups, Number("GROUPS")); Assert.Equal(SeaSwell.Halvings, Number("HALVINGS"));
        Assert.Equal(SeaSwell.Texels, Number("WAVE_TEXELS")); Assert.Equal(SeaSwell.Texels, Number("TEXELS")); Assert.Equal(SeaSwell.Seam, Number("SEAM")); Assert.Equal(SceneRenderer.MostHulls, Number("HULLS")); Assert.Equal(SceneRenderer.MostMarks, Number("MARKS")); Assert.Equal(SceneRenderer.PatternLayers - 1, Number("FOAM"));
        // Turned, a square meets itself again after as many squares as places are counted by.
        var turn = Regex.Match(all, @"TURN = mat2\((-?\d+)\.0, (-?\d+)\.0, (-?\d+)\.0, (-?\d+)\.0\) / (\d+)\.0"); int[] n = [.. turn.Groups.Values.Skip(1).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture))];
        Assert.Equal(SeaSwell.Round, n[4]); Assert.Equal(n[4] * n[4], n[0] * n[0] + n[1] * n[1]); Assert.Equal(n[0], n[3]); Assert.Equal(n[1], -n[2]);
    }

    /// <summary>The graphics card adds up the same waves in single precision, from what it is told. A hull lies on the water that is drawn.</summary>
    [Fact]
    public void AHullIsOnTheWaterThatIsDrawn()
    {
        var waves = new Vector4[SeaSwell.Groups * SeaSwell.Each]; var origins = new Vector4[SeaSwell.Groups]; double most = 0, worst = 0;
        foreach (double time in new[] { 0, 1234.5, 86400 * 365.0 * 80 }) foreach (var place in Places)
        {
            var sea = Sea(time, place); sea.Write(waves); Vec3d d = place.Normalized(); var (east, north, east2, north2, second) = SeaSwell.Lay(d, Radius);
            for (int i = 0; i < 20; i++)
            {
                // The card knows the point below the camera and how far the pixel is from there.
                Vec3d far = (east * (37.7 * i) + north * (-21.3 * i)), at = place + far; SeaSwell.Origins(place, origins); if (second > 0) { at = place; far = Vec3d.Zero; }
                float Up(Vec3d e, Vec3d n)
                {
                    float sum = 0; for (int g = 0; g < 3; g++)
                    {
                        float per = (float)(1 / SeaSwell.Period(g)); var local = new Vector3(origins[g].X, origins[g].Y, origins[g].Z) + V(far) * per; float u = Vector3.Dot(V(e), local), v = Vector3.Dot(V(n), local);
                        for (int k = g * SeaSwell.Each; k < (g + 1) * SeaSwell.Each; k++) { float turns = waves[k].X * u + waves[k].Y * v; sum += waves[k].Z * MathF.Cos(MathF.Tau * (turns - MathF.Floor(turns)) - waves[k].W); }
                    }
                    return sum;
                }
                double drawn = Up(east, north) * (1 - second) + (second > 0 ? Up(east2, north2) * second : 0), lies = Vec3d.Dot(sea.At(at, 0).Shift, d); most = Math.Max(most, Math.Abs(lies)); worst = Math.Max(worst, Math.Abs(drawn - lies));
            }
        }
        output.WriteLine($"waves up to {most:N2} m, apart by {worst * 1000:N2} mm"); Assert.True(most > .3); Assert.InRange(worst, 0, .01);
        static Vector3 V(Vec3d v) => CameraRelative.ToRenderDirection(v);
    }

    /// <summary>After a century a wave still runs on evenly from picture to picture: its phase is worked out from the time, and does not grow coarse.</summary>
    [Theory, InlineData(0), InlineData(86400 * 365.0), InlineData(86400 * 365.0 * 100)]
    public void WavesRunOnEvenlyHoweverOldTheGame(double start)
    {
        const double Frame = 1 / 60.0;
        foreach (var place in Places)
        {
            var heights = Enumerable.Range(0, 40).Select(i => Vec3d.Dot(Sea(start + i * Frame, place).At(place, .5).Shift, place.Normalized())).ToArray();
            for (int i = 1; i < heights.Length; i++) Assert.InRange(Math.Abs(heights[i] - heights[i - 1]), 0, 4 * Frame);
            // Water is never thrown: what changes its speed is less than its weight.
            for (int i = 1; i < heights.Length - 1; i++) Assert.InRange(Math.Abs(heights[i + 1] - 2 * heights[i] + heights[i - 1]) / (Frame * Frame), 0, 9.81);
        }
    }

    /// <summary>One step along the water is a step in the waves too, also where one side of the cube they are laid on meets the next.</summary>
    [Fact]
    public void WavesRunOnFromPlaceToPlace()
    {
        var sea = Sea(5000);
        foreach (var (from, way) in new[] { (new Vec3d(1, .2, 1), new Vec3d(-1, 0, 1)), (new Vec3d(.3, 1, 1), new Vec3d(0, -1, 1)), (new Vec3d(-1, 1, .1), new Vec3d(1, 1, 0)), (new Vec3d(.1, .2, 1), new Vec3d(1, 0, 0)) })
        {
            Vec3d d = from.Normalized(), along = (way - d * Vec3d.Dot(way, d)).Normalized(); double? last = null;
            for (double x = -900; x <= 900; x += .5) { Vec3d at = (d * Radius + along * x).Normalized() * Radius; double h = Vec3d.Dot(sea.At(at, .5).Shift, at.Normalized()); if (last is { } before) Assert.InRange(Math.Abs(h - before), 0, .45); last = h; }
        }
    }

    /// <summary>The picture keeps its waves when the camera moves on and the place they are counted from moves with it.</summary>
    [Fact]
    public void TheCameraDoesNotTakeTheWavesWithIt()
    {
        var a = new Vector4[SeaSwell.Groups]; var b = new Vector4[SeaSwell.Groups]; Vec3d step = new(137.25, -811.5, 2963.75);
        foreach (var place in Places)
        {
            SeaSwell.Origins(place, a); SeaSwell.Origins(place + step, b);
            for (int g = 0; g < SeaSwell.Groups; g++) for (int i = 0; i < 3; i++)
            {
                double moved = (i == 0 ? step.X : i == 1 ? step.Y : step.Z) / SeaSwell.Period(g), miss = (b[g][i] - a[g][i] - moved) / SeaSwell.Round; Assert.InRange(a[g][i], 0, SeaSwell.Round); Assert.InRange(Math.Abs(miss - Math.Round(miss)), 0, 1e-6);
            }
        }
    }

    [Fact]
    public void WindMakesTheSeaAndHasteOrIceLayItDown()
    {
        double Mean(OceanAppearance look) => Enumerable.Range(0, 60).Average(i => Sea(i * 7200, look: look).Height); double calm = Mean(Look with { Wind = 2 }), usual = Mean(Look), rough = Mean(Look with { Wind = 11 }), still = Mean(Look with { Waves = 0, Swell = 0 });
        output.WriteLine($"{calm:N2} {usual:N2} {rough:N2}"); Assert.True(calm < usual && usual < rough); Assert.Equal(0, still); Assert.InRange(usual, .4, 2);
        var hours = Enumerable.Range(0, 200).Select(i => Sea(i * 3600).Wind).ToArray(); Assert.True(hours.Max() > 1.6 * hours.Min()); Assert.InRange(hours.Max(), 0, 1.76 * Look.Wind);
        Assert.Equal(1, SeaRide.WavesAt(1)); Assert.InRange(SeaRide.WavesAt(4), .3, .9); Assert.Equal(0, SeaRide.WavesAt(100)); var sea = Sea(100); sea.Set(Vec3d.UnitZ, 100, 0); Assert.Equal(0, sea.Height); Assert.Equal(Vec3d.Zero, sea.At(Places[0], 0).Shift);
        // Nothing moves under ice, nor on dry land.
        Assert.True(SeaSwell.Thawed(400, -20, -2) <= 0); Assert.Equal(400, SeaSwell.Thawed(400, 20, -2)); Assert.Equal(400, SeaSwell.Thawed(400, -90, null)); sea = Sea(100); Assert.Equal(0, sea.Shoal(-1)); Assert.InRange(sea.Shoal(50), .99, 1);
    }

    // ---- hulls -------------------------------------------------------------

    internal static readonly PartCatalog Catalog = new(TestWorld.Content);
    internal static FlightSession Afloat(DesignPart[] parts, int hulls)
    {
        var world = TestWorld.World with { LaunchSites = [new("sea", "At sea", "Terra", 0, 150)] }; var s = new FlightSession(TestWorld.Content, world, Catalog.Build(new("test", "Test", parts)), LaunchKind.Descent, "Swimmer", "sea");
        var craft = s.Active.Loadout; craft.State = craft.State with { Tanks = [.. craft.State.Tanks.Select(x => x with { MassKg = 0 })] }; s.Controller.SetMassProperties(s.Vessel, craft.Mass()); s.Deploy("chute");
        for (int i = 0; i < 60000 && !s.Active.Afloat; i++) s.Tick(); Assert.True(s.Active.Afloat); while (s.Crafts.Count < hulls) { Assert.True(s.Stage()); for (int i = 0; i < 150; i++) s.Tick(); }
        for (int i = 0; i < 2000; i++) s.Tick(); return s;
    }
    internal static readonly DesignPart[] Capsule = [new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top)];
    private static readonly DesignPart[] Pieces = [.. Capsule, new("d", "decoupler-S", "pod"), new("t", "tank-S-long", "d"), new("d2", "decoupler-S", "t"), new("t2", "tank-S-long", "d2")];
    internal static PlanetAppearance Looks(CelestialBody body) => FlightView.AppearanceOf(TestWorld.Content, body);
    internal static Vec3d Above(FlightSession s, double metres) { Vec3d middle = s.Vessel.Parent.AbsolutePosition(s.Clock.CurrentSeconds), at = FlightView.SteadyPosition(s, s.Vessel, 1); return at + (at - middle).Normalized() * metres; }

    /// <summary>The craft goes up and down in the picture. In the flight, and in what is saved of it, it does not.</summary>
    [Fact]
    public void WavesMoveThePictureAndNotTheFlight()
    {
        var s = Afloat(Capsule, 1); string save = s.Save(); var other = FlightSession.Load(TestWorld.Content, save); var ride = SeaRide.Of(s); var heave = new List<double>(); double lean = 0; QuatD? turned = null; Vec3d? before = null;
        for (int i = 0; i < 1500; i++)
        {
            ride.Update(s, Above(s, 12), 1, true, Looks); var (shift, turn) = ride.Moved(s.Vessel); Vec3d up = s.Telemetry.Up; heave.Add(Vec3d.Dot(shift, up)); lean = Math.Max(lean, Math.Acos(Math.Clamp(Vec3d.Dot(turn.Rotate(up), up), -1, 1)) * 180 / Math.PI);
            // Evenly, without a jolt from one picture to the next.
            if (before is { } b) Assert.InRange((shift - b).Length, 0, .08); if (turned is { } q) Assert.InRange(2 * Math.Acos(Math.Min(1, Math.Abs(QuatD.Dot(q, turn)))) * 180 / Math.PI, 0, 1.5); (before, turned) = (shift, turn); s.Tick(); other.Tick();
        }
        output.WriteLine($"heaves {heave.Max() - heave.Min():N2} m, leans up to {lean:N1} degrees"); Assert.InRange(heave.Max() - heave.Min(), .3, 5); Assert.InRange(lean, 1, 30); Assert.Equal(other.Save(), s.Save());
        ride.Update(s, Above(s, 50000), 1, true, Looks); Assert.Equal(Vec3d.Zero, ride.Moved(s.Vessel).Shift);
    }

    [Fact]
    public void NothingBobsWhileTimeRushes()
    {
        var s = Afloat(Capsule, 1); var ride = SeaRide.Of(s); for (int i = 0; i < 60; i++) { s.RequestedWarp = 100; s.Tick(); ride.Update(s, Above(s, 12), 1, true, Looks); }
        Assert.Equal(100, s.AppliedWarp); Assert.InRange(ride.Moved(s.Vessel).Shift.Length, 0, 1e-6);
    }

    /// <summary>Two that touch move as one: the picture never pushes them into each other.</summary>
    [Fact]
    public void HullsThatTouchMoveTogether()
    {
        var s = Afloat(Pieces, 3); var ride = SeaRide.Of(s); double worst = 0, moved = 0; var pairs = s.Crafts.SelectMany(a => s.Crafts.TakeWhile(b => b != a).Select(b => (A: a, B: b))).ToArray(); Assert.Equal(3, pairs.Length);
        var still = pairs.Select(p => Deep(s, p.A, p.B, false)).ToArray();
        for (int i = 0; i < 600; i++)
        {
            ride.Update(s, Above(s, 12), 1, true, Looks); moved = Math.Max(moved, ride.Moved(s.Vessel).Shift.Length); for (int k = 0; k < pairs.Length; k++) worst = Math.Max(worst, Deep(s, pairs[k].A, pairs[k].B, true) - still[k]); s.Tick();
        }
        output.WriteLine($"in contact by {string.Join(", ", still.Select(x => x.ToString("N3")))} m, drawn deeper by {worst:N3} m at most, moved by {moved:N2} m"); Assert.True(moved > .15); Assert.InRange(worst, 0, .06);
    }
    private static double Deep(FlightSession s, FlightCraft a, FlightCraft b, bool drawn)
    {
        QuatD ta = drawn ? FlightView.RenderAttitude(s, a.Vessel, 1) : FlightView.SteadyAttitude(s, a.Vessel, 1), tb = drawn ? FlightView.RenderAttitude(s, b.Vessel, 1) : FlightView.SteadyAttitude(s, b.Vessel, 1); Vec3d gap = drawn ? FlightView.RenderPosition(s, a.Vessel, 1) - FlightView.RenderPosition(s, b.Vessel, 1) : FlightView.SteadyPosition(s, a.Vessel, 1) - FlightView.SteadyPosition(s, b.Vessel, 1); var hits = new List<HullContact>();
        HullShape.Meet(new(a.Loadout.Hull(a.GearDeployed), gap - ta.Rotate(a.Vessel.CenterOfMass), ta), new(b.Loadout.Hull(b.GearDeployed), -tb.Rotate(b.Vessel.CenterOfMass), tb), 0, hits); return hits.Count == 0 ? 0 : hits.Max(h => h.Depth);
    }

    [Theory, InlineData("\"wind\": 80", "ocean.wind"), InlineData("\"foam\": -1", "ocean.foam"), InlineData("\"clarity\": 0", "ocean.clarity"), InlineData("\"swell\": 60", "ocean.swell"), InlineData("\"waves\": 9", "ocean.waves"), InlineData("\"wind\": 3, \"foam\": 0", null)]
    public void AModDescribesItsSea(string words, string? wrong)
    {
        string mods = Path.Combine(Path.GetTempPath(), "sea-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(mods, "a", "planets")); File.WriteAllText(Path.Combine(mods, "a", "pack.json"), """{ "id": "a", "name": "A", "version": "1" }""");
            File.WriteAllText(Path.Combine(mods, "a", "planets", "pond.json"), $$"""{ "id": "pond", "kind": "Rocky", "ocean": { "shallowColor": [0.1, 0.3, 0.4], "deepColor": [0, 0.1, 0.2], {{words}} } }"""); var content = PlayableContent.Load([mods], GameRules.Create());
            if (wrong is null) Assert.Empty(content.Issues); else Assert.Contains(wrong, Assert.Single(content.Issues).Message, StringComparison.Ordinal);
        }
        finally { Directory.Delete(mods, true); }
    }
}

/// <summary>Needs the interface, and there is only one of those.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class SeaFoamTests
{
    /// <summary>A splash leaves foam on the water. The same fall on land leaves none.</summary>
    [Theory, InlineData(0, 150, true), InlineData(0, 136.6, false)]
    public void OnlyWaterKeepsFoam(double latitude, double longitude, bool sea)
    {
        using var probe = new ScreenProbe(); var world = TestWorld.World with { LaunchSites = [new("there", "There", "Terra", latitude, longitude)] }; var s = new FlightSession(TestWorld.Content, world, SeaTests.Catalog.Build(new("test", "Test", SeaTests.Capsule)), LaunchKind.Descent, "Swimmer", "there"); s.Deploy("chute");
        using var visuals = new FlightVisuals(probe.Services); int most = 0; for (int i = 0; i < 60000 && s.Vessel.Mode != VesselMode.Landed; i++) { s.Tick(); if (s.Telemetry.AltitudeTerrain < 200) visuals.Update(s); }
        for (int i = 0; i < 100; i++) { s.Tick(); visuals.Update(s); most = Math.Max(most, visuals.StainCount); } Assert.Equal(sea, most > 0); if (!sea) return;
        for (int i = 0; i < 50 * 240; i++) { s.Tick(); visuals.Update(s); } Assert.Equal(0, visuals.StainCount);
    }
}
