using System;
using System.Linq;
using Engine.Core;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Xunit;

namespace Game.Tests;

/// <summary>What the compass over the ball says of a rocket that stands upright: the way it will lean when it is told to.</summary>
public sealed class HeadingTests
{
    private static double Off(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 360));

    [Fact]
    public void OnThePadItReadsWhatTheLessonSays()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var s = new FlightSession(TestWorld.Content, TestWorld.World, new PartCatalog(TestWorld.Content).Build(design)); s.Tick();
            Assert.True(s.Telemetry.PitchDegrees > 89.9); Assert.True(Off(s.Telemetry.HeadingDegrees, 90) < .5, $"{design.Name}: {s.Telemetry.HeadingDegrees:F1}");
        }
    }

    /// <summary>Told to lean right it goes where the compass pointed, and the reading does not jump on the way.</summary>
    [Fact]
    public void LeaningRightGoesWhereItPoints()
    {
        var s = TestWorld.Flight(LaunchKind.Pad); s.Controls.Throttle = 1; s.Controls.Sas = SasMode.Hold; s.Stage(); double lean = 90, before = 90;
        for (int i = 0; i < 1500 && lean > 60; i++)
        {
            s.Controls.Yaw = s.Telemetry.AltitudeTerrain > 100 ? -.3 : 0;   // what the key for "right" does
            s.Tick(); lean = s.Telemetry.PitchDegrees; double heading = s.Telemetry.HeadingDegrees;
            Assert.True(Off(heading, 90) < 12 && Off(heading, before) < 3, $"pitch {lean:F1}, heading {heading:F1}, before {before:F1}"); before = heading;
        }
        Assert.True(lean <= 60);
    }

    [Theory, InlineData(0), InlineData(90), InlineData(200)]
    public void OnceItLeansTheNoseDecides(double way)
    {
        var s = TestWorld.Flight(LaunchKind.Orbit); var t = s.Telemetry;
        double Read(double lean)
        {
            double a = way * Math.PI / 180, l = lean * Math.PI / 180; Vec3d flat = t.North * Math.Cos(a) + t.East * Math.Sin(a), nose = t.Up * Math.Cos(l) + flat * Math.Sin(l);
            s.Controller.SetAttitude(s.Vessel, QuatD.FromToRotation(Vec3d.UnitY, nose), Vec3d.Zero); s.Tick(); return s.Telemetry.HeadingDegrees;
        }
        Assert.True(Off(Read(3), way) < .5); Assert.True(Off(Read(40), way) < .5);
    }
}
