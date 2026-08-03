using System;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 13a Task 3 (design record addenda A4–A7): CelestialBody's
/// mutability retrofit — private-set properties, internal chokepoint-only
/// mutators (mirroring Vessel, Vessel.cs:21-28), and crater composition atop
/// <see cref="CelestialBody.SurfaceRadiusAt"/>. No InternalsVisibleTo
/// (compile-time sealed, ratified stance) — internal members are reached via
/// reflection, same house pattern as SystemValidationTests.</summary>
public class CelestialBodyMutabilityTests
{
    // Minimal airless system: root star + one child body "P", radius 1.0e6 m
    // (matches SystemValidationTests.ValidChild), no atmosphere/terrain/sea
    // level unless a test overrides it below.
    private const string AirlessSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private static CelestialBody Body(string json = AirlessSystemJson) =>
        StarSystem.LoadFromJson(json)["P"];

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) -------

    private static void AddCrater(CelestialBody body, in Crater crater)
    {
        MethodInfo method = typeof(CelestialBody)
            .GetMethod("AddCraterInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("AddCraterInternal not found.");
        method.Invoke(body, [crater]);
    }

    private static void SetGravitationalParameter(CelestialBody body, double mu) =>
        Invoke(body, "SetGravitationalParameterInternal", mu);

    private static void SetOrbit(CelestialBody body, in OrbitalElements elements) =>
        Invoke(body, "SetOrbitInternal", elements);

    private static void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere) =>
        Invoke(body, "SetAtmosphereInternal", atmosphere);

    private static void SetSoiRadius(CelestialBody body, double soiRadius) =>
        Invoke(body, "SetSoiRadiusInternal", soiRadius);

    private static void Invoke(CelestialBody body, string methodName, object? arg)
    {
        MethodInfo method = typeof(CelestialBody)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{methodName} not found.");
        method.Invoke(body, [arg]);
    }

    // ---- A5/A6: crater composition on SurfaceRadiusAt ---------------------

    [Fact]
    public void SurfaceRadiusAt_ComposesCraterProfile()
    {
        CelestialBody body = Body();
        var crater = new Crater(Vec3d.UnitX, RadiusMeters: 1000.0,
            DepthMeters: 8000.0, RimHeightMeters: 200.0);
        AddCrater(body, crater);

        // Exactly at the crater center: x = 0, so Evaluate = -DepthMeters
        // exactly (no Terrain, no sea level to interfere).
        Assert.Equal(body.Radius - 8000.0, body.SurfaceRadiusAt(crater.BodyFixedDirection));

        // Antipodal direction: theta = pi, x = pi*R/1000 >> 1 -> Evaluate = 0.
        Assert.Equal(body.Radius, body.SurfaceRadiusAt(-Vec3d.UnitX));
    }

    [Fact]
    public void SurfaceRadiusAt_SeaLevelClampsAfterCraters()
    {
        string json = AirlessSystemJson.Replace(
            "\"epoch\": 0 } }",
            "\"epoch\": 0 }, \"seaLevel\": 0.0 } ");
        CelestialBody body = Body(json);
        Assert.Equal(0.0, body.SeaLevelAltitude);

        var crater = new Crater(Vec3d.UnitX, RadiusMeters: 1000.0,
            DepthMeters: 8000.0, RimHeightMeters: 200.0);
        AddCrater(body, crater);

        // The floor (-8000 m) floods to sea level (A5): clamped to Radius exactly.
        Assert.Equal(body.Radius, body.SurfaceRadiusAt(crater.BodyFixedDirection));

        // The rim crest is well above sea level, so it survives the clamp
        // unmodified: verified against the same pure profile function, so
        // this is bit-exact by construction rather than approximate.
        Vec3d rimDirection = new Vec3d(
            Math.Cos(0.0006), Math.Sin(0.0006), 0.0).Normalized();
        double rimTerm = CraterProfile.Evaluate(crater, rimDirection, body.Radius);
        Assert.True(rimTerm > 0.0, "test direction must land on the raised rim");
        Assert.Equal(body.Radius + rimTerm, body.SurfaceRadiusAt(rimDirection));
    }

    [Fact]
    public void HasElevatedSurface_TrueWithCraters()
    {
        CelestialBody body = Body();
        Assert.False(body.HasElevatedSurface);

        AddCrater(body, new Crater(Vec3d.UnitX, 1000.0, 500.0, 100.0));

        Assert.True(body.HasElevatedSurface);
    }

    // ---- A4: cap enforcement ------------------------------------------

    [Fact]
    public void CraterCap_DropsSmallestRadius_TiesOldestFirst()
    {
        Assert.Equal(64, CelestialBody.MaxCratersPerBody);

        CelestialBody body = Body();
        for (int i = 0; i < 64; i++)
            AddCrater(body, new Crater(Vec3d.UnitX, RadiusMeters: 1000.0 * (i + 1),
                DepthMeters: 10.0, RimHeightMeters: 5.0));

        Assert.Equal(64, body.Craters.Count);
        Assert.Equal(
            Enumerable.Range(1, 64).Select(i => 1000.0 * i),
            body.Craters.Select(c => c.RadiusMeters));

        // Adding a strictly-smaller radius (500) is itself the new smallest —
        // it gets dropped, count and the original sequence are unchanged.
        AddCrater(body, new Crater(Vec3d.UnitX, 500.0, 10.0, 5.0));
        Assert.Equal(64, body.Craters.Count);
        Assert.DoesNotContain(body.Craters, c => c.RadiusMeters == 500.0);
        Assert.Equal(
            Enumerable.Range(1, 64).Select(i => 1000.0 * i),
            body.Craters.Select(c => c.RadiusMeters));

        // Adding something large forces the CURRENT smallest (1000) out;
        // order among the survivors is preserved.
        AddCrater(body, new Crater(Vec3d.UnitX, 100_000.0, 10.0, 5.0));
        Assert.Equal(64, body.Craters.Count);
        Assert.DoesNotContain(body.Craters, c => c.RadiusMeters == 1000.0);
        Assert.Equal(
            Enumerable.Range(2, 63).Select(i => 1000.0 * i).Append(100_000.0),
            body.Craters.Select(c => c.RadiusMeters));

        // ---- tie-break: two equal-smallest craters -> earlier-inserted goes ----
        CelestialBody tieBody = Body();
        AddCrater(tieBody, new Crater(Vec3d.UnitX, 1000.0, 10.0, 5.0));   // TieA, inserted first
        AddCrater(tieBody, new Crater(Vec3d.UnitY, 1000.0, 10.0, 5.0));   // TieB, inserted second, same radius
        for (int i = 0; i < 62; i++)
            AddCrater(tieBody, new Crater(Vec3d.UnitZ, RadiusMeters: 2000.0 + 1000.0 * i,
                DepthMeters: 10.0, RimHeightMeters: 5.0));
        Assert.Equal(64, tieBody.Craters.Count);

        AddCrater(tieBody, new Crater(Vec3d.UnitX, 70_000.0, 10.0, 5.0));   // forces one drop

        Assert.Equal(64, tieBody.Craters.Count);
        Assert.DoesNotContain(tieBody.Craters, c => c.BodyFixedDirection == Vec3d.UnitX
            && c.RadiusMeters == 1000.0);   // TieA (earlier-inserted) is gone
        Assert.Contains(tieBody.Craters, c => c.BodyFixedDirection == Vec3d.UnitY
            && c.RadiusMeters == 1000.0);   // TieB (later-inserted) survives
    }

    // ---- composition order ------------------------------------------------

    [Fact]
    public void TwoOverlappingCraters_BothContribute()
    {
        // With exactly two craters, IEEE-754 addition of two operands is
        // commutative — (R+a)+b is bit-identical to (R+b)+a — so this alone
        // cannot pin summation ORDER (a reversed loop would stay green
        // here). It still guards a real, distinct property: that BOTH
        // overlapping craters contribute to the sum, rather than e.g. only
        // the first/deepest one winning. See
        // CraterOrder_IsPinnedByInsertionOrder_NotJustSum below for the
        // order-sensitive pin.
        CelestialBody body = Body();
        var first = new Crater(Vec3d.UnitX, 5000.0, 300.0, 50.0);
        var second = new Crater(Vec3d.UnitX, 4000.0, 700.0, 120.0);   // overlaps `first` fully
        AddCrater(body, first);
        AddCrater(body, second);

        Vec3d direction = Vec3d.UnitX;   // inside both craters' radii
        double expected = body.Radius
            + CraterProfile.Evaluate(first, direction, body.Radius)
            + CraterProfile.Evaluate(second, direction, body.Radius);

        Assert.Equal(expected, body.SurfaceRadiusAt(direction));
    }

    [Fact]
    public void CraterOrder_IsPinnedByInsertionOrder_NotJustSum()
    {
        // Three fully-overlapping craters (same BodyFixedDirection, so each
        // Evaluate() collapses to exactly -DepthMeters at that direction,
        // independent of Radius/Rim — see CraterProfile.Evaluate's x==0
        // branch). DepthMeters are chosen so the three Evaluate() outputs
        // are magnitude-disparate enough that summation ORDER changes the
        // final bit pattern — three-plus-term floating-point addition is
        // NOT associative in general, unlike the two-term case above.
        //
        // Discriminating check (evidence for the fix report, reproduced
        // here so the fixture is self-documenting): with R = body.Radius =
        // 1.0e6 and e0/e1/e2 the three Evaluate() outputs below,
        //   fwd = ((R + e0) + e1) + e2   (this test's insertion order)
        //   rev = ((R + e2) + e1) + e0   (a reversed-loop bug's order)
        // differ by exactly 1 ULP (confirmed both in CPython and in a
        // throwaway .NET 10 console program using the identical
        // left-to-right double additions): fwd's bits
        // 4690794733599741974, rev's bits 4690794733599741973. The
        // Assert.NotEqual below re-proves this discrimination live, in the
        // exact language runtime under test, on every run — so if a future
        // edit to these constants ever loses the discriminating property,
        // THIS assertion fails first and loudly, rather than the real
        // assertion below silently passing for the wrong reason.
        CelestialBody body = Body();
        Assert.Equal(1.0e6, body.Radius);

        var craterA = new Crater(Vec3d.UnitX, 1000.0, -228313.87661417096, 0.0);
        var craterB = new Crater(Vec3d.UnitX, 1000.0, 6.808971411708929, 0.0);
        var craterC = new Crater(Vec3d.UnitX, 1000.0, 817877.7995902993, 0.0);
        AddCrater(body, craterA);
        AddCrater(body, craterB);
        AddCrater(body, craterC);

        Vec3d direction = Vec3d.UnitX;
        double e0 = CraterProfile.Evaluate(craterA, direction, body.Radius);
        double e1 = CraterProfile.Evaluate(craterB, direction, body.Radius);
        double e2 = CraterProfile.Evaluate(craterC, direction, body.Radius);

        double forwardOrder = ((body.Radius + e0) + e1) + e2;    // insertion order: A, B, C
        double reverseOrder = ((body.Radius + e2) + e1) + e0;    // reversed order: C, B, A

        Assert.NotEqual(forwardOrder, reverseOrder);   // the fixture actually discriminates
        Assert.Equal(forwardOrder, body.SurfaceRadiusAt(direction));   // pins insertion order
    }

    // ---- mutator visibility -------------------------------------------

    [Fact]
    public void Mutators_AreInternal_NotPublic()
    {
        string[] mutatorNames =
        [
            "SetGravitationalParameterInternal",
            "SetOrbitInternal",
            "SetAtmosphereInternal",
            "SetSoiRadiusInternal",
            "AddCraterInternal",
        ];
        foreach (string name in mutatorNames)
        {
            MethodInfo? method = typeof(CelestialBody)
                .GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.True(method is not null, $"{name} not found (internal, non-public instance).");
            Assert.True(method!.IsAssembly, $"{name} must be internal (IsAssembly), was {method.Attributes}.");
        }

        string[] propertyNames =
            ["GravitationalParameter", "Orbit", "Atmosphere", "SoiRadius", "AtmosphereSpecies"];
        foreach (string name in propertyNames)
        {
            PropertyInfo property = typeof(CelestialBody).GetProperty(name)
                ?? throw new InvalidOperationException($"{name} property not found.");
            Assert.Null(property.GetSetMethod(nonPublic: false));   // no PUBLIC setter
            MethodInfo? privateSetter = property.GetSetMethod(nonPublic: true);
            Assert.True(privateSetter is not null, $"{name} has no setter at all.");
            Assert.True(privateSetter!.IsPrivate, $"{name}'s setter must be private.");
        }
    }

    // ---- sanity: reflection round-trips for the scalar mutators -----------

    [Fact]
    public void ScalarMutators_WriteThroughToTheirProperties()
    {
        CelestialBody body = Body();

        SetGravitationalParameter(body, 4.0e12);
        Assert.Equal(4.0e12, body.GravitationalParameter);

        var elements = new OrbitalElements(2.0e10, 0.2, 0.1, 0.2, 0.3, 0.4, 0.0, 4.0e12);
        SetOrbit(body, elements);
        Assert.Equal(elements, body.Orbit);

        var atmosphere = new AtmosphereModel(1.2, 8000.0, 1.0e5, "N2/O2");
        SetAtmosphere(body, atmosphere);
        Assert.Equal(atmosphere, body.Atmosphere);

        SetSoiRadius(body, 1.234e9);
        Assert.Equal(1.234e9, body.SoiRadius);
    }

    // Physical-form atmosphere authoring (AtmosphereDerivationTests.PhysicalTerra
    // pattern): the only way to get a body whose AtmosphereSpecies starts
    // non-null, so A8's clearing rule is actually exercised.
    private const string PhysicalAtmosphereJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "Terra2", "mu": 3.986004418e14, "radius": 6.371e6,
            "orbit": { "a": 1.5e11, "e": 0.01, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "atmosphere": { "surfacePressure": 101325.0, "temperature": 288.0,
              "topAltitude": 1.4e5,
              "species": [ { "name": "N2", "molarFraction": 0.78 },
                           { "name": "O2", "molarFraction": 0.22 } ] } } ] }
        """;

    [Fact]
    public void SetAtmosphereInternal_NullsAtmosphereSpecies()
    {
        CelestialBody body = StarSystem.LoadFromJson(PhysicalAtmosphereJson)["Terra2"];
        Assert.NotNull(body.AtmosphereSpecies);   // starts populated (A8 precondition)

        var replacement = new AtmosphereModel(1.2, 8000.0, 1.0e5, "N2/O2");
        SetAtmosphere(body, replacement);

        Assert.Equal(replacement, body.Atmosphere);
        Assert.Null(body.AtmosphereSpecies);   // A8: replacing the atmosphere clears it

        SetAtmosphere(body, null);
        Assert.Null(body.Atmosphere);
        Assert.Null(body.AtmosphereSpecies);
    }
}
