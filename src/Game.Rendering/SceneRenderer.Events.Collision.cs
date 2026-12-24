using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A world whose ground melts, or has melted.</summary>
/// <param name="Body">Name as submitted with <see cref="SceneRenderer.DrawPlanet"/>.</param>
/// <param name="Site">Where another world touched it, unit vector in the axes the melt is painted in.</param>
/// <param name="Front">Angle from there to which the ground has melted, radians. More than half a turn when it has gone round.</param>
/// <param name="Kelvin">Temperature of what lies open to the sky.</param>
/// <param name="Edge">Angle beyond which the ground stays what it was; half a turn or more if there is no such place.</param>
/// <param name="Other">From the middle of this world to that of the other while both can be seen, world axes, metres.</param>
/// <param name="OtherRadius">Its radius; 0 once it has gone under.</param>
/// <param name="Touch">0..1, how fiercely they still grind on each other.</param>
/// <param name="Heave">Metres by which the front lifts the ground.</param>
/// <param name="Dent">Metres by which the ground is still pressed down where they met; less than 0 while it swings back.</param>
/// <param name="DentAngle">How wide that is, radians.</param>
/// <param name="Glow">0..1, how much light the ground sends into the air above it.</param>
/// <param name="Flow">Clock of the currents in the melt.</param>
/// <param name="Turn">From the axes of the ground that is drawn to those the melt is painted in. The old ground and the new one lie differently, and the melt goes over from one to the other.</param>
public readonly record struct MoltenWorld(string Body, Vec3d Site, double Front, float Kelvin, double Edge, Vec3d Other, double OtherRadius, float Touch, double Heave, double Dent, double DentAngle, float Glow, float Flow, float Seed, QuatD Turn)
{
    /// <summary>Metres by which the ground behind the front lies higher than it did.</summary>
    public double Swell { get; init; }
    /// <summary>Metres by which everything is drawn lower: what the ground under somebody's feet has risen by, so that it stays under them.</summary>
    public double Level { get; init; }
    /// <summary>0..1, how much of its heights has melted away behind the front; the height to which it all sinks, and the most by which anything stands above or below that, m.</summary>
    public double Slump { get; init; }
    public double Middle { get; init; }
    public double Relief { get; init; }
    /// <summary>How wide the wave is that the front pushes along, radians.</summary>
    internal const double Wave = .10;
    /// <summary>From the site to a place on the ground that is drawn, radians.</summary>
    public double Angle(in Vec3d direction) => Math.Acos(Math.Clamp(Vec3d.Dot(Turn.Rotate(direction), Site), -1, 1));
    /// <summary>Metres by which the drawn ground lies higher than its own height, so far from the site. The same as in heave.glsl.</summary>
    /// <param name="angle">From the site, radians.</param>
    public double Raised(double angle)
    {
        double off = (Math.Min(Front, 9) - angle) / Wave, dent = angle / Math.Max(.01, DentAngle), up = Math.Clamp(off / 1.5, 0, 1);
        return Heave * Math.Exp(-off * off) * (1 - .6 * angle / Math.PI) - Dent * Math.Exp(-dent * dent) * (1 - .9 * dent * dent) + Swell * up * up * (3 - 2 * up);
    }
    /// <summary>The same for what melts away of its height.</summary>
    /// <param name="height">Of the ground there, m.</param>
    public double Sunk(double angle, double height) { double up = Math.Clamp((Math.Min(Front, 9) - angle) / Wave / 1.5, 0, 1); return -Slump * (height - Middle) * up * up * (3 - 2 * up); }
    /// <summary>Metres by which a calm sea is drawn above its own level at a place the fire has not reached.</summary>
    public double Lifted(in Vec3d direction) => Raised(Angle(direction)) - Level;
    /// <summary>
    /// Share of their height that the waves of a sea still have for an eye that high over it. They lie down in the last seconds before the fire comes
    /// in sight, so that it runs over a flat sea, which belongs to the ground. From then on there is no surface of water.
    /// </summary>
    /// <param name="direction">Where the eye is, unit vector in the axes of the ground that is drawn.</param>
    public double WavesLeft(in Vec3d direction, double altitude, double radius)
    {
        double seen = 1.3 * Math.Sqrt(2 * Math.Max(0, altitude) / radius) + .002, t = Math.Clamp((Angle(direction) - Burnt - seen - .004) / .008, 0, 1); return t * t * (3 - 2 * t);
    }
    /// <summary>Angle from the site to which there may be fire. In a basin its edge is ragged.</summary>
    private double Burnt => Edge > Math.PI ? Front : Math.Min(Front, Edge * 1.3);
    /// <summary>Whether nothing but melt is left within so many radians of a place. The front is ragged, too.</summary>
    public bool Covers(in Vec3d direction, double span) => Angle(direction) + span + .03 < (Edge > Math.PI ? Front : Math.Min(Front, Edge * .5));
    /// <summary>The most by which anything near there is drawn above or below its own height.</summary>
    internal double Moved(in Vec3d direction, double span)
    {
        double angle = Angle(direction), most = 0; bool wave = Math.Abs(Math.Min(Front, 9) - angle) < span + Wave;
        for (int i = -1; i <= 1; i++) most = Math.Max(most, Math.Abs(Raised(Math.Clamp(angle + i * span, 0, Math.PI)) - Level)); return (wave ? most + Heave : most) + (Slump > 0 ? Slump * Relief + Math.Abs(Level) : 0);
    }
}

