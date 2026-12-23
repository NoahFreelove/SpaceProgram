using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Planets, air, clouds, rings, sun and stars.
public sealed partial class SceneRenderer
{
    private const float SunDisc = 150;   // radiance; far below the real sun, far above anything a display can show
    private const float GalaxyGain = .026f, StarGain = 3.2f;
    private const int RingSegments = 256;

    /// <summary>GPU data derived from one appearance: tables and maps that do not change between frames.</summary>
    private sealed class PlanetResources : IDisposable
    {
        internal required PlanetAppearance Look; internal required double Radius; internal AtmosphereTables? Tables; internal GpuTexture? Transmittance, MultiScatter, Irradiance, Weather, Land, RingProfile; internal Vector3 Seed;
        public void Dispose() { Transmittance?.Dispose(); MultiScatter?.Dispose(); Irradiance?.Dispose(); Weather?.Dispose(); Land?.Dispose(); RingProfile?.Dispose(); }
    }

    private readonly Dictionary<string, PlanetResources> _resources = new(StringComparer.Ordinal);
    private readonly List<BodyFrame> _order = [];
    private ShaderProgram? _planetPlain;
    private ShaderProgram _planet = null!, _planetLow = null!, _giant = null!, _air = null!, _sky = null!, _star = null!, _sun = null!, _cloud = null!, _cloudFilter = null!, _cloudBlend = null!, _ring = null!, _point = null!, _weather = null!;
    private GpuTexture _groundNoise = null!, _craterNoise = null!, _cloudNoise = null!, _patterns = null!, _galaxy = null!, _blackTable = null!, _blackCube = null!;
    private uint _starVao, _starBuffer;
    private int _starCount;

