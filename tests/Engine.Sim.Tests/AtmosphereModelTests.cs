using System;
using System.IO;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 7: exponential atmosphere + stateless readouts + JSON.</summary>
public class AtmosphereModelTests
{
    private static AtmosphereModel EarthLike() =>
        new(SeaLevelDensity: 1.225, ScaleHeight: 8500.0, TopAltitude: 1.4e5, "N2/O2");

    [Fact]
    public void Density_IsExponential_AndZeroAboveTop()
    {
        AtmosphereModel atm = EarthLike();
        Assert.Equal(1.225, atm.DensityAt(0.0));
        // One scale height down by exactly e.
        Assert.Equal(1.225 / Math.E, atm.DensityAt(8500.0), 12);
        Assert.Equal(0.0, atm.DensityAt(1.4e5));
        Assert.Equal(0.0, atm.DensityAt(1.0e7));
        // Below "sea level" the profile continues (the surface stops
        // vessels, not the model).
        Assert.True(atm.DensityAt(-100.0) > 1.225);
    }

    [Fact]
    public void AirRelativeVelocity_CancelsWhenMovingWithTheWind()
    {
        // Acceptance (f) second half: flying exactly with the co-rotating
        // air feels zero air-relative velocity, hence zero drag.
        var rotation = new BodyRotation(86164.0, 0.0, Vec3d.UnitY, 0.0);
        Vec3d position = new(6.5e6, 1.2e6, -3.0e6);
        Vec3d wind = rotation.SurfaceVelocityAt(position);
        Vec3d vRel = AtmospherePhysics.AirRelativeVelocity(
            position, wind, rotation.AngularVelocity);
        Assert.Equal(0.0, vRel.Length);
    }

    [Fact]
    public void Readouts_MatchClosedForms()
    {
        Assert.Equal(0.5 * 1.225 * 250.0 * 250.0,
            AtmospherePhysics.DynamicPressure(1.225, 250.0), 9);
        Assert.Equal(Math.Sqrt(0.02) * 7800.0 * 7800.0 * 7800.0,
            AtmospherePhysics.HeatFluxProxy(0.02, 7800.0), 3);
    }

    [Fact]
    public void Validate_RejectsBadAtmospheres()
    {
        Assert.Throws<ArgumentException>(() =>
            new AtmosphereModel(0.0, 8500.0, 1e5, "").Validate());
        Assert.Throws<ArgumentException>(() =>
            new AtmosphereModel(1.2, -1.0, 1e5, "").Validate());
        Assert.Throws<ArgumentException>(() =>
            new AtmosphereModel(1.2, 8500.0, double.NaN, "").Validate());
    }

    /// "a" 2e11 on "Airless" (was a copy-pasted Luna-around-Earth distance of
    /// 3.844e8, which put this body's periapsis inside the star — the
    /// Phase 11 validator now catches it). Only mu/radius matter to
    /// <see cref="SystemJson_LoadsRotationAndAtmosphere_WithDefaults"/>
    /// (rotation/atmosphere defaults); the orbit just needs to be
    /// physically sane. Guarded clean by
    /// <see cref="SystemJson_LoadsRotationAndAtmosphere_WithDefaults_FixtureIsValidatorClean"/>
    /// so a future edit reintroducing an invalid (or merely warned-about)
    /// orbit fails loudly there instead of silently (Phase 11 review,
    /// finding 2).
    private const string RotationAtmosphereSystemJson = """
        {
          "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Homeworld", "mu": 3.986004418e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                         "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "rotation": { "period": 86164.0, "epochAngle": 0.5, "epoch": 0.0 },
              "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                              "topAltitude": 1.4e5, "composition": "N2/O2" }
            },
            {
              "name": "Airless", "mu": 4.9048695e12, "radius": 1.7374e6,
              "orbit": { "a": 2.0e11, "e": 0.05, "i": 0.0, "raan": 0.0,
                         "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 }
            }
          ]
        }
        """;

    [Fact]
    public void SystemJson_LoadsRotationAndAtmosphere_WithDefaults()
    {
        StarSystem system = StarSystem.LoadFromJson(RotationAtmosphereSystemJson);

        CelestialBody home = system["Homeworld"];
        Assert.NotNull(home.Rotation);
        Assert.Equal(86164.0, home.Rotation!.Value.SiderealPeriodSeconds);
        Assert.Equal(0.5, home.Rotation!.Value.AngleAtEpochRadians);
        Assert.Equal(Vec3d.UnitY, home.Rotation!.Value.SpinAxis);   // axis default
        Assert.NotNull(home.Atmosphere);
        Assert.Equal("N2/O2", home.Atmosphere!.Value.Composition);
        Assert.Equal(home.Radius + 1.4e5, home.AtmosphereTopRadius);

        CelestialBody airless = system["Airless"];
        Assert.Null(airless.Rotation);
        Assert.Null(airless.Atmosphere);
        Assert.Equal(airless.Radius, airless.AtmosphereTopRadius);
    }

    [Fact]
    public void SystemJson_RejectsInvalidRotationOrAtmosphere()
    {
        // Phase 11, ratified decision 1: LoadFromJson validates first and
        // throws one aggregated InvalidDataException — the constructor's
        // ArgumentException no longer surfaces (StarSystemValidator's
        // rotation-invalid/atmosphere-invalid rules catch these first).
        const string badRotation = """
        { "name": "Star", "mu": 1e20, "radius": 6.96e8,
          "rotation": { "period": 0.0, "epochAngle": 0.0, "epoch": 0.0 } }
        """;
        var rotationEx = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(badRotation));
        Assert.Contains("rotation-invalid", rotationEx.Message);

        const string badAtmosphere = """
        { "name": "Star", "mu": 1e20, "radius": 6.96e8,
          "atmosphere": { "seaLevelDensity": -1.0, "scaleHeight": 8500.0,
                          "topAltitude": 1e5 } }
        """;
        var atmosphereEx = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(badAtmosphere));
        Assert.Contains("atmosphere-invalid", atmosphereEx.Message);
    }

    /// <summary>Guards <see cref="RotationAtmosphereSystemJson"/>: a future
    /// edit that reintroduces an invalid orbit (or even a warning-level
    /// one) on "Homeworld" or "Airless" fails loudly here instead of
    /// silently changing what
    /// <see cref="SystemJson_LoadsRotationAndAtmosphere_WithDefaults"/>
    /// actually exercises (Phase 11 review, finding 2).</summary>
    [Fact]
    public void SystemJson_LoadsRotationAndAtmosphere_WithDefaults_FixtureIsValidatorClean() =>
        Assert.Empty(StarSystem.Validate(RotationAtmosphereSystemJson).Issues);
}
