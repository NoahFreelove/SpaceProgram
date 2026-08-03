using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// Phase 13a (addendum A11, PRECISION §43): pins Engine.Sim.CraterScaling.
/// FromImpact against tools/gen_crater_reference.py's captured stdlib-Python
/// output (CPython 3.14, math module only), scaling section, 2026-08-03.
/// Formula: E = 0.5*m*v*v; R = K*(E/g)^0.25 (K=1.0e-2); depth = R*0.2;
/// rim = depth*0.25.
///
/// NOTE: the task-4 brief's worked example ("K=1.0e-2 ... gives R ~ 46.6 km"
/// for the reference impactor) does not match the arithmetic as specified —
/// the actual result is R = 4507.611767261893 m (~4.5 km), not tens-of-km.
/// K=1.0e-2 is implemented verbatim per the brief's Step 3 code block; the
/// mismatch between that constant and its own illustrative magnitude claim
/// is flagged here and in the generator, not silently corrected.
public class CraterScalingTests
{
    // Reference: tools/gen_crater_reference.py (CPython 3.14, stdlib only,
    // math module), scaling section, 2026-08-03. (massKg, speed, gravity,
    // expectedRadius, expectedDepth, expectedRim).
    [Theory]
    [InlineData(2.5e15, 18000.0, 9.81, 4507.611767261893, 901.5223534523786, 225.38058836309466)]  // spec §14 reference impactor
    [InlineData(1e12, 11000.0, 9.81, 498.335231086617, 99.6670462173234, 24.91676155433085)]
    [InlineData(5e14, 30000.0, 3.7, 4965.868312370315, 993.173662474063, 248.29341561851575)]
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
