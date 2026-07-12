using System;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

public class Mat4dTests
{
    private const double Tol = 1e-12;

    [Fact]
    public void Identity_TransformsNothing()
    {
        var p = new Vec3d(1.5, -2.5, 3.5);
        Assert.Equal(p, Mat4d.Identity.TransformPoint(p));
        Assert.Equal(p, Mat4d.Identity.TransformDirection(p));
    }

    [Fact]
    public void Translation_MovesPoints_NotDirections()
    {
        var t = new Vec3d(10.0, -20.0, 30.0);
        var m = Mat4d.CreateTranslation(t);

        Assert.Equal(t, m.TransformPoint(Vec3d.Zero));
        Assert.Equal(new Vec3d(11.0, -18.0, 33.0), m.TransformPoint(new Vec3d(1.0, 2.0, 3.0)));
        Assert.Equal(new Vec3d(1.0, 2.0, 3.0), m.TransformDirection(new Vec3d(1.0, 2.0, 3.0)));
    }

    [Fact]
    public void Rotation_MatchesQuaternionRotate()
    {
        var q = QuatD.FromAxisAngle(new Vec3d(1.0, -2.0, 0.5).Normalized(), 0.83);
        var m = Mat4d.CreateRotation(q);
        var v = new Vec3d(2.0, 3.0, -4.0);

        AssertMore.Equal(q.Rotate(v), m.TransformPoint(v), Tol);
        AssertMore.Equal(q.Rotate(v), m.TransformDirection(v), Tol);
    }

    [Fact]
    public void Multiplication_RowVector_AppliesLeftOperandFirst()
    {
        // v·(scale*translate): scale first, then translate.
        var scaleThenTranslate = Mat4d.CreateScale(2.0) * Mat4d.CreateTranslation(new Vec3d(10.0, 0.0, 0.0));
        Assert.Equal(new Vec3d(12.0, 0.0, 0.0), scaleThenTranslate.TransformPoint(Vec3d.UnitX));

        // Reversed order: translate first, then scale doubles the translation too.
        var translateThenScale = Mat4d.CreateTranslation(new Vec3d(10.0, 0.0, 0.0)) * Mat4d.CreateScale(2.0);
        Assert.Equal(new Vec3d(22.0, 0.0, 0.0), translateThenScale.TransformPoint(Vec3d.UnitX));
    }

    [Fact]
    public void CreateTRS_ScalesThenRotatesThenTranslates()
    {
        var translation = new Vec3d(100.0, 200.0, 300.0);
        var rotation = QuatD.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2.0);
        var scale = new Vec3d(2.0, 3.0, 4.0);
        var m = Mat4d.CreateTRS(translation, rotation, scale);

        // (1,0,0) --scale--> (2,0,0) --rotZ90--> (0,2,0) --translate--> (100,202,300)
        AssertMore.Equal(new Vec3d(100.0, 202.0, 300.0), m.TransformPoint(Vec3d.UnitX), Tol);
    }

    [Fact]
    public void TryInvert_RoundTripsPoints()
    {
        var m = Mat4d.CreateTRS(
            new Vec3d(5.0, -7.0, 11.0),
            QuatD.FromAxisAngle(new Vec3d(0.3, 1.0, -0.2).Normalized(), 1.9),
            new Vec3d(2.0, 2.0, 2.0));

        Assert.True(Mat4d.TryInvert(m, out Mat4d inv));

        var p = new Vec3d(1.0, 2.0, 3.0);
        AssertMore.Equal(p, inv.TransformPoint(m.TransformPoint(p)), 1e-11);

        // M * M⁻¹ ≈ I on a probe point as well.
        AssertMore.Equal(p, (m * inv).TransformPoint(p), 1e-11);
    }

    [Fact]
    public void TryInvert_Singular_ReturnsFalseAndIdentity()
    {
        var flat = Mat4d.CreateScale(new Vec3d(1.0, 0.0, 1.0)); // collapses Y: det == 0 exactly
        Assert.False(Mat4d.TryInvert(flat, out Mat4d inv));
        Assert.Equal(Mat4d.Identity, inv);
    }

    [Fact]
    public void Determinant_OfScale_IsProductOfAxes()
    {
        Assert.Equal(24.0, Mat4d.CreateScale(new Vec3d(2.0, 3.0, 4.0)).Determinant());
        Assert.Equal(1.0, Mat4d.Identity.Determinant());
    }

    [Fact]
    public void Transposed_SwapsRowsAndColumns()
    {
        var m = Mat4d.CreateTranslation(new Vec3d(1.0, 2.0, 3.0));
        var t = m.Transposed();
        Assert.Equal(1.0, t.M14);
        Assert.Equal(2.0, t.M24);
        Assert.Equal(3.0, t.M34);
        Assert.Equal(m, t.Transposed());
    }
}