/// <summary>Rock on its way out of the wound, a sheet for every moment at which some was thrown.</summary>
/// <param name="Body">The world it leaves and falls back to.</param>
/// <param name="ToSite">Unit vector from its middle to where the two met first, world axes.</param>
/// <param name="Onward">Unit vector along the ground there: the way the smaller one was going.</param>
/// <param name="Seconds">Since they met.</param>
/// <param name="Fastest">Speed of the fastest, in units of that of an orbit at the ground.</param>
/// <param name="Pace">Seconds in one unit of time: the root of radius³/µ.</param>
/// <param name="Ground">Brightness of the glowing ground below.</param>
/// <param name="Forming">Seconds over which the wound opens.</param>
public readonly record struct Curtain(string Body, Vec3d ToSite, Vec3d Onward, double Seconds, double Fastest, double Pace, float Kelvin, float Ground, double Forming, Vector3 Stuff, float Seed);
/// <param name="Time">Seconds after they met.</param>
/// <param name="Rim">Angle from the middle of the wound to its edge.</param>
/// <param name="Slide">Angle by which the wound had moved on.</param>
/// <param name="Share">How thick it is.</param>
public readonly record struct CurtainSheet(double Time, double Rim, double Slide, float Share);

// Two worlds that run into each other: ground that melts, and what flies up from between them.
public sealed partial class SceneRenderer
{
    /// <summary>Most sheets one curtain has.</summary>
    public const int MostSheets = 6;
    private readonly List<MoltenWorld> _melts = [];
    private readonly List<(Curtain Curtain, Vector4[] Sheets, int Count)> _curtains = [];
    private readonly Dictionary<string, (PlanetSurface Surface, PlanetInstance Planet, long Frame)> _awaited = new(StringComparer.Ordinal);
    private ShaderProgram? _planetMolten, _curtain, _sparks;

    /// <summary>Melts the ground of a submitted world, for this frame.</summary>
    public void DrawMolten(in MoltenWorld world) => _melts.Add(world);
    /// <summary>Adds what flies up where two worlds meet.</summary>
    public void DrawCurtain(in Curtain curtain, ReadOnlySpan<CurtainSheet> sheets)
    {
        var kept = new Vector4[MostSheets]; int count = Math.Min(MostSheets, sheets.Length); for (int i = 0; i < count; i++) { var s = sheets[i]; kept[i] = new((float)s.Time, (float)s.Rim, (float)s.Slide, s.Share); }
        if (count > 0) _curtains.Add((curtain, kept, count));
    }

    private void ClearCollisions() { _melts.Clear(); _curtains.Clear(); }
    private void CreateCollisions()
    {
        _planetMolten ??= _quality == RenderQuality.Low ? ShaderProgram.Graphics(_gl, "planet.vert", "planet.frag", "GROUND", "MOLTEN", "LOW") : ShaderProgram.Graphics(_gl, "planet.vert", "planet.frag", "GROUND", "MOLTEN");
        _curtain ??= ShaderProgram.Graphics(_gl, "curtain.vert", "curtain.frag"); _sparks ??= ShaderProgram.Graphics(_gl, "sparks.vert", "ejecta.frag");
    }
    private void DisposeCollisions() { _planetMolten?.Dispose(); _curtain?.Dispose(); _sparks?.Dispose(); _planetMolten = _curtain = _sparks = null; }

