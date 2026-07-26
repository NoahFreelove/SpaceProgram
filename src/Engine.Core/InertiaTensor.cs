using System;
using System.Globalization;

namespace Engine.Core;

/// <summary>
/// A symmetric, positive-semi-definite inertia tensor in kg·m², expressed in
/// a body-fixed frame about a stated point (by convention the centre of mass).
/// Symmetry is structural — only six components are stored, so an asymmetric
/// tensor is unrepresentable rather than merely rejected.
/// </summary>
/// <remarks>
/// <para>
/// The products of inertia use the NEGATIVE convention, i.e. the matrix is
/// <c>[[Ixx, −Ixy, −Ixz], [−Ixy, Iyy, −Iyz], [−Ixz, −Iyz, Izz]]</c> with
/// <c>Ixy = ∫xy dm</c>. This is the convention of the rigid-body literature;
/// it is stated here because getting it backwards is silent and wrong.
/// </para>
/// <para>
/// SEMI-definite, not definite, and the distinction is load-bearing: a point
/// mass has zero inertia about the axis through it, and so does a rod of point
/// masses about the rod. Those are legitimate COMPOSITION intermediates, so
/// construction admits them. Strict definiteness is required only where the
/// tensor must be inverted — <c>SimulationModeController</c> checks it when
/// the game hands over a vessel's aggregate (design record
/// docs/PROPOSAL-PHASE-10-ATTITUDE.md decision 10, PRECISION.md §39).
/// </para>
/// <para>
/// <c>default</c> is <see cref="Zero"/> — the same "all mass at one point"
/// value the factories can produce, so the validation-free default of a
/// record struct is a legal value here rather than a hole (the
/// <see cref="Vec3d"/> / <see cref="QuatD"/> stance).
/// </para>
/// </remarks>
public readonly record struct InertiaTensor
{
    /// <summary>Semi-definiteness tolerance, relative to the tensor's scale.
    /// Composition sums round, so an exactly-singular tensor (a rod) can land
    /// a few ULP negative; rejecting that would make the parallel-axis theorem
    /// unusable. PRECISION.md §39.</summary>
    private const double DefinitenessTolerance = 1e-12;

    private InertiaTensor(
        double ixx, double iyy, double izz, double ixy, double ixz, double iyz)
    {
        Ixx = ixx;
        Iyy = iyy;
        Izz = izz;
        Ixy = ixy;
        Ixz = ixz;
        Iyz = iyz;
    }

    /// <summary>Moment about the body X axis, kg·m².</summary>
    public double Ixx { get; }

    /// <summary>Moment about the body Y axis, kg·m².</summary>
    public double Iyy { get; }

    /// <summary>Moment about the body Z axis, kg·m².</summary>
    public double Izz { get; }

    /// <summary>Product of inertia ∫xy dm, kg·m² (enters the matrix negated).</summary>
    public double Ixy { get; }

    /// <summary>Product of inertia ∫xz dm, kg·m².</summary>
    public double Ixz { get; }

    /// <summary>Product of inertia ∫yz dm, kg·m².</summary>
    public double Iyz { get; }

    /// <summary>The zero tensor — a point mass about its own centre. A valid
    /// composition input; never a valid vessel tensor.</summary>
    public static readonly InertiaTensor Zero = default;

    /// <summary>Determinant of the 3×3 matrix. Computed by the SAME cofactor
    /// expansion <see cref="Solve"/> uses, so the two can never disagree in
    /// the last bit and report a tensor as invertible that then throws.</summary>
    public double Determinant
    {
        get
        {
            (double a, double b, double c, double d, double e, double f,
             double g, double h, double i) = Matrix();
            return a * (e * i - f * h) + d * (c * h - b * i) + g * (b * f - c * e);
        }
    }

    /// <summary>The nine matrix entries in row-major order, with the
    /// off-diagonals already negated (the storage convention lives in exactly
    /// this one place).</summary>
    private (double, double, double, double, double, double, double, double, double) Matrix() =>
        (Ixx, -Ixy, -Ixz,
         -Ixy, Iyy, -Iyz,
         -Ixz, -Iyz, Izz);

    /// <summary>
    /// True when the tensor can be inverted: all three leading principal minors
    /// strictly positive. What the chokepoint requires of a vessel's aggregate,
    /// and the precondition of <see cref="Solve"/>.
    /// </summary>
    public bool IsInvertible
    {
        get
        {
            double minor2 = Ixx * Iyy - Ixy * Ixy;
            double det = Determinant;
            // Finiteness is checked as well as positivity: a tensor with
            // components near double.MaxValue overflows the cofactor
            // determinant to +∞, which passes `> 0.0`. Solve refuses a
            // non-finite determinant, so without this the chokepoint would
            // accept a tensor the integrator then throws on mid-Advance.
            return Ixx > 0.0 && double.IsFinite(Ixx)
                && minor2 > 0.0 && double.IsFinite(minor2)
                && det > 0.0 && double.IsFinite(det);
        }
    }

    /// <summary>A diagonal tensor — the body's principal axes are its frame
    /// axes. The common case for a rocket built along one axis.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Any moment non-finite or
    /// negative.</exception>
    public static InertiaTensor FromPrincipalMoments(double ixx, double iyy, double izz) =>
        FromComponents(ixx, iyy, izz, 0.0, 0.0, 0.0);

    /// <summary>The general symmetric tensor.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite components, or
    /// a matrix that is not positive-semi-definite.</exception>
    public static InertiaTensor FromComponents(
        double ixx, double iyy, double izz, double ixy, double ixz, double iyz)
    {
        if (!double.IsFinite(ixx) || !double.IsFinite(iyy) || !double.IsFinite(izz) ||
            !double.IsFinite(ixy) || !double.IsFinite(ixz) || !double.IsFinite(iyz))
            throw new ArgumentOutOfRangeException(nameof(ixx), "Inertia components must be finite.");

        var tensor = new InertiaTensor(ixx, iyy, izz, ixy, ixz, iyz);
        if (!tensor.IsSemiDefinite())
            throw new ArgumentOutOfRangeException(nameof(ixx), tensor.ToString(),
                "Inertia tensor must be positive-semi-definite (no body has negative " +
                "inertia about any axis).");
        return tensor;
    }

    /// <summary>The tensor of a point mass at <paramref name="offset"/> about
    /// the frame origin: m·(|d|²·E − d⊗d). This IS the parallel-axis term.
    /// Always singular about the offset direction — hence semi-definite
    /// construction.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite or
    /// non-positive mass, or a non-finite offset.</exception>
    public static InertiaTensor PointMass(double massKg, in Vec3d offset)
    {
        if (!double.IsFinite(massKg) || massKg <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(massKg), massKg,
                "Mass must be finite and > 0.");
        if (!double.IsFinite(offset.X) || !double.IsFinite(offset.Y) || !double.IsFinite(offset.Z))
            throw new ArgumentOutOfRangeException(nameof(offset), offset.ToString(),
                "Offset must be finite.");
        double d2 = offset.LengthSquared;
        return new InertiaTensor(
            massKg * (d2 - offset.X * offset.X),
            massKg * (d2 - offset.Y * offset.Y),
            massKg * (d2 - offset.Z * offset.Z),
            massKg * offset.X * offset.Y,
            massKg * offset.X * offset.Z,
            massKg * offset.Y * offset.Z);
    }

    /// <summary>I·v — the angular momentum of a body spinning at v.</summary>
    public Vec3d Multiply(in Vec3d v) => new(
        Ixx * v.X - Ixy * v.Y - Ixz * v.Z,
        -Ixy * v.X + Iyy * v.Y - Iyz * v.Z,
        -Ixz * v.X - Iyz * v.Y + Izz * v.Z);

    /// <summary>
    /// I⁻¹·v, by the closed-form cofactor inverse: branch-free and pivot-free
    /// once entered, so the result is bit-reproducible (Invariant 6).
    /// </summary>
    /// <exception cref="InvalidOperationException">The tensor is singular
    /// (<see cref="IsInvertible"/> false). Unreachable from the integrator —
    /// the chokepoint refuses a singular vessel tensor — so the check never
    /// fires on the hot path; it exists so a direct caller fails loudly
    /// instead of receiving infinities.</exception>
    public Vec3d Solve(in Vec3d v)
    {
        (double a, double b, double c, double d, double e, double f,
         double g, double h, double i) = Matrix();

        double c00 = e * i - f * h;
        double c01 = c * h - b * i;
        double c02 = b * f - c * e;
        double det = a * c00 + d * c01 + g * c02;
        if (!(det > 0.0) || !double.IsFinite(det))
            throw new InvalidOperationException(
                $"Inertia tensor {this} is singular (determinant {det:R}); it has no " +
                "inertia about at least one axis, so angular acceleration is undefined.");

        double c10 = f * g - d * i;
        double c11 = a * i - c * g;
        double c12 = c * d - a * f;
        double c20 = d * h - e * g;
        double c21 = b * g - a * h;
        double c22 = a * e - b * d;

        // Inverse = adjugate / det; adjugate is the transposed cofactor matrix,
        // which the row layout below already accounts for.
        return new Vec3d(
            (c00 * v.X + c01 * v.Y + c02 * v.Z) / det,
            (c10 * v.X + c11 * v.Y + c12 * v.Z) / det,
            (c20 * v.X + c21 * v.Y + c22 * v.Z) / det);
    }

    /// <summary>Parallel-axis shift: this tensor, taken about the centre of
    /// mass, re-expressed about a point displaced by <paramref name="offset"/>
    /// FROM that centre. Equals <c>this + PointMass(massKg, offset)</c>.</summary>
    public InertiaTensor Shifted(double massKg, in Vec3d offset) =>
        this + PointMass(massKg, offset);

    /// <summary>The same tensor seen from a frame rotated by
    /// <paramref name="rotation"/>: R·I·Rᵀ. This is what lets a part be mounted
    /// at an angle.</summary>
    public InertiaTensor Rotated(in QuatD rotation)
    {
        // Rows of R·I follow from rotating the tensor's action on the frame
        // axes; R·I·Rᵀ is then the symmetric recombination below. Working
        // through QuatD.Rotate keeps the one rotation convention in the
        // codebase (Hamilton) as the only one in play.
        Vec3d ix = rotation.Rotate(Multiply(rotation.Conjugate().Rotate(Vec3d.UnitX)));
        Vec3d iy = rotation.Rotate(Multiply(rotation.Conjugate().Rotate(Vec3d.UnitY)));
        Vec3d iz = rotation.Rotate(Multiply(rotation.Conjugate().Rotate(Vec3d.UnitZ)));
        // Off-diagonals are averaged rather than taken from one side: both are
        // equal in exact arithmetic, and the mean is the symmetric projection
        // that keeps rounding from breaking the type's structural symmetry.
        return new InertiaTensor(
            ix.X, iy.Y, iz.Z,
            -0.5 * (ix.Y + iy.X),
            -0.5 * (ix.Z + iz.X),
            -0.5 * (iy.Z + iz.Y));
    }

    /// <summary>Componentwise sum. Valid only for tensors about the SAME point
    /// — <see cref="MassProperties.Combine(in MassProperties, in MassProperties)"/>
    /// is the safe path.</summary>
    public static InertiaTensor operator +(in InertiaTensor a, in InertiaTensor b) => new(
        a.Ixx + b.Ixx, a.Iyy + b.Iyy, a.Izz + b.Izz,
        a.Ixy + b.Ixy, a.Ixz + b.Ixz, a.Iyz + b.Iyz);

    /// <summary>Uniform scale, e.g. by a mass ratio.</summary>
    public static InertiaTensor operator *(in InertiaTensor t, double scale) => new(
        t.Ixx * scale, t.Iyy * scale, t.Izz * scale,
        t.Ixy * scale, t.Ixz * scale, t.Iyz * scale);

    /// <summary>Whether every principal minor is non-negative within the
    /// scale-relative tolerance.</summary>
    private bool IsSemiDefinite()
    {
        double scale = Math.Max(Math.Max(Math.Abs(Ixx), Math.Abs(Iyy)), Math.Abs(Izz));
        double eps = DefinitenessTolerance * Math.Max(scale, 1.0);
        if (Ixx < -eps || Iyy < -eps || Izz < -eps)
            return false;
        // All three 2×2 principal minors, not just the leading one: a
        // semi-definite check needs every principal minor, and the leading
        // ones alone would admit e.g. diag-zero rows with live products.
        double scale2 = Math.Max(scale * scale, 1.0);
        double eps2 = DefinitenessTolerance * scale2;
        if (Ixx * Iyy - Ixy * Ixy < -eps2 ||
            Ixx * Izz - Ixz * Ixz < -eps2 ||
            Iyy * Izz - Iyz * Iyz < -eps2)
            return false;
        return Determinant >= -DefinitenessTolerance * Math.Max(scale2 * scale, 1.0);
    }

    /// <summary>Round-trip ("R") formatting, invariant culture — the six
    /// stored components in declaration order.</summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"(Ixx {Ixx:R}, Iyy {Iyy:R}, Izz {Izz:R}, Ixy {Ixy:R}, Ixz {Ixz:R}, Iyz {Iyz:R})");
}
