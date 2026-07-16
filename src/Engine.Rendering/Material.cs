using System.Numerics;

namespace Engine.Rendering;

/// <summary>Which of the two contract-fixed shaders draws the mesh.</summary>
public enum MaterialKind
{
    /// <summary>Flat base color, no lighting. The sun itself, debug markers.</summary>
    Unlit,

    /// <summary>Lambert diffuse from the single sun light. Planets, vessels.</summary>
    Lambert,
}

/// <summary>
/// The complete material state of a draw — deliberately this small
/// (contract: rendering stays simple; no PBR, no textures until a later
/// phase makes them non-speculative).
/// </summary>
/// <param name="Kind">Shader selection.</param>
/// <param name="BaseColor">Linear-space RGBA. Float is correct here: color
/// is render-facing data, not world-space state.</param>
public readonly record struct Material(MaterialKind Kind, Vector4 BaseColor)
{
    /// <summary>Strength of the procedural body-fixed surface checker,
    /// 0 (default) = off. Gives ground-relative parallax cues on otherwise
    /// flat-shaded bodies (Phase 9 UAT round 2 — the UAT-promoted cousin of
    /// the contract's "per-planet textures" candidate: procedural, so no
    /// assets and no pipeline). ±BaseColor modulation, ~0.35 suggested.</summary>
    public float SurfacePattern { get; init; }

    /// <summary>Pattern coordinate scale in meters — the body radius, so
    /// the checker is anchored to the BODY-FIXED surface (the shader reads
    /// the raw vertex normal, which is the body-fixed direction, and
    /// multiplies by this). Cells auto-size to the screen footprint.</summary>
    public float SurfacePatternScale { get; init; }

    /// <summary>Lambert with the body-fixed surface checker enabled.</summary>
    public static Material LambertSurface(
        Vector4 color, double bodyRadiusMeters, float pattern = 0.35f) =>
        new(MaterialKind.Lambert, color)
        {
            SurfacePattern = pattern,
            SurfacePatternScale = (float)bodyRadiusMeters,
        };

    /// <summary>Unlit material with the given color.</summary>
    public static Material Unlit(Vector4 color) => new(MaterialKind.Unlit, color);

    /// <summary>Lambert-lit material with the given albedo.</summary>
    public static Material Lambert(Vector4 color) => new(MaterialKind.Lambert, color);
}