    private MoltenWorld? MeltOf(BodyFrame body)
    {
        if (body.Look.Kind == PlanetKind.GasGiant || !Has(LandscapeFeatures.GroundDetail)) return null;
        foreach (var m in _melts) if (m.Body == body.Instance.Name) { CreateCollisions(); return m; }
        return null;
    }
    /// <summary>Light a molten world throws on its neighbours, by the same measure as that of a full moon.</summary>
    /// <param name="size">Its radius over its distance.</param>
    private double FireOf(BodyFrame other, double size) { double fire = 0; foreach (var m in _melts) if (m.Body == other.Instance.Name && m.Glow > 0) fire = Moonlight(size, 1) * 3 * m.Glow * Math.Clamp(m.Front / 2, 0, 1); return fire; }

    /// <summary>Whether the ground below the eye is too hot for anything to lie on it.</summary>
    private bool IsAblaze(BodyFrame body)
    {
        if (MeltOf(body) is not { Kelvin: > 1000 } m) return false; return m.Angle(Below(body)) < Math.Min(m.Front, m.Edge);
    }
    /// <summary>The point of a body below the camera, unit vector in its axes.</summary>
    private Vec3d Below(BodyFrame body) => body.Instance.Orientation.Conjugate().Rotate((_view.Camera.WorldPosition - body.Instance.Position).Normalized());
    /// <summary>For whatever lies or stands on the ground of a world and moves with it.</summary>
    private void SetHeave(ShaderProgram p, BodyFrame body) { if (MeltOf(body) is { } m) SetMelt(p, m, Below(body)); else p.Set("uMeltSite", Vector4.Zero); }
    /// <param name="below">The point below the camera, unit vector in the axes of the ground that is drawn.</param>
    private static void SetMelt(ShaderProgram p, in MoltenWorld m, in Vec3d below)
    {
        double here = m.Angle(below); p.Set("uMeltNear", new Vector4((float)Math.Cos(here), (float)Math.Sin(here), (float)here, (float)(Math.Min(m.Front, 9) - here)));
        p.Set("uMeltSite", new Vector4(CameraRelative.ToRenderDirection(m.Site), (float)Math.Min(m.Front, 9))); p.Set("uMelt", new Vector4(m.Kelvin, (float)m.Edge, m.Seed, m.Flow));
        p.Set("uMeltOther", new Vector4(CameraRelative.ToRenderDirection(m.Other / 1000), (float)(m.OtherRadius / 1000))); p.Set("uHeave", new Vector4((float)m.Heave, (float)MoltenWorld.Wave, (float)m.Dent, (float)Math.Max(.01, m.DentAngle)));
        p.Set("uTouch", m.Touch); p.Set("uSwell", new Vector4((float)m.Swell, (float)m.Level, (float)m.Slump, (float)m.Middle)); p.Set("uMeltTurn", Matrix4x4.CreateFromQuaternion(CameraRelative.ToRenderRotation(m.Turn)));
    }
    /// <summary>Light that glowing ground sends into the air over it.</summary>
    private void DescribeMelt(in PlanetInstance planet, ref BodyBlock block)
    {
        foreach (var m in _melts)
        {
            if (m.Body != planet.Name || m.Glow <= 0) continue;
            block.Hot = new(new Vector3(1.0f, .30f, .07f) * m.Glow, (float)m.Edge); block.HotSite = new(CameraRelative.ToRenderDirection(planet.Orientation.Rotate(m.Turn.Conjugate().Rotate(m.Site))), (float)Math.Min(m.Front, 9));
            // What clouds there were are gone behind the front.
            if (block.Clouds.W != 0) { block.Blast = new(CameraRelative.ToRenderDirection(planet.Orientation.Rotate(m.Turn.Conjugate().Rotate(m.Site)) * (planet.Radius / 1000)), m.Front >= Math.PI ? 1e6f : (float)(2 * planet.Radius / 1000 * Math.Sin(m.Front / 2)) + 24); block.BlastLook = new(0, 1, 7 * m.Glow, Math.Min(block.Blast.W * 1.4f, 3000) + 260); }
        }
    }

