using System;
using System.Text.RegularExpressions;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Parts of the landscape that can be switched off one by one, to find which of them upsets a graphics driver.</summary>
[Flags]
public enum LandscapeFeatures
{
    None = 0,
    /// <summary>Trees, shrubs, grass and stones.</summary>
    Scatter = 1,
    /// <summary>Trees drawn into the terrain shadow maps. Needs <see cref="TerrainShadows"/>.</summary>
    TreeShadows = 2,
    /// <summary>Shadow and shelter maps of the ground around the camera.</summary>
    TerrainShadows = 4,
    /// <summary>All clouds, cirrus included.</summary>
    Clouds = 8,
    Cirrus = 16,
    /// <summary>The sky and the air shell seen from space.</summary>
    Air = 32,
    Moonlight = 64,
    /// <summary>Landforms, climate, waves and fine detail of the ground; plain shaded relief without.</summary>
    GroundDetail = 128,
    /// <summary>Many tiles or plants per draw call, with commands read by the GPU; one direct call each without.</summary>
    Batches = 256,
    All = 511,
}

// Keeps every single piece of GPU work short. A GPU can only switch to another program, such as the desktop, between
// pieces, and a driver that waits too long for that resets the GPU for everyone.
public sealed partial class SceneRenderer
{
    // Upper bound of one piece, in texture reads. An integrated GPU manages a few thousand million per second.
    private const long BriskReads = 256_000_000, CarefulReads = 8_000_000;
    // Hashes computed for one cell of the textures made at start-up, taken to cost as much as a read each.
    private const int NoiseWork = 1200, PatternWork = 800, WeatherWork = 250, GalaxyWork = 350;
    private const int MostTrianglesAtOnce = 64_000, GroundBands = 4;

    /// <summary>Whether work is cut into small pieces, as integrated GPUs need.</summary>
    public bool Careful { get; }
    /// <summary>What is drawn of the landscape. Starts at <see cref="DefaultFeatures"/>.</summary>
    public LandscapeFeatures Features { get; set; }
    /// <summary>An integrated GPU goes without the newest and heaviest parts until they are proven there.</summary>
    internal static LandscapeFeatures DefaultFeatures(bool careful) =>
        careful ? LandscapeFeatures.All & ~(LandscapeFeatures.Scatter | LandscapeFeatures.TreeShadows | LandscapeFeatures.TerrainShadows | LandscapeFeatures.Batches) : LandscapeFeatures.All;
    private bool Has(LandscapeFeatures features) => (Features & features) == features;

    /// <summary>Whether this context runs on integrated graphics, which usually also draw the desktop.</summary>
    public static bool SharesTheDesktop(GL gl) { string device = gl.GetStringS(StringName.Renderer); return IsIntegrated(device) && !device.Contains("pipe", StringComparison.OrdinalIgnoreCase); }
    /// <summary>True for GPUs that share the processor's memory, and for rendering without a GPU.</summary>
    internal static bool IsIntegrated(string device)
    {
        bool Named(string pattern) => Regex.IsMatch(device, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Named("llvmpipe|softpipe") || Named("Intel") && !Named(@"Arc.*\b[AB]\d{3}") || Named("Radeon.*Graphics") && !Named(@"\b(RX|Pro)\b");
    }

    /// <summary>Most texture reads one pixel or cell of a pass can make, from the limits on the loops in its shader.</summary>
    internal static int CloudReads(RenderQuality quality) => SettingsOf(quality).CloudSteps * 2 * 28 + 80;
    internal static int AirReads(RenderQuality quality) => SettingsOf(quality).SkySteps * 4 + 4;
    internal static int ReliefReads(RenderQuality quality) { var (sun, around, along) = SettingsOf(quality).ReliefEffort; return sun + around * along + 1; }

    /// <summary>Columns and rows to cut an area into so that no part costs more than the limit.</summary>
    internal static (int Columns, int Rows) Cut(int width, int height, int readsEach, bool careful)
    {
        long most = Math.Max(1, (careful ? CarefulReads : BriskReads) / Math.Max(1, readsEach)); if ((long)width * height <= most) return (1, 1);
        double side = Math.Sqrt(most); int columns = (int)Math.Ceiling(width / side), widest = (width + columns - 1) / columns;
        return (columns, (int)Math.Ceiling(height / Math.Max(1.0, Math.Floor((double)most / widest))));
    }

    /// <summary>End of the run of instances, starting at <paramref name="first"/>, that one draw may hold: always one, and more as long as they cover no more pixels than allowed.</summary>
    internal static int Together(ReadOnlySpan<float> pixels, int first, double most)
    {
        double covered = pixels[first]; int next = first + 1; while (next < pixels.Length && (covered += pixels[next]) <= most) next++; return next;
    }

    /// <summary>Draws over the whole of a target, in parts small enough for the GPU.</summary>
    private void DrawFullscreen(ShaderProgram program, int width, int height, int readsEach, float depth = 0)
    {
        program.Set("uQuadDepth", depth); program.Use(); _gl.BindVertexArray(_emptyVao); var (columns, rows) = Cut(width, height, readsEach, Careful); bool whole = columns * rows == 1;
        if (!whole) _gl.Enable(EnableCap.ScissorTest);
        for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
        {
            int left = width * x / columns, low = height * y / rows; if (!whole) _gl.Scissor(left, low, (uint)(width * (x + 1) / columns - left), (uint)(height * (y + 1) / rows - low));
            NextPiece(); _gl.DrawArrays(PrimitiveType.Triangles, 0, 3); _drawCalls++;
        }
        if (!whole) _gl.Disable(EnableCap.ScissorTest);
    }
    private void DrawFullscreen(ShaderProgram program, RenderTarget target, int readsEach, float depth = 0) => DrawFullscreen(program, target.Width, target.Height, readsEach, depth);

    /// <summary>Runs a compute shader over a block of cells, in parts. The shader adds uFirstCell to its cell.</summary>
    private void Dispatch(ShaderProgram program, int group, int width, int height, int depth, int readsEach, int groupDepth = 1, int first = 0)
    {
        program.Use(); int across = (width + group - 1) / group, down = (height + group - 1) / group, layers = (depth + groupDepth - 1) / groupDepth;
        // Whole groups only, so the parts are chosen in groups, each worth all of its cells.
        var (columns, rows) = Cut(across, down, checked(readsEach * group * group * groupDepth), Careful);
        for (int z = 0; z < layers; z++) for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
        {
            int left = across * x / columns, low = down * y / rows; program.Set("uFirstCell", left * group, low * group, first + z * groupDepth);
            NextPiece(); _gl.DispatchCompute((uint)(across * (x + 1) / columns - left), (uint)(down * (y + 1) / rows - low), 1);
        }
    }

    /// <summary>Call before every heavy draw or dispatch: lets the timers tell them apart, and hands finished ones over on a careful GPU.</summary>
    private void NextPiece(bool handOver = true) { _timers.NextPiece(); if (Careful && handOver) _gl.Flush(); }

    /// <summary>Part of the screen's height, 0 at the bottom to 1, that a sphere before the camera can touch.</summary>
    internal static (double Low, double High) ScreenRows(double depth, double up, double radius, double tanHalfFov)
    {
        if (depth <= radius * 1.01) return (0, 1);
        double low = up - radius, high = up + radius, near = depth - radius, far = depth + radius;
        double At(double y, double z) => Math.Clamp(.5 + .5 * y / (z * tanHalfFov), 0, 1);
        return (At(low, low < 0 ? near : far), At(high, high > 0 ? near : far));
    }
}
