using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// Phase 13a (addendum A3, PRECISION §43): pins Engine.Sim.CraterProfile.
/// Evaluate against tools/gen_crater_reference.py's captured stdlib-Python
/// output (CPython 3.12, math module only). Reference crater: R=40000,
/// D=8000, H=2000 on a body of radius 6.371e6.
///
/// BIT-PARITY NOTE: the pasted (dirX, dirY, dirZ) triples are NOT the
/// "nominal" x-fraction rotated by its own construction angle read back
/// verbatim — they are that constructed direction's raw components, and the
/// expected value is the profile evaluated from theta RE-DERIVED from those
/// SAME components (exactly what CraterProfile.Evaluate does from the
/// direction argument). See the generator's header comment for why this
/// distinction is load-bearing for bit-for-bit parity.
public class CraterProfileTests
{
    // Reference: tools/gen_crater_reference.py (CPython 3.12, stdlib only,
    // math module), 2026-08-02. Crater R=40000 D=8000 H=2000 on body
    // radius 6.371e6. Verified bit-identical against a throwaway .NET 10
    // console program evaluating the same arithmetic on the same pasted
    // doubles (Cross/Dot/Atan2/Sqrt on this machine both resolve to system
    // libm on Linux).
    [Theory]
    [InlineData(1.0, 0.0, 0.0, -8000.0)]                                      // nominal x=0.0
    [InlineData(0.9999995565371305, 0.0009417672442433268, 0.0, -6437.5)]     // nominal x=0.15
    [InlineData(0.9999982261489153, 0.0018835336532090445, 0.0, -2999.999999999999)]  // nominal x=0.3
    [InlineData(0.9999960088365345, 0.0028252983916202848, 0.0, 437.5)]       // nominal x=0.45
    [InlineData(0.9999929046019544, 0.0037670606242016613, 0.0, 2000.0)]      // nominal x=0.6 (crest)
    [InlineData(0.9999889134479285, 0.00470881951568001, 0.0, 1367.187499999999)]     // nominal x=0.75
    [InlineData(0.9999840353779966, 0.00565057423078513, 0.0, 312.49999999999955)]    // nominal x=0.9
    [InlineData(0.9999802906418392, 0.006278401696511592, 0.0, 3.750000310276391e-08)] // nominal x=0.999999
    [InlineData(0.9999802906024206, 0.00627840797483707, 0.0, 0.0)]           // nominal x=1.0
    [InlineData(0.9999692041231857, 0.007847980965991628, 0.0, 0.0)]         // nominal x=1.25
    public void Profile_MatchesReference(double dirX, double dirY, double dirZ, double expected)
    {
        var crater = new Crater(new Vec3d(1, 0, 0), 40000.0, 8000.0, 2000.0);
        double h = CraterProfile.Evaluate(crater, new Vec3d(dirX, dirY, dirZ), 6.371e6);
        Assert.Equal(expected, h); // exact
    }

    [Fact]
    public void Center_IsMinusDepth()
    {
        // Direction == crater center exactly: cross is the zero vector,
        // dot == 1, theta == atan2(0, 1) == 0.0 bit-exact -> x == 0.0.
        var crater = new Crater(new Vec3d(1, 0, 0), 40000.0, 8000.0, 2000.0);
        double h = CraterProfile.Evaluate(crater, new Vec3d(1, 0, 0), 6.371e6);
        Assert.Equal(-8000.0, h);
    }

    [Fact]
    public void Crest_IsRimHeight()
    {
        // nominal x=0.6 row above: recomputed x is bit-exact 0.6 (matches
        // RimCrestFraction bit-for-bit), so t = x/c == 1.0 exactly and the
        // result is exactly RimHeightMeters.
        var crater = new Crater(new Vec3d(1, 0, 0), 40000.0, 8000.0, 2000.0);
        double h = CraterProfile.Evaluate(
            crater, new Vec3d(0.9999929046019544, 0.0037670606242016613, 0.0), 6.371e6);
        Assert.Equal(2000.0, h);
    }

    [Fact]
    public void AtAndBeyondRim_IsExactlyZero()
    {
        var crater = new Crater(new Vec3d(1, 0, 0), 40000.0, 8000.0, 2000.0);
        double atRim = CraterProfile.Evaluate(
            crater, new Vec3d(0.9999802906024206, 0.00627840797483707, 0.0), 6.371e6);
        double beyondRim = CraterProfile.Evaluate(
            crater, new Vec3d(0.9999692041231857, 0.007847980965991628, 0.0), 6.371e6);
        Assert.Equal(0.0, atRim);
        Assert.Equal(0.0, beyondRim);
    }

    [Fact]
    public void Antipode_IsZero()
    {
        // direction = -center: cross is the zero vector, dot == -1, theta
        // == atan2(0, -1) == pi (C99 special-cased boundary, exact on both
        // sides), x >> 1.0 -> exactly 0.0.
        var crater = new Crater(new Vec3d(1, 0, 0), 40000.0, 8000.0, 2000.0);
        double h = CraterProfile.Evaluate(crater, new Vec3d(-1, 0, 0), 6.371e6);
        Assert.Equal(0.0, h);
    }
}
