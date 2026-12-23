using System;
using System.Collections.Generic;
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
    /// <summary>Every sun that gives light here. Empty means one like our own, at <see cref="SunPosition"/>. Worlds and craft are lit by the two that
    /// are brightest where they stand.</summary>
    public IReadOnlyList<SunView> Suns { get; init; } = [];
    /// <summary>What there is to see beyond the worlds; null for the sky the game was made with.</summary>
    public NightSky? Sky { get; init; }
    /// <summary>A sky not seen before may take a few frames to appear, for views that are leafed through. Until then the one before stays.</summary>
    public bool SkyMayWait { get; init; }
    /// <summary>How far the eye has been pulled out from the system, in light years. The worlds are then left behind, and the camera's position only
    /// says from which side it looks.</summary>
    public Vec3d Pulled { get; init; }
    /// <summary>A place to keep free of loose stones, and its radius: where a craft stands or is about to.</summary>
    public (Vec3d Position, double Radius) Clearing { get; init; }
    /// <summary>Share of their height that waves on water are drawn with: 0 in a hurry of game time, when they would only flicker.</summary>
    public double Waves { get; init; } = 1;
    /// <summary>Seconds of game time that pass between two pictures. Waves that turn over in less are left out.</summary>
    public double Pace { get; init; } = 1 / 60.0;
}

/// <summary>A sun as a source of light.</summary>
/// <param name="Luminosity">Light given off; 1 is our own Sun.</param>
/// <param name="Color">Colour of its light, as bright as white (luminance 1).</param>
public readonly record struct SunView(Vec3d Position, double Radius, double Luminosity, Vector3 Color);

/// <summary>Soft light of an enclosed hall in world axes with +Y up: glowing ceiling strips, walls, floor and one tall
/// opening to daylight. Radiances are linear; 1 is a white matte surface in full sun.</summary>
/// <param name="Opening">Unit direction towards the middle of the opening, level with the horizon.</param>
/// <param name="OpeningHalfWidth">Half its width as an angle, radians.</param>
public sealed record RoomLight(Vector3 Ceiling, Vector3 Walls, Vector3 Floor, Vector3 Lamps, Vector3 Daylight, Vector3 Opening, float OpeningHalfWidth);

/// <summary>Procedural surface treatment applied on top of a base colour.</summary>
public enum SurfaceFinish { Plain, PaintedPanels, BareMetal, Insulation, Glass, SolarCells, Ablator, Concrete, Rubber,
    /// <summary>Thin fabric that lets light through. UV: across a panel 0 to 1, and along it; V is raised by 2 on the inside.</summary>
    Cloth }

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

    // Colours of particular landforms, for bodies whose ground tells the renderer where they lie. Null leaves them out.
    /// <summary>Lava plains and maria.</summary>
    public float[]? PlainColor { get; init; }
    /// <summary>Dune fields and canyon floors.</summary>
    public float[]? SandColor { get; init; }
    public float[]? CrackColor { get; init; }
    public float[]? VolcanoColor { get; init; }
    /// <summary>0..1 contrast of the rock layers seen in cliffs and canyon walls.</summary>
    public float Strata { get; init; }
    /// <summary>What lives here; null on a dead world.</summary>
    public ClimateAppearance? Climate { get; init; }
    /// <summary>0..1 how many loose stones lie about.</summary>
    public float Boulders { get; init; }
    public StoneAppearance Stones { get; init; } = new();
    /// <summary>What the ground is made of up close, at most <see cref="MostPatterns"/>; later ones lie on top.</summary>
    public GroundAppearance[] Ground { get; init; } = [];
    public const int MostPatterns = 4;
    /// <summary>What kind of star it is; null is one like our own Sun.</summary>
    public StarAppearance? Star { get; init; }
    /// <summary>0..1 sheen of the ground: ice, glass, wet sand.</summary>
    public float Gloss { get; init; }
}

/// <summary>What kind of star it is.</summary>
/// <param name="Temperature">Of its surface, kelvin. Decides the colour of the star and of its light: 3000 is a red dwarf, 5800 the Sun, 20000 a blue giant.</param>
/// <param name="Spots">0..1 how much of it is covered in dark spots.</param>
/// <param name="Grain">Size of the seething cells of its surface; 1 is the Sun.</param>
/// <param name="Prominences">0..1 how much fire stands up from its edge.</param>
/// <param name="Corona">Strength of the pale crown round it; 1 is the Sun.</param>
public sealed record StarAppearance(float Temperature = 5800, float Spots = .4f, float Grain = 1, float Prominences = .35f, float Corona = 1)
{
    /// <summary>Colour of its light, white for the Sun, luminance 1.</summary>
    public Vector3 Light => StarCatalog.LightOf(Temperature);
    /// <summary>0 for stars like the Sun and hotter ones, 1 for red ones.</summary>
    public float Ruddy => Math.Clamp((5700 - Temperature) / 1700, 0, 1);
}