    // ---- ground that is about to change ------------------------------------

    /// <summary>Gets the ground a world will have soon ready in the background, as seen from this frame's camera. Without that the
    /// world would be missing until its first tiles are done. Call every frame until it is drawn.</summary>
    public void Await(in PlanetInstance planet)
    {
        if (planet.Appearance.Atmosphere is not null) Prepare(planet.Appearance, planet.Radius); var shape = ShapeOf(planet); var surface = _awaited.TryGetValue(planet.Name, out var known) && known.Surface.Shape.Radius == planet.Radius ? known.Surface : null;
        if (surface is null) { if (known.Surface is not null) Forget(known.Surface); surface = new(shape); } surface.Reshape(shape); _awaited[planet.Name] = (surface, planet, _terrainFrame);
    }
    private bool IsAwaited(PlanetSurface surface) { foreach (var a in _awaited.Values) if (ReferenceEquals(a.Surface, surface)) return true; return false; }
    private IEnumerable<PlanetSurface> AllSurfaces() { foreach (var s in _surfaces.Values) yield return s; foreach (var a in _awaited.Values) yield return a.Surface; }
    private PlanetSurface? Awaited(in PlanetInstance planet)
    {
        if (!_awaited.Remove(planet.Name, out var ready)) return null; if (ready.Surface.Shape.Radius == planet.Radius && ready.Surface.Ready) return ready.Surface; Forget(ready.Surface); return null;
    }
    private void SelectAwaited(Span<Vector4> planes, float step)
    {
        if (_awaited.Count == 0) return;
        foreach (var (name, (surface, planet, frame)) in _awaited)
        {
            if (frame < _terrainFrame - 30) { Forget(surface); _awaited.Remove(name); continue; }
            FrustumPlanes(planet.Orientation, planes); surface.Update(planet.Orientation.Conjugate().Rotate(_view.Camera.WorldPosition - planet.Position), planes, 1 / _frame.Quality.W, Settings.CellPixels * _crowding * 1.5, step, _terrainFrame, _orders);
        }
    }

    // ---- the curtain -------------------------------------------------------

    private void RenderCurtains()
    {
        if (_curtains.Count == 0) return; CreateCollisions(); _timers.Begin("curtain"); var (round, along, sparks) = _quality switch { RenderQuality.Low => (72, 20, 700), RenderQuality.Medium => (144, 36, 2500), _ => (240, 56, 9000) };
        foreach (var (c, sheets, count) in _curtains)
        {
            if (BodyNamed(c.Body) is not { AsPoint: false } body) continue; BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); _gl.Disable(EnableCap.CullFace); BindBody(body); _groundNoise.Bind(2);
            foreach (var p in (ReadOnlySpan<ShaderProgram>)[_curtain!, _sparks!])
            {
                p.Set("uMiddle", new Vector4(CameraRelative.ToRenderDirection((body.Instance.Position - _view.Camera.WorldPosition) / 1000), (float)(body.Instance.Radius / 1000))); p.Set("uToSite", new Vector4(CameraRelative.ToRenderDirection(c.ToSite), (float)c.Seconds));
                p.Set("uOnward", new Vector4(CameraRelative.ToRenderDirection(c.Onward), c.Seed)); p.Set("uThrown", new Vector4((float)c.Fastest, (float)c.Pace, c.Kelvin, c.Ground)); p.Set("uBatch", sheets); p.Set("uStuff", c.Stuff); p.Set("uForming", (float)c.Forming);
            }
            _gl.BindVertexArray(_emptyVao); _curtain!.Set("uGrid", new Vector2(round, along)); _curtain.Use();
            // What was thrown first is farthest out, and seen from outside in front.
            for (int i = count - 1; i >= 0; i--) { NextPiece(); _gl.DrawArraysInstancedBaseInstance(PrimitiveType.Triangles, 0, (uint)(round * along * 6), 1, (uint)i); _drawCalls++; }
            _sparks!.Set("uBatches", count); _sparks.Use(); NextPiece(); _gl.DrawArrays(PrimitiveType.Points, 0, (uint)sparks); _drawCalls++;
        }
        _timers.End(); ResetState();
    }
}
