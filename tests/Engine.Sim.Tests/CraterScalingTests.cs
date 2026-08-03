using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// Phase 13a (addendum A11, PRECISION §43): pins Engine.Sim.CraterScaling.
/// FromImpact against tools/gen_crater_reference.py's captured stdlib-Python
/// output (CPython 3.14, math module only), scaling section, 2026-08-03.
/// Formula: E = 0.5*m*v*v; R = K*(E/g)^0.25 (K=1.0e-1); depth = R*0.2;
/// rim = depth*0.25.
///
/// K=1.0e-1 ruled 2026-08-03: addendum A11 (docs/PROPOSAL-PHASE-13A-
/// INTERFACE-ADDENDUM.md §3.5, ratified) requires the spec §14 reference
/// impactor to land in the "tens-of-km class". The task-4 plan's original
/// literal (K=1.0e-2) gave R=4507.6 m (~4.5 km) instead -- an authoring
/// error against the ratified addendum text, flagged rather than silently
/// corrected in the initial implementation, then adjudicated to K=1.0e-1
/// (R=45076.1 m, ~45 km -- satisfies A11).
public class CraterScalingTests
{
    // Reference: tools/gen_crater_reference.py (CPython 3.14, stdlib only,
    // math module), scaling section, K=1.0e-1, 2026-08-03. (massKg, speed,
    // gravity, expectedRadius, expectedDepth, expectedRim).
    [Theory]
    [InlineData(2.5e15, 18000.0, 9.81, 45076.11767261894, 9015.223534523788, 2253.805883630947)]  // spec §14 reference impactor
    [InlineData(1e12, 11000.0, 9.81, 4983.35231086617, 996.6704621732341, 249.16761554330853)]
    [InlineData(5e14, 30000.0, 3.7, 49658.683123703144, 9931.73662474063, 2482.9341561851575)]
    public void FromImpact_MatchesReference(double massKg, double speed, double gravity,
        double expectedRadius, double expectedDepth, double expectedRim)
    {
        Crater crater = CraterScaling.FromImpact(Vec3d.UnitX, massKg, speed, gravity);
        Assert.Equal(expectedRadius, crater.RadiusMeters); // exact
        Assert.Equal(expectedDepth, crater.DepthMeters); // exact
        Assert.Equal(expectedRim, crater.RimHeightMeters); // exact
    }

    [Fact]
    public void Direction_IsPassedThrough()
    {
        var direction = new Vec3d(0.0, 1.0, 0.0);
        Crater crater = CraterScaling.FromImpact(direction, 2.5e15, 18000.0, 9.81);
        Assert.Equal(direction, crater.BodyFixedDirection);
    }
}
