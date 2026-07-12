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
    /// <summary>Unlit material with the given color.</summary>
    public static Material Unlit(Vector4 color) => new(MaterialKind.Unlit, color);

    /// <summary>Lambert-lit material with the given albedo.</summary>
    public static Material Lambert(Vector4 color) => new(MaterialKind.Lambert, color);
}