/// <summary>How a stone broke or wore: angular blocks, rounded cobbles, flat slabs, upright splinters, rough lumps of lava.</summary>
public enum StoneShape { Blocks, Cobbles, Slabs, Shards, Clinker }
/// <summary>The loose stones of a world; <see cref="PlanetAppearance.Boulders"/> says how many there are.</summary>
/// <param name="Largest">Width of the largest boulders in metres. Each is rarer the larger it is.</param>
/// <param name="Clusters">0..1: from evenly spread to lying in swarms with bare ground between.</param>
/// <param name="Dust">0..1 how much of the ground's colour lies on top of them.</param>
/// <param name="Color">Null takes the colour of the cliffs.</param>
public sealed record StoneAppearance(StoneShape Shape = StoneShape.Blocks, float Largest = 6, float Clusters = .7f, float Dust = .4f, float[]? Color = null);

/// <summary>A relief that repeats over the ground. The order is the order of the layers in patterns.comp, after soil and craters.</summary>
public enum GroundPattern { Ripples, Cracks, Plates, Ropes, Slabs, Pebbles }
/// <summary>Parts of the land that a pattern can be limited to. Mirrored in planet.frag.</summary>
public enum GroundPlace { Everywhere, Sand, Plains, Cracks, Volcanoes, Slopes, Flats, Open, Ice }

/// <summary>One relief of the ground, part of the shading alone: a craft stands on the terrain below it.</summary>
/// <param name="Size">Metres from one ripple, plate, slab or stone to the next.</param>
/// <param name="Strength">How steep it is; 1 suits the pattern.</param>
/// <param name="On">Where it lies.</param>
/// <param name="Echoes">How often it returns, each time four times larger, when seen from farther away.</param>
/// <param name="Tone">How much brighter its high parts are than its low ones.</param>
/// <param name="Color">Paint for what the pattern marks: grooves, crests, single stones. Null paints nothing.</param>
/// <param name="Cover">0..1 how well that paint covers.</param>
/// <param name="Bare">0..1 share of that ground which it leaves bare, in patches some tens of metres wide. The next pattern in the list does not know of them.</param>
/// <param name="Glow">Share of the body's glow that shines out of what the pattern marks.</param>
public sealed record GroundAppearance(GroundPattern Pattern, float Size, float Strength = 1, GroundPlace On = GroundPlace.Everywhere, int Echoes = 1, float Tone = 0, float[]? Color = null, float Cover = .5f, float Bare = 0, float Glow = 0)
{
    /// <summary>How many ripples, plates or stones lie along one side of the repeating texture. Mirrors patterns.comp.</summary>
    internal float Across => Pattern switch { GroundPattern.Ripples => 20, GroundPattern.Cracks => 7, GroundPattern.Pebbles => 16, GroundPattern.Slabs => 6, _ => 5 };
}

