using System;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

public class SoiPredictionOptimizationTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly MethodInfo Prune = typeof(TrajectoryPredictor).GetMethod("RadialRangesDisjoint", Hidden)!;
    private static readonly MethodInfo Scan = typeof(TrajectoryPredictor).GetMethod("FindEntrySeconds", Hidden)!;
    private static readonly MethodInfo Bound = typeof(TrajectoryPredictor).GetMethod("CanBoundScan", Hidden)!;

    [Theory]
    [InlineData(0)]
    [InlineData(.6)]
    [InlineData(.9)]
    public void SpeedBoundedScansMatchOriginalAcrossPhasesAndNonbinaryGrid(double eccentricity)
    {
        var child = Child();
        var random = new Random(10523);
        int hits = 0;
        for (int i = 0; i < 240; i++)
        {
            var childOrbit = child.Orbit!.Value with
            {
                Eccentricity = eccentricity,
                MeanAnomalyAtEpoch = random.NextDouble() * 6,
                Inclination = .3,
                ArgumentOfPeriapsis = .7,
            };
            typeof(CelestialBody).GetMethod("SetOrbitInternal", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(child, [childOrbit]);
            // Every fourth case starts close enough to exercise actual
            // entries; others cover distant phases and overlapping shells.
            var vessel = childOrbit with
            {
                SemiMajorAxis = childOrbit.SemiMajorAxis * (i % 4 == 0 ? 1.001 : .8 + random.NextDouble() * .4),
                MeanAnomalyAtEpoch = childOrbit.MeanAnomalyAtEpoch + (i % 4 == 0 ? .0001 : random.NextDouble() * 6),
                Inclination = childOrbit.Inclination + (i % 4 == 0 ? .0001 : random.NextDouble() * .2),
            };
            double start = 12345.125 + i * .123;
            Assert.True(CanBound(child, vessel, start, start + 24000.123));
            if (double.IsFinite(CompareScan(child, vessel, start, start + 24000.123))) hits++;
        }
        Assert.True(hits >= 40);
    }

    [Theory]
    [InlineData(.995, 0, 1000)]
    [InlineData(1.005, 0, 1000)]
    [InlineData(1.5, 0, double.PositiveInfinity)]
    [InlineData(.6, 1e12, 1e12 + 1000)]
    [InlineData(.6, 0, double.PositiveInfinity)]
    public void UnboundedOrIllConditionedScansRetainEvaluations(double eccentricity, double start, double end)
    {
        var child = Child();
        var orbit = child.Orbit!.Value with
        {
            Eccentricity = eccentricity,
            SemiMajorAxis = eccentricity > 1 ? -1e8 : 1e8,
        };
        Assert.False(CanBound(child, orbit, start, end));
        if (double.IsFinite(end)) CompareScan(child, orbit, start, end);
    }

    /// <summary>A comet as the child, or a craft that leaves for good: the same answer as from every sample, with nearly all of them left out.</summary>
    [Theory]
    [InlineData(.95, .2)]
    [InlineData(.9875, .5)]
    [InlineData(.9875, .97)]
    [InlineData(.1, 1.02)]
    [InlineData(.6, 1.5)]
    [InlineData(.9875, 1.126)]
    [InlineData(.9875, 3)]
    public void EccentricAndOpenScansMatchOriginal(double childEccentricity, double vesselEccentricity)
    {
        var child = Child(); double mu = child.Orbit!.Value.GravitationalParameter; var random = new Random(8210); int hits = 0;
        for (int i = 0; i < 60; i++)
        {
            var orbit = child.Orbit!.Value with { Eccentricity = childEccentricity, MeanAnomalyAtEpoch = random.NextDouble() * 6, Inclination = .3, ArgumentOfPeriapsis = .7 };
            typeof(CelestialBody).GetMethod("SetOrbitInternal", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(child, [orbit]);
            // Two in three are aimed at where the child will be, at a time and a place inside its reach.
            double start = 12345.125 + i * .123, end = start + 20000.123, met = start + 2000 + random.NextDouble() * 15000;
            var there = child.ParentRelativeState(met); var aside = new Vec3d(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .5);
            Vec3d at = there.Position + aside.Normalized() * child.SoiRadius * (i % 3 == 0 ? 30 : i % 3 == 1 ? .9 : .999), v = Vec3d.Cross(at, aside).Normalized();
            // At periapsis there, so its speed follows from the eccentricity asked for.
            var vessel = OrbitalMechanics.FromStateVectors(at, v * Math.Sqrt(mu * (1 + vesselEccentricity) / at.Length), mu, met);
            Assert.True(CanBound(child, vessel, start, end)); if (double.IsFinite(CompareScan(child, vessel, start, end))) hits++;
        }
        Assert.InRange(hits, 35, 59);
    }

    [Fact]
    public void HugeCancellingPhaseInputsRetainOriginalEvaluations()
    {
        var child = Child();
        var orbit = child.Orbit!.Value with { Eccentricity = .6, MeanAnomalyAtEpoch = 1e20 };
        double start = -orbit.MeanAnomalyAtEpoch / orbit.MeanMotion;
        Assert.False(CanBound(child, orbit, start, start + 1000));
    }

    [Fact]
    public void SpeedBoundFindsLateEntryOnTheOriginalRepeatedAdditionGrid()
    {
        var child = Child();
        var orbit = child.Orbit!.Value with
        {
            SemiMajorAxis = child.Orbit.Value.SemiMajorAxis + .5 * child.SoiRadius,
            MeanAnomalyAtEpoch = .03,
        };
        foreach (double start in new[] { .123, 12345.125, -10000.123 })
        {
            double entry = CompareScan(child, orbit, start, start + 2 * orbit.Period);
            Assert.True(double.IsFinite(entry) && entry > start + 10000);
        }
    }

    [Fact]
    public void SpeedBoundRetainsSamplesAtAlmostTangentSoiBoundary()
    {
        var child = Child();
        foreach (double offset in new[] { -1.0, -1e-6, 0.0, 1e-6, 1.0 })
        {
            var orbit = child.Orbit!.Value with
            {
                SemiMajorAxis = child.Orbit.Value.SemiMajorAxis + child.SoiRadius + offset,
                MeanAnomalyAtEpoch = -.01,
            };
            CompareScan(child, orbit, 123.125, 20000.123);
        }
    }

    private static bool CanBound(CelestialBody child, OrbitalElements orbit, double start, double end)
    {
        object?[] args = [child, orbit, start, end, 0.0];
        return (bool)Bound.Invoke(null, args)!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.1)]
    [InlineData(.9)]
    [InlineData(.999999998)]
    [InlineData(1.000000002)]
    [InlineData(1.5)]
    [InlineData(3)]
    public void PreparedPositionsMatchFullStateBitForBit(double eccentricity)
    {
        var type = typeof(OrbitalMechanics).GetNestedType("PositionEvaluator", BindingFlags.NonPublic)!;
        var random = new Random(10427);
        for (int orbit = 0; orbit < 12; orbit++)
        {
            double a = Math.Pow(10, 4 + orbit * .7) * (eccentricity > 1 ? -1 : 1);
            var elements = new OrbitalElements(a, eccentricity, random.NextDouble() * Math.PI,
                random.NextDouble() * 6, random.NextDouble() * 6, .4, 12345, 1e14);
            object evaluator = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                null, [elements], null)!;
            var evaluate = type.GetMethod("At", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<double, Vec3d>>(evaluator);
            for (int i = 0; i < 64; i++)
            {
                double time = elements.EpochSeconds + (random.NextDouble() * 10 - 5) / elements.MeanMotion;
                Vec3d expected = default;
                Exception? originalError = Record.Exception(() => expected = OrbitalMechanics.ToStateVectors(elements, time).Position);
                if (originalError is not null)
                {
                    // Near-parabolic inputs can hit the existing solver's
                    // convergence refusal. The optimized path must retain it.
                    Exception? actualError = Record.Exception(() => evaluate(time));
                    Assert.NotNull(actualError);
                    Assert.Equal(originalError.GetType(), actualError.GetType());
                    Assert.Equal(originalError.Message, actualError.Message);
                    continue;
                }
                Vec3d actual = evaluate(time);
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected.X), BitConverter.DoubleToInt64Bits(actual.X));
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Y), BitConverter.DoubleToInt64Bits(actual.Y));
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected.Z), BitConverter.DoubleToInt64Bits(actual.Z));
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void RadialRejectRetainsTangentAndRoundingBoundary(int side)
    {
        var child = Child();
        double boundary = child.Orbit!.Value.SemiMajorAxis + side * child.SoiRadius;
        var tangent = child.Orbit.Value with { SemiMajorAxis = boundary };
        Assert.False(Reject(child, tangent));
        Assert.False(Reject(child, tangent with { SemiMajorAxis = boundary + side * 1e-6 }));
        Assert.False(Reject(child, tangent with { SemiMajorAxis = boundary - side * 1 }));
        Assert.True(Reject(child, tangent with { SemiMajorAxis = boundary + side * 1 }));
    }

    [Fact]
    public void OpenConicsAndPromotedChildrenKeepOriginalPath()
    {
        var child = Child();
        Assert.False(Reject(child, new(-1e10, 2, 0, 0, 0, 0, 0, 1e14)));
        var hyperbolicChild = Child();
        // Authoring requires closed body orbits; exercise the internal guard
        // explicitly without weakening that independent validation contract.
        typeof(CelestialBody).GetMethod("SetOrbitInternal", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(hyperbolicChild, [new OrbitalElements(-1e8, 2, 0, 0, 0, 0, 0, 1e14)]);
        Assert.False(Reject(hyperbolicChild, child.Orbit!.Value));

        var system = StarSystem.LoadFromJson("""
            {"name":"Sun","mu":1e20,"radius":1e7,"children":[
            {"name":"Planet","mu":1e14,"radius":1e5,"orbit":
            {"a":1e9,"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0}}]}
            """);
        var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, vessels, 42);
        child = system["Planet"];
        var distant = child.Orbit!.Value with { SemiMajorAxis = 1e8 };
        Assert.True(Reject(child, distant));
        bodies.PromoteToNBody([child], new());
        Assert.False(Reject(child, distant));
        Assert.False(CanBound(child, distant, 0, 2));
        CompareScan(child, distant, 0, 2);
    }

    [Theory]
    [InlineData(.5)]
    [InlineData(.99)]
    [InlineData(.999999998)]
    public void EccentricRadialBoundsUseWholeConicAndSemimajorAxisAllowance(double eccentricity)
    {
        var child = Child();
        var orbit = child.Orbit!.Value with { Eccentricity = eccentricity, Inclination = 1.1, ArgumentOfPeriapsis = 2.3 };
        typeof(CelestialBody).GetMethod("SetOrbitInternal", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(child, [orbit]);
        var vessel = orbit with { Eccentricity = .5, SemiMajorAxis = (orbit.ApoapsisRadius + child.SoiRadius) / .5 };
        Assert.False(Reject(child, vessel));
        Assert.False(Reject(child, vessel with { SemiMajorAxis = vessel.SemiMajorAxis + 1e-6 }));
        Assert.True(Reject(child, vessel with { SemiMajorAxis = vessel.SemiMajorAxis + 1 }));
        // Matching orbital ranges must be retained even if the initial
        // positions happen to be on opposite sides of the primary.
        Assert.False(Reject(child, orbit with { MeanAnomalyAtEpoch = Math.PI }));
    }

    [Fact]
    public void SeededCoarseScansMatchOriginalIncludingRealEntries()
    {
        var child = Child();
        var random = new Random(513);
        int hits = 0, rejects = 0;
        for (int i = 0; i < 160; i++)
        {
            var orbit = child.Orbit!.Value with
            {
                SemiMajorAxis = 1e8 * (.96 + random.NextDouble() * .08),
                Eccentricity = random.NextDouble() * .02,
                Inclination = random.NextDouble() * .01,
                MeanAnomalyAtEpoch = random.NextDouble() * .04 - .02,
            };
            if (Reject(child, orbit)) rejects++;
            if (double.IsFinite(CompareScan(child, orbit, 0, 10000))) hits++;
        }
        Assert.True(hits > 0);
        Assert.True(rejects > 0);
    }

    private static CelestialBody Child()
        => StarSystem.LoadFromJson("""
            {"name":"Primary","mu":1e14,"radius":1e5,"children":[
            {"name":"Moon","mu":1e9,"radius":100,"orbit":
            {"a":1e8,"e":0,
             "i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0}}]}
            """)["Moon"];

    private static bool Reject(CelestialBody child, OrbitalElements orbit)
        => (bool)Prune.Invoke(null, [child, orbit])!;

    private static double CompareScan(CelestialBody child, OrbitalElements orbit, double start, double end)
    {
        // Frozen pre-optimization scan: same grid, full state propagation,
        // no radial reject. This checks both skipped and retained candidates.
        static double Speed(OrbitalElements e) => Math.Sqrt(e.GravitationalParameter *
            (2.0 / e.PeriapsisRadius - 1.0 / e.SemiMajorAxis));
        double step = Math.Max(child.SoiRadius / (2 * (Speed(orbit) + Speed(child.Orbit!.Value))), 1);
        double expected = double.PositiveInfinity;
        for (double t = start; t <= end; t += step)
            if ((OrbitalMechanics.ToStateVectors(orbit, t).Position - child.ParentRelativeState(t).Position).Length < child.SoiRadius)
            { expected = t; break; }
        double actual = (double)Scan.Invoke(null, [child, orbit, start, end])!;
        Assert.Equal(expected, actual);
        return actual;
    }
}
