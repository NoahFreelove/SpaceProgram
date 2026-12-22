using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;

namespace Game.Rendering;

/// <summary>Frame-global inputs. World positions are doubles; the renderer alone narrows them.</summary>
/// <param name="TimeSeconds">Animation clock for clouds, water and flicker; never affects simulation.</param>
/// <param name="Exposure">Linear exposure multiplier before tone mapping.</param>
/// <param name="ExposureCeiling">How far automatic exposure may open in the dark. Lower it where the sky
/// is only a backdrop, or the Milky Way ends up brighter than what is drawn over it.</param>
public readonly record struct SceneView(CameraState Camera, Vec3d SunPosition, double SunRadius, double TimeSeconds, float Exposure = 1, float ExposureCeiling = 12)
{
    /// <summary>Set while the camera is indoors: meshes are then filled by, and reflect, this room instead of the sky.</summary>
    public RoomLight? Room { get; init; }
}

/// <summary>Soft light of an enclosed hall in world axes with +Y up: glowing ceiling strips, walls, floor and one tall
/// opening to daylight. Radiances are linear; 1 is a white matte surface in full sun.</summary>
/// <param name="Opening">Unit direction towards the middle of the opening, level with the horizon.</param>
/// <param name="OpeningHalfWidth">Half its width as an angle, radians.</param>
public sealed record RoomLight(Vector3 Ceiling, Vector3 Walls, Vector3 Floor, Vector3 Lamps, Vector3 Daylight, Vector3 Opening, float OpeningHalfWidth);

/// <summary>Procedural surface treatment applied on top of a base colour.</summary>
public enum SurfaceFinish { Plain, PaintedPanels, BareMetal, Insulation, Glass, SolarCells, Ablator, Concrete, Rubber }

/// <summary>Look of one mesh. Deliberately artist-sized rather than physically exhaustive.</summary>
public readonly record struct SurfaceMaterial(Vector4 BaseColor)
{
    public SurfaceFinish Finish { get; init; }
    public float Metallic { get; init; }
    public float Roughness { get; init; } = .6f;
    /// <summary>Linear HDR light added regardless of the sun.</summary>
    public Vector3 Emissive { get; init; }
    /// <summary>0..1 re-entry/engine heating; the renderer maps it to an incandescent glow.</summary>
    public float Heat { get; init; }
    public Texture2D? Albedo { get; init; }
    public bool CastsShadow { get; init; } = true;
}

/// <summary>How a celestial body looks. Loaded from the <c>planets</c> content category, keyed by body name.</summary>
/// <remarks>Colours are linear RGB triples. Heights are metres above the datum radius.</remarks>
public sealed record PlanetAppearance
{
    public string Id { get; init; } = "";
    public PlanetKind Kind { get; init; } = PlanetKind.Rocky;
    public float[] LowColor { get; init; } = [.18f, .2f, .13f];
    public float[] MidColor { get; init; } = [.32f, .27f, .19f];
    public float[] HighColor { get; init; } = [.45f, .43f, .42f];
    public float[] CliffColor { get; init; } = [.25f, .23f, .21f];
    public float[] PoleColor { get; init; } = [.85f, .9f, .95f];
    /// <summary>|latitude| in degrees where polar ice begins; 90 disables it.</summary>
    public float PoleLatitude { get; init; } = 90;
    public OceanAppearance? Ocean { get; init; }
    public AtmosphereAppearance? Atmosphere { get; init; }
    public CloudAppearance? Clouds { get; init; }
    public RingAppearance? Rings { get; init; }
    /// <summary>Linear radiance of self-lit surfaces (stars, lava).</summary>
    public float[] Glow { get; init; } = [0, 0, 0];
    public float CityLights { get; init; }
    /// <summary>0..1 amount of small impact craters added by shading, below the scale of real terrain.</summary>
    public float Craters { get; init; }
    /// <summary>0..1 strength of long surface cracks: ice lineae, or glowing fissures on a lava world.</summary>
    public float Fractures { get; init; }
    /// <summary>Strength of the shaded small-scale relief; 1 suits ordinary rock.</summary>
    public float Relief { get; init; } = 1;
    /// <summary>Gas giants: contrast of the cloud bands, and how strongly storms disturb them.</summary>
    public float Bands { get; init; } = 1;
    public float Storms { get; init; } = .5f;
}
public enum PlanetKind { Rocky, GasGiant, Star, Ice, Lava, Asteroid }
public sealed record OceanAppearance(float[] ShallowColor, float[] DeepColor, float LevelMeters = 0, float Roughness = .15f);
/// <param name="Rayleigh">Sea-level scattering coefficients per metre for R, G, B.</param>
public sealed record AtmosphereAppearance(float[] Rayleigh, float Mie = 4e-6f, float HeightMeters = 70000, float ScaleHeightMeters = 8000, float MieScaleHeightMeters = 1200, float MieAnisotropy = .76f)
{
    /// <summary>Tint of light scattered by haze; the remainder is absorbed. White for clean haze, rusty for dust.</summary>
    public float[] MieColor { get; init; } = [1, 1, 1];
    /// <summary>Absorption per metre at the centre of a high ozone-like layer, for blue twilight.</summary>
    public float[] Absorption { get; init; } = [0, 0, 0];
}
public sealed record CloudAppearance(float Coverage = .5f, float AltitudeMeters = 6000, float[]? Color = null, float WindSpeed = 20);
/// <param name="InnerRadius">In multiples of the body radius, like <paramref name="OuterRadius"/>.</param>
public sealed record RingAppearance(float InnerRadius, float OuterRadius, float[] Color, float Opacity = .7f);

/// <summary>One frame's pose and shape of a celestial body.</summary>
/// <param name="HeightAt">Height above the datum radius by body-fixed unit direction, or null for a smooth sphere.</param>
/// <param name="HeightAmplitude">Hard bound on |HeightAt|.</param>
/// <param name="SurfaceGeneration">Change this whenever HeightAt changes (new crater) to rebuild cached terrain.</param>
public readonly record struct PlanetInstance(string Name, Vec3d Position, QuatD Orientation, double Radius, PlanetAppearance Appearance,
    Func<Vec3d, double>? HeightAt = null, double HeightAmplitude = 0, long SurfaceGeneration = 0)
{
    /// <summary>Height including the sea floor, when <paramref name="HeightAt"/> is clamped to the water
    /// surface. Lets the ocean show its depth; null treats all water as deep.</summary>
    public Func<Vec3d, double>? SolidHeightAt { get; init; }
}

/// <summary>Render cost against looks. High targets a desktop GPU at high resolution, Low an integrated one.</summary>
public enum RenderQuality { Low, Medium, High }

/// <summary>Camera-facing soft particle. Size is a world radius in metres, clamped to <see cref="MinPixels"/>.</summary>
public readonly record struct Sprite(Vec3d Position, float Radius, Vector4 Color, float MinPixels = 0, float Rotation = 0, SpriteShape Shape = SpriteShape.Soft);
public enum SpriteShape { Soft, Smoke, Spark, Ring, Flare }
public enum SpriteBlend { Alpha, Additive }

/// <summary>Rocket exhaust drawn as a volume-like additive cone.</summary>
/// <param name="Position">World position of the nozzle exit.</param>
/// <param name="Direction">Unit exhaust direction, world axes.</param>
/// <param name="Expansion">0 at sea level (tight, shock diamonds) to 1 in vacuum (wide and faint).</param>
public readonly record struct PlumeInstance(Vec3d Position, Vec3d Direction, float NozzleRadius, float Throttle, float Expansion, Vector3 Color, int Seed);
