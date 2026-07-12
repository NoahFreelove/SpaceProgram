using System.Numerics;
using Engine.Rendering;
using Silk.NET.Maths;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>
/// UAT-2 / UAT-3 (Noah, 2026-07-12): on a fractionally scaled display
/// (window 1600×900 units, framebuffer 2400×1350 pixels — measured live)
/// the ImGui pane lost all content above a Y coordinate and map-view
/// labels sat far from their objects. Root causes: Silk.NET's
/// ImGuiController computes DisplayFramebufferScale with INTEGER division
/// (2400/1600 → 1), mis-scissoring every draw command; and the demo fed
/// framebuffer pixels into ImGui's window-unit coordinate space. These
/// tests pin the overlay-side math that fixes both.
/// </summary>
public class ImGuiOverlayMathTests
{
    [Fact]
    public void DisplayFramebufferScale_IsFractional_NotIntegerDivided()
    {
        // THE measured UAT configuration: 1.5× fractional scaling.
        Vector2 scale = ImGuiOverlay.ComputeDisplayFramebufferScale(
            new Vector2D<int>(2400, 1350), new Vector2D<int>(1600, 900));
        Assert.Equal(1.5f, scale.X);
        Assert.Equal(1.5f, scale.Y);
    }

    [Theory]
    [InlineData(1892, 1200, 946, 600, 2.0f, 2.0f)]   // integer 2× HiDPI
    [InlineData(946, 600, 946, 600, 1.0f, 1.0f)]     // unscaled display
    [InlineData(1280, 1350, 1024, 900, 1.25f, 1.5f)] // per-axis mismatch
    public void DisplayFramebufferScale_MatchesRatio(
        int fbX, int fbY, int winX, int winY, float sx, float sy)
    {
        Vector2 scale = ImGuiOverlay.ComputeDisplayFramebufferScale(
            new Vector2D<int>(fbX, fbY), new Vector2D<int>(winX, winY));
        Assert.Equal(sx, scale.X);
        Assert.Equal(sy, scale.Y);
    }

    [Fact]
    public void DisplayFramebufferScale_FallsBackToIdentity_ForDegenerateSizes()
    {
        // Minimized/zero-sized window must not divide by zero.
        Vector2 scale = ImGuiOverlay.ComputeDisplayFramebufferScale(
            new Vector2D<int>(2400, 1350), new Vector2D<int>(0, 0));
        Assert.Equal(1.0f, scale.X);
        Assert.Equal(1.0f, scale.Y);
    }

    [Fact]
    public void FramebufferToOverlay_MapsProjectedPixels_IntoWindowUnits()
    {
        // UAT-2: a label target at the framebuffer center must land at the
        // overlay center, not 1.5× past it (half off-window).
        Vector2 overlay = ImGuiOverlay.FramebufferToOverlay(
            new Vector2(1200f, 675f),
            new Vector2D<int>(2400, 1350), new Vector2D<int>(1600, 900));
        Assert.Equal(800f, overlay.X);
        Assert.Equal(450f, overlay.Y);
    }

    [Fact]
    public void FramebufferToOverlay_IsIdentity_WhenSpacesCoincide()
    {
        Vector2 overlay = ImGuiOverlay.FramebufferToOverlay(
            new Vector2(123f, 456f),
            new Vector2D<int>(946, 600), new Vector2D<int>(946, 600));
        Assert.Equal(123f, overlay.X);
        Assert.Equal(456f, overlay.Y);
    }
}