/// <summary>Weather averages and the plant cover they allow. Lengths in metres, colours linear.</summary>
/// <param name="LapsePerKilometre">Cooling with height; decides where the snow line runs.</param>
/// <param name="MoistureScale">Size of wet and dry regions.</param>
/// <param name="MoistureBias">Added to moisture everywhere: positive for a greener world.</param>
public sealed record ClimateAppearance(float EquatorCelsius = 29, float PoleCelsius = -34, float LapsePerKilometre = 8.5f, float MoistureScale = 300000, float MoistureBias = 0, int Seed = 1)
{
    public float[] Forest { get; init; } = [.020f, .042f, .012f];
    public float[] Grass { get; init; } = [.085f, .125f, .030f];
    public float[] Steppe { get; init; } = [.24f, .20f, .085f];
    public float[] Desert { get; init; } = [.46f, .30f, .15f];
    public float[] Beach { get; init; } = [.52f, .44f, .30f];
    public float[] Tundra { get; init; } = [.15f, .13f, .08f];
}
public enum PlanetKind { Rocky, GasGiant, Star, Ice, Lava, Asteroid }
/// <param name="FreezesBelow">Celsius of the air, on a world with a climate. Colder seas are covered in ice and snow. Null never freezes.</param>
/// <param name="Roughness">Of the smallest ripples, which are there even without wind: 0 for a mirror.</param>
public sealed record OceanAppearance(float[] ShallowColor, float[] DeepColor, float LevelMeters = 0, float Roughness = .15f, float? FreezesBelow = null)
{
    /// <summary>Mean wind over the water, m/s. It blows from a third to a good one and a half times as hard, by place and hour, and raises waves and whitecaps.</summary>
    public float Wind { get; init; } = 6;
    /// <summary>Height of the waves that the wind raises, next to those on water in the same wind. Thick liquids stay lower.</summary>
    public float Waves { get; init; } = 1;
    /// <summary>Height from trough to crest, in metres, of the long low waves that a storm somewhere else has sent.</summary>
    public float Swell { get; init; } = .8f;
    /// <summary>How readily the liquid foams: 1 for salt water, 0 for one that never does.</summary>
    public float Foam { get; init; } = 1;
    /// <summary>Metres one sees down into it.</summary>
    public float Clarity { get; init; } = 12;
}
/// <param name="Rayleigh">Sea-level scattering coefficients per metre for R, G, B.</param>
public sealed record AtmosphereAppearance(float[] Rayleigh, float Mie = 4e-6f, float HeightMeters = 70000, float ScaleHeightMeters = 8000, float MieScaleHeightMeters = 1200, float MieAnisotropy = .76f)
{
    /// <summary>Tint of light scattered by haze; the remainder is absorbed. White for clean haze, rusty for dust.</summary>
    public float[] MieColor { get; init; } = [1, 1, 1];
    /// <summary>Absorption per metre at the centre of a high ozone-like layer, for blue twilight.</summary>
    public float[] Absorption { get; init; } = [0, 0, 0];
    /// <summary>Share of the air's haze laid over the ground, 0..1. Below 1 distant land keeps its colour while the sky and the sunsets keep theirs.</summary>
    public float GroundHaze { get; init; } = 1;
    /// <summary>Extra air a low sun shines through, as a share of what is there. The horizon of a small world is near, and its sunsets would be pale.</summary>
    public float SunsetDepth { get; init; }
    /// <summary>How much more tightly haze scatters blue forward than red, in units of anisotropy. Fine dust does this, and its sunsets are blue.</summary>
    public float Aureole { get; init; }
    /// <summary>0..1 share of the light in haze that goes to every side alike instead of mostly forward. Coarse dust and drops have both: a glow around the sun, and a sky that is bright all round.</summary>
    public float Evenness { get; init; }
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
    /// <summary>The full description of the ground, used instead of <paramref name="HeightAt"/> when present.</summary>
    public IGround? Ground { get; init; }
    /// <summary>At the surface, m/s². Waves on water run faster where it is strong.</summary>
    public double Gravity { get; init; } = 9.81;
}

/// <summary>Render cost against looks. High targets a desktop GPU at high resolution, Low an integrated one.</summary>
public enum RenderQuality { Low, Medium, High }

/// <summary>Camera-facing soft particle. Size is a world radius in metres, clamped to <see cref="MinPixels"/>.</summary>
public readonly record struct Sprite(Vec3d Position, float Radius, Vector4 Color, float MinPixels = 0, float Rotation = 0, SpriteShape Shape = SpriteShape.Soft)
{
    /// <summary>From its middle to where it is drawn out to, world axes, metres. Zero for something round.</summary>
    public Vec3d Stretch { get; init; }
}
/// <remarks>5 is a streak, see <see cref="SceneRenderer.DrawStreak"/>. Spray is water torn into drops.</remarks>
public enum SpriteShape { Soft, Smoke, Spark, Ring, Flare, Spray = 6 }
public enum SpriteBlend { Alpha, Additive }

/// <summary>Rocket exhaust drawn as a volume-like additive cone.</summary>
/// <param name="Position">World position of the nozzle exit.</param>
/// <param name="Direction">Unit exhaust direction, world axes.</param>
/// <param name="Expansion">0 at sea level (tight, shock diamonds) to 1 in vacuum (wide and faint).</param>
public readonly record struct PlumeInstance(Vec3d Position, Vec3d Direction, float NozzleRadius, float Throttle, float Expansion, Vector3 Color, int Seed);
