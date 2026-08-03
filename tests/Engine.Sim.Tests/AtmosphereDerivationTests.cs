using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// Phase 12 §4/§8(a): pins Engine.Sim.AtmosphereDerivation (internal —
/// reached via reflection, house pattern, no InternalsVisibleTo; see
/// SystemValidationTests.cs) against tools/gen_atmosphere_reference.py's
/// captured stdlib-Python output (R = 8.314462618, CODATA 2018).
public sealed class AtmosphereDerivationTests
{
    private static readonly Type Derivation =
        typeof(StarSystem).Assembly.GetType("Engine.Sim.AtmosphereDerivation")!;

    private static double MeanMolarMass(params AtmosphereSpecies[] species) =>
        (double)Derivation.GetMethod("MeanMolarMass")!.Invoke(null, [species.ToList()])!;

    private static (double Rho0, double H) Derive(
        double p0, double t, double meanM, double mu, double radius)
    {
        object tuple = Derivation.GetMethod("DeriveExponentialProfile")!
            .Invoke(null, [p0, t, meanM, mu, radius])!;
        return ((double, double))tuple;
    }

    private static AtmosphereSpecies S(string name, double f, double m) => new(name, f, m);

    // Expected values: tools/gen_atmosphere_reference.py footer (Task 1,
    // commit abfc44d), stdlib Python 3, R=8.314462618. These are the
    // generator's REAL repr() doubles, pasted verbatim.
    private const double REF_EARTH_MEANM = 0.028969980000000003;
    private const double REF_EARTH_RHO0 = 1.2258522682283353;
    private const double REF_EARTH_H = 8416.972570227574;

    private const double REF_VENUS_MEANM = 0.043449175;
    private const double REF_VENUS_RHO0 = 65.2330506628095;
    private const double REF_VENUS_H = 15899.899133549352;

    private const double REF_GASGIANT_MEANM = 0.0022147;
    private const double REF_GASGIANT_RHO0 = 0.16143465740486948;
    private const double REF_GASGIANT_H = 23898.123309558832;

    private const double REF_TRACEN2_MEANM = 0.028014;
    private const double REF_TRACEN2_RHO0 = 4.813299648898608e-06;
    private const double REF_TRACEN2_H = 101044.43380830543;

    [Fact]
    public void Derivation_MatchesOfflineReference_EarthLike()
    {
        double meanM = MeanMolarMass(
            S("N2", 0.78, 0.028014), S("O2", 0.21, 0.031998), S("Ar", 0.01, 0.039948));
        // NOTE: the plan skeleton's literal 0.02896998 is 1 ULP off the true
        // double sum (Task 1 report, bit-verified); asserting against the
        // generator's own repr() per the Task 2 correction ruling.
        Assert.Equal(REF_EARTH_MEANM, meanM);
        (double rho0, double h) = Derive(101325.0, 288.0, meanM, 3.986004418e14, 6.371e6);
        Assert.Equal(REF_EARTH_RHO0, rho0);       // generator repr(), bit-exact
        Assert.Equal(REF_EARTH_H, h);
        Assert.True(Math.Abs(rho0 - 1.225) / 1.225 <= 1e-3);   // §8(b) sanity
    }

    [Fact]
    public void Derivation_MatchesOfflineReference_VenusLike()
    {
        double meanM = MeanMolarMass(S("CO2", 0.965, 0.044009), S("N2", 0.035, 0.028014));
        Assert.Equal(REF_VENUS_MEANM, meanM);
        (double rho0, double h) = Derive(9.2e6, 737.0, meanM, 3.24859e14, 6.0518e6);
        Assert.Equal(REF_VENUS_RHO0, rho0);
        Assert.Equal(REF_VENUS_H, h);
    }

    [Fact]
    public void Derivation_MatchesOfflineReference_GasGiant()
    {
        double meanM = MeanMolarMass(S("H2", 0.9, 0.002016), S("He", 0.1, 0.004003));
        Assert.Equal(REF_GASGIANT_MEANM, meanM);
        (double rho0, double h) = Derive(1.0e5, 165.0, meanM, 1.26686534e17, 6.9911e7);
        Assert.Equal(REF_GASGIANT_RHO0, rho0);
        Assert.Equal(REF_GASGIANT_H, h);
    }

    [Fact]
    public void Derivation_MatchesOfflineReference_TraceN2()
    {
        double meanM = MeanMolarMass(S("N2", 1.0, 0.028014));
        Assert.Equal(REF_TRACEN2_MEANM, meanM);
        (double rho0, double h) = Derive(0.3, 210.0, meanM, 8.71e11, 1.1883e6);
        Assert.Equal(REF_TRACEN2_RHO0, rho0);
        Assert.Equal(REF_TRACEN2_H, h);
    }

    [Fact]
    public void PresetTable_HasExactlyTheElevenRatifiedGases()
    {
        var presets = (IReadOnlyDictionary<string, double>)
            Derivation.GetField("PresetMolarMasses")!.GetValue(null)!;
        Assert.Equal(11, presets.Count);
        Assert.Equal(0.028014, presets["N2"]);
        Assert.Equal(0.002016, presets["H2"]);
        Assert.Equal(0.064066, presets["SO2"]);
        Assert.False(presets.ContainsKey("n2"));  // exact-name, case-sensitive
    }
}