    private unsafe void CreateWorldResources()
    {
        _planet = ShaderProgram.Graphics(_gl, "planet.vert", "planet.frag", "GROUND"); _planetLow = ShaderProgram.Graphics(_gl, "planet.vert", "planet.frag", "GROUND", "LOW"); _giant = ShaderProgram.Graphics(_gl, "planet.vert", "giant.frag"); _air = ShaderProgram.Fullscreen(_gl, "atmosphere.frag"); _sky = ShaderProgram.Fullscreen(_gl, "sky.frag");
        _star = ShaderProgram.Graphics(_gl, "star.vert", "star.frag"); _sun = ShaderProgram.Graphics(_gl, "sun.vert", "sun.frag"); _cloud = ShaderProgram.Fullscreen(_gl, "clouds.frag"); _cloudFilter = ShaderProgram.Fullscreen(_gl, "cloudfilter.frag"); _cloudBlend = ShaderProgram.Fullscreen(_gl, "cloudblend.frag");
        _ring = ShaderProgram.Graphics(_gl, "ring.vert", "ring.frag"); _point = ShaderProgram.Graphics(_gl, "point.vert", "point.frag"); _weather = ShaderProgram.Compute(_gl, "weather.comp");
        _groundNoise = NoiseVolume(0, SizedInternalFormat.Rgba16f); _craterNoise = NoiseVolume(1, SizedInternalFormat.Rgba16f); _cloudNoise = NoiseVolume(2, SizedInternalFormat.Rgba8); _patterns = GroundPatterns();
        const int galaxy = 1024; _galaxy = new(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.R11fG11fB10f, galaxy, galaxy, levels: 6);
        using (var program = ShaderProgram.Compute(_gl, "galaxy.comp")) { _galaxy.BindImage(0); Dispatch(program, 16, galaxy, galaxy, 6, GalaxyWork); }
        _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits); _galaxy.GenerateMipmaps();
        _blackTable = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.Rgb16f, 1, 1).Upload([0, 0, 0]); _blackCube = new(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.Rgba8, 1, 1); unsafe { _gl.ClearTexImage(_blackCube.Handle, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null); }
        var stars = StarCatalog.Create(20261222, 16000); _starCount = stars.Length / StarCatalog.FloatsPerStar; _gl.CreateBuffers(1, out _starBuffer); _gl.CreateVertexArrays(1, out _starVao);
        fixed (float* p = stars) _gl.NamedBufferStorage(_starBuffer, (nuint)(stars.Length * sizeof(float)), p, BufferStorageMask.None);
        _gl.VertexArrayVertexBuffer(_starVao, 0, _starBuffer, 0, StarCatalog.FloatsPerStar * sizeof(float));
        for (uint a = 0; a < 2; a++) { _gl.EnableVertexArrayAttrib(_starVao, a); _gl.VertexArrayAttribFormat(_starVao, a, a == 0 ? 4 : 3, VertexAttribType.Float, false, a * 4 * sizeof(float)); _gl.VertexArrayAttribBinding(_starVao, a, 0); }
    }

    private GpuTexture NoiseVolume(int mode, SizedInternalFormat format)
    {
        const int size = 128; var volume = new GpuTexture(_gl, TextureTarget.Texture3D, format, size, size, size, 8, repeat: true);
        using var program = ShaderProgram.Compute(_gl, "noise.comp", $"MODE {mode}"); volume.BindImage(0); Dispatch(program, 8, size, size, size, NoiseWork, 8);
        _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits); volume.GenerateMipmaps(); return volume;
    }

    /// <summary>Side of a repeating ground pattern in texels, and how many there are: soil, craters, then every <see cref="GroundPattern"/>.</summary>
    internal const int PatternTexels = 512;
    internal static readonly int PatternLayers = 2 + Enum.GetValues<GroundPattern>().Length;
    private GpuTexture GroundPatterns()
    {
        var patterns = new GpuTexture(_gl, TextureTarget.Texture2DArray, SizedInternalFormat.Rgba8, PatternTexels, PatternTexels, PatternLayers, 10, repeat: true);
        using var program = ShaderProgram.Compute(_gl, "patterns.comp"); patterns.BindImage(0); Dispatch(program, 8, PatternTexels, PatternTexels, PatternLayers, PatternWork);
        _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits); patterns.GenerateMipmaps();
        return patterns;
    }

    private readonly Dictionary<PlanetAppearance, (double Radius, Task<AtmosphereTables> Work)> _prepared = new(ReferenceEqualityComparer.Instance); private Task _preparing = Task.CompletedTask;

    /// <summary>Works out ahead of time, on a few other threads, how light goes through the air of a world. The first picture of it would have to wait for that.</summary>
    /// <returns>Whether that is done, or there is nothing to do.</returns>
    public bool Prepare(PlanetAppearance look, double radius)
    {
        ArgumentNullException.ThrowIfNull(look); if (look.Atmosphere is not { } air || WaitForTerrain) return true;
        if (!_prepared.TryGetValue(look, out var known) || known.Radius != radius)
        {
            // One world after the other, and most of the machine left to the picture.
            var work = _preparing.ContinueWith(_ => TablesFor(look, air, radius, Math.Max(1, Environment.ProcessorCount / 4)), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default); _preparing = work; _prepared[look] = known = (radius, work);
        }
        return known.Work.IsCompleted;
    }
    private static AtmosphereTables TablesFor(PlanetAppearance look, AtmosphereAppearance air, double radius, int threads = -1) { var mean = MeanColor(look, 1e9); return new(AtmosphereMedium.From(air, radius, (mean.X + mean.Y + mean.Z) / 3), threads); }

    private PlanetResources ResourcesFor(in PlanetInstance planet)
    {
        if (_resources.TryGetValue(planet.Name, out var known)) { if (ReferenceEquals(known.Look, planet.Appearance) && known.Radius == planet.Radius) return known; known.Dispose(); }
        var look = planet.Appearance; int seed = StableHash(planet.Name); var made = new PlanetResources { Look = look, Radius = planet.Radius, Seed = new((seed & 1023) / 1024f, (seed >> 10 & 1023) / 1024f, (seed >> 20 & 1023) / 1024f) };
        if (look.Atmosphere is { } air)
        {
            var tables = made.Tables = _prepared.TryGetValue(look, out var ahead) && ahead.Radius == planet.Radius && ahead.Work.IsCompletedSuccessfully ? ahead.Work.Result : TablesFor(look, air, planet.Radius);
            made.Transmittance = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.Rgb32f, AtmosphereTables.TransmittanceWidth, AtmosphereTables.TransmittanceHeight).Upload(tables.Transmittance);
            made.MultiScatter = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.Rgb32f, AtmosphereTables.MultiSize, AtmosphereTables.MultiSize).Upload(tables.MultiScatter);
            made.Irradiance = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.Rgb32f, AtmosphereTables.IrradianceWidth, 1).Upload(tables.Irradiance);
        }
        if (look.Clouds is not null)
        {
            const int size = 1024; made.Weather = new(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.Rgba8, size, size, levels: 9); _weather.Set("uSeed", seed & 0xffff); _weather.Set("uDeck", look.Clouds.Coverage > 1 ? 1f : 0); _cloudNoise.Bind(13); made.Weather.BindImage(0);
            Dispatch(_weather, 16, size, size, 6, WeatherWork); _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits); made.Weather.GenerateMipmaps();
        }
        if (look.Rings is not null) made.RingProfile = new GpuTexture(_gl, TextureTarget.Texture2D, SizedInternalFormat.Rgb16f, 2048, 1).Upload(BuildRingProfile((ulong)seed, 2048));
        return _resources[planet.Name] = made;
    }

    /// <summary>FNV-1a, because string.GetHashCode changes from run to run.</summary>
    internal static int StableHash(string text) { uint h = 2166136261; foreach (char c in text) h = (h ^ c) * 16777619; return (int)(h & 0x3fffffff); }

    /// <summary>Opacity across a ring system from inner to outer edge: broad belts, sharp gaps, fine ringlets.</summary>
    internal static float[] BuildRingProfile(ulong seed, int width)
    {
        var random = new SplitMix64(seed); var waves = new (double Frequency, double Phase, double Size)[22]; for (int i = 0; i < waves.Length; i++) waves[i] = (3 * Math.Pow(1.33, i) * random.NextInRange(.85, 1.15), random.NextInRange(0, 2 * Math.PI), Math.Pow(.90, i));
        var gaps = new (double At, double Width)[7]; for (int i = 0; i < gaps.Length; i++) gaps[i] = i == 0 ? (.66, .022) : (random.NextInRange(.08, .97), random.NextInRange(.0015, .006));
        var pixels = new float[width * 3];
        for (int x = 0; x < width; x++)
        {
            double r = (x + .5) / width, sum = 0; foreach (var (frequency, phase, size) in waves) sum += Math.Sin(r * frequency * 2 * Math.PI + phase) * size;
            double belt = r < .27 ? .20 + .35 * r / .27 : r < .64 ? .95 : r < .69 ? .55 : .62, density = belt * (1 + sum * .13); foreach (var (at, half) in gaps) density *= Math.Clamp((Math.Abs(r - at) - half) / (half * .25 + .0008), .02, 1);
            density *= Math.Clamp(r / .02, 0, 1) * Math.Clamp((1 - r) / .012, 0, 1); pixels[x * 3] = pixels[x * 3 + 1] = pixels[x * 3 + 2] = (float)Math.Clamp(density, 0, 1);
        }
        return pixels;
    }

    private static readonly ClimateAppearance Lifeless = new();
    private void SetLook(ShaderProgram p, PlanetAppearance look, PlanetResources resources, SurfaceShape shape)
    {
        bool painted = shape.Ground is null; double range = painted ? 3000 : shape.Amplitude; float polar = look.PoleLatitude >= 90 ? 9 : look.PoleLatitude * MathF.PI / 180;
        p.Set("uLow", Color(look.LowColor)); p.Set("uMid", Color(look.MidColor)); p.Set("uHigh", Color(look.HighColor)); p.Set("uPole", Color(look.PoleColor)); p.Set("uSeedOffset", resources.Seed);
        if (look.Kind == PlanetKind.GasGiant) { p.Set("uTerrain", new Vector4(0, polar, look.Storms, look.Bands)); return; }
        p.Set("uCliff", Color(look.CliffColor)); p.Set("uGlow", Color(look.Glow)); p.Set("uTerrain", new Vector4((float)range, polar, look.Relief, painted ? 1 : 0)); p.Set("uFeatures", new Vector4(look.Craters, look.Fractures, look.CityLights, (float)look.Kind));
        p.Set("uShallow", Color(look.Ocean?.ShallowColor ?? [0, 0, 0])); p.Set("uDeep", Color(look.Ocean?.DeepColor ?? [0, 0, 0])); p.Set("uOcean", new Vector4(look.Ocean is null ? 0 : 1, look.Ocean?.LevelMeters ?? 0, look.Ocean?.Roughness ?? 0, look.Climate is null || painted ? -1000 : look.Ocean?.FreezesBelow ?? -1000));
        void Landform(string name, float[]? color) => p.Set(name, new Vector4(color is null ? Vector3.Zero : Color(color), color is null || painted ? 0 : 1));
        Landform("uPlain", look.PlainColor); Landform("uSand", look.SandColor); Landform("uCrack", look.CrackColor); Landform("uVolcano", look.VolcanoColor);
        var climate = look.Climate ?? Lifeless; p.Set("uForest", Color(climate.Forest)); p.Set("uGrass", Color(climate.Grass)); p.Set("uSteppe", Color(climate.Steppe)); p.Set("uDesert", Color(climate.Desert)); p.Set("uBeach", Color(climate.Beach)); p.Set("uTundra", Color(climate.Tundra));
        p.Set("uCover", new Vector4(look.Climate is null || painted ? 0 : 1, look.Strata, (float)_treeReach, 0));
        Span<Vector4> pattern = stackalloc Vector4[PlanetAppearance.MostPatterns], paint = stackalloc Vector4[PlanetAppearance.MostPatterns], extra = stackalloc Vector4[PlanetAppearance.MostPatterns]; int patchy = 0, patterns = painted ? 0 : Math.Min(look.Ground.Length, PlanetAppearance.MostPatterns);
        for (int i = 0; i < patterns; i++) { var g = look.Ground[i]; pattern[i] = new(2 + (int)g.Pattern, g.Size * g.Across, g.Strength, (int)g.On); paint[i] = new(g.Color is null ? Vector3.Zero : Color(g.Color), g.Color is null ? 0 : g.Cover); extra[i] = new(g.Tone, g.Echoes, g.Glow, g.Bare); if (g.Bare > 0) patchy = 1; }
        p.Set("uPatternCount", patterns); p.Set("uPatchy", patchy); if (patterns > 0) { p.Set("uPattern", pattern); p.Set("uPatternPaint", paint); p.Set("uPatternExtra", extra); }
        p.Set("uGloss", look.Gloss); p.Set("uWaveClock", (float)(_view.TimeSeconds * .055 % 1024));
    }

    private void RenderBackground()
    {
        BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha, DepthFunction.Gequal); BindBody(_host); _groundNoise.Bind(2);
        // Faint light is washed out by a bright sky; the stars do this per star in their vertex shader.
        double sky = 0; if (_host is { Resources.Tables: { } tables } host && host.Altitude < (tables.Medium.TopRadius - tables.Medium.GroundRadius) * 1000)
        {
            Vec3d up = (_view.Camera.WorldPosition - host.Instance.Position).Normalized(); sky = tables.ZenithLuminance(host.Altitude / 1000, Vec3d.Dot(up, host.Sun.Way)); if (host.Twin) sky += tables.ZenithLuminance(host.Altitude / 1000, Vec3d.Dot(up, host.Sun2.Way)) * host.Sun2.Strength / host.Sun.Strength;
        }
        _skyGlare = sky; _galaxy.Bind(1); _sky.Set("uGain", (float)(GalaxyGain * Math.Exp(-sky * 900))); DrawFullscreen(_sky, _scene, 2);
        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One); var stars = For(_star, _host); stars.Set("uGain", StarGain); stars.Set("uPixelScale", _scene.Height / 1080f); stars.Use(); _gl.BindVertexArray(_starVao); _gl.DrawArrays(PrimitiveType.Points, 0, (uint)_starCount); _drawCalls++;

        // Bodies too small to resolve keep shining as points, brighter than physics so the player can find them.
        foreach (var body in _bodies)
        {
            if (!body.AsPoint) continue;
            _point.Set("uPosition", CameraRelative.ToRenderPosition(body.Instance.Position, _view.Camera.WorldPosition)); _point.Set("uSize", 7f * _scene.Height / 1080); _point.Set("uColor", new Vector4(PointColor(body), 1)); _point.Set("uHardness", 1f);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One); _point.Use(); _gl.BindVertexArray(_emptyVao); _gl.DrawArrays(PrimitiveType.Points, 0, 1); _drawCalls++;
        }

        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        bool drawn = false;
        foreach (var body in _bodies) if (body.IsStar) { DrawStar(body.Instance.Position, body.Instance.Radius, body.Look); drawn |= (body.Instance.Position - _view.SunPosition).Length < Math.Max(1, _view.SunRadius); }
        if (!drawn && _view.SunRadius > 0) DrawStar(_view.SunPosition, _view.SunRadius, null);
        ResetState();
    }

    private void DrawStar(in Vec3d position, double radius, PlanetAppearance? look)
    {
        Vec3d to = position - _view.Camera.WorldPosition; double distance = to.Length; if (distance <= radius * 1.0001) return;
        float angle = (float)Math.Asin(radius / distance), extent = Math.Min(9, 1.35f / angle); var glow = Color(look?.Glow ?? [1, .96f, .90f]); float peak = Math.Max(glow.X, Math.Max(glow.Y, glow.Z)); if (peak > 0) glow /= peak; else glow = Vector3.One;
        // Up close the disc fills the view, so it is shown as bright as a surface can usefully be.
        float disc = (float)(SunDisc * Math.Clamp(Math.Pow(.05 / angle, 2), .012, 1)); float near = _frame.Forward.W;
        _sun.Set("uStar", new Vector4(CameraRelative.ToRenderDirection(to / distance), angle)); _sun.Set("uExtent", extent); _sun.Set("uTint", glow); _sun.Set("uDisc", disc); _sun.Set("uStarDepth", (float)(near / distance)); _sun.Set("uSpin", (float)(_view.TimeSeconds * 2.6e-6 % (2 * Math.PI)));
        _sun.Use(); _gl.BindVertexArray(_emptyVao); _gl.DrawArrays(PrimitiveType.TriangleStrip, 0, 4); _drawCalls++;
    }

    /// <summary>Rings, air and clouds of every body, farthest body first.</summary>
    private void RenderAir()
    {
        _order.Reverse();
        foreach (var body in _order)
        {
            if (body.IsStar || body.AsPoint) continue;
            bool ringed = body.Look.Rings is not null, airy = body.Resources.Tables is not null, rubble = RubbleOf(body.Instance.Name) is not null; if (!ringed && !airy && !rubble && body.Look.Clouds is null) continue;
            RenderEventsBehind(body); if (rubble) DrawRubbleRing(body, -1); BindBody(body);
            if (ringed) { _timers.Begin("rings"); DrawRing(body, -1); }
            if (airy && Has(LandscapeFeatures.Air))
            {
                _timers.Begin("air"); DrawAir(body, _scene);
            }
            if (body.Look.Clouds is not null && body.AngularPixels > 6 && Has(LandscapeFeatures.Clouds)) { _timers.Begin("clouds"); bool far = body.Altitude > body.Instance.Radius * CloudsFar; _cloudsShown = far ? _cloudsFarSmooth : _cloudsSmooth; DrawClouds(body, far ? _cloudsFar : _clouds, _cloudsShown, _scene); }
            if (ringed) { BindBody(body); _timers.Begin("rings"); DrawRing(body, 1); }
            if (rubble) DrawRubbleRing(body, 1);
        }
        RenderEventsBehind(null); ResetState();
    }

    private void DrawAir(BodyFrame body, RenderTarget target)
    {
        BlendState(BlendingFactor.One, (BlendingFactor)GLEnum.Src1Color);
        double sink = body.Shape.Amplitude; var program = For(_air, body); program.Set("uSolid", (float)((body.Instance.Radius - sink) / 1000 * .9995));
        // Nothing in the shell is nearer than the thinnest way out of it, which lets the depth test skip covered pixels.
        double top = (body.Resources.Tables!.Medium.TopRadius * 1000) - body.Instance.Radius, exit = body.Altitude < top ? Math.Max(1, top - body.Altitude) : body.Altitude - top + 1; DrawFullscreen(program, target, body.Twin ? AirReads(_quality) * 2 : AirReads(_quality), (float)Math.Min(1, _frame.Forward.W / (exit * .5)));
    }

    private void DrawRing(BodyFrame body, int half)
    {
        var ring = For(_ring, body);         BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); _groundNoise.Bind(2); ring.Set("uHalf", (float)half); ring.Use(); _gl.BindVertexArray(_emptyVao); _gl.DrawArrays(PrimitiveType.TriangleStrip, 0, RingSegments * 2 + 2); _drawCalls++;
    }

    /// <summary>Altitude, in radii, from which rays cross the clouds steeply: fewer steps do, and what counts is how fine the picture is.</summary>
    private const double CloudsFar = .1;
    private void DrawClouds(BodyFrame body, RenderTarget clouds, RenderTarget smooth, RenderTarget target)
    {
        // Two outputs are illegal while the air pass's dual-source factors are still set, even with blending off.
        clouds.Bind(); _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.Zero); _gl.Disable(EnableCap.CullFace);
        var cloud = For(_cloud, body);
        // At full resolution a wide filter would cost more sharpness than its smoother steps are worth.
        bool far = body.Altitude > body.Instance.Radius * CloudsFar; int pattern = far || clouds.Width == target.Width ? 2 : 4; cloud.Set("uSteps", clouds == _cloudsFar && clouds != _clouds ? Settings.CloudSteps / 2 : Settings.CloudSteps); cloud.Set("uPattern", pattern); cloud.Set("uCirrus", Has(LandscapeFeatures.Cirrus) ? 1 : 0); _cloudFilter.Set("uPattern", pattern); cloud.Set("uSolid", (float)(body.Instance.Radius / 1000 * .9995)); DrawFullscreen(cloud, clouds, (body.Twin ? CloudReads(_quality) * 2 : CloudReads(_quality)));
        smooth.Bind(); clouds.Color!.Bind(0); clouds.Second!.Bind(1); DrawFullscreen(_cloudFilter, smooth, 34);
        target.Bind(); _gl.Enable(EnableCap.DepthTest); BlendState(BlendingFactor.One, BlendingFactor.SrcAlpha); smooth.Color!.Bind(0); smooth.Second!.Bind(1); DrawFullscreen(_cloudBlend, target, 10, 1);
    }

    private void DisposeWorld()
    {
        foreach (var r in _resources.Values) r.Dispose();
        _planetPlain?.Dispose(); foreach (var p in new[] { _planet, _planetLow, _giant, _air, _sky, _star, _sun, _cloud, _cloudFilter, _cloudBlend, _ring, _point, _weather }) p.Dispose();
        foreach (var t in new[] { _groundNoise, _craterNoise, _cloudNoise, _patterns, _galaxy, _blackTable, _blackCube }) t.Dispose();
        _gl.DeleteBuffer(_starBuffer); _gl.DeleteVertexArray(_starVao);
    }
}
