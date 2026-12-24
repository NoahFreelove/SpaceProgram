using System;
using System.Numerics;
using Engine.Core;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Frame a particle lives in, always relative to the parent body's centre.</summary>
internal enum ParticleSpace : byte
{
    /// <summary>Turns with the body and its air: smoke, dust, anything that settles.</summary>
    Air,
    /// <summary>Falls with the craft: vacuum puffs, sparks and debris in orbit.</summary>
    Orbit,
}

internal struct Particle
{
    internal Vec3d Position, Velocity;
    /// <summary>Air velocity the particle relaxes towards.</summary>
    internal Vec3d Wind;
    internal Vector4 Start, End;
    internal float Age, Life, StartSize, EndSize, Rotation, Drag, Lift, Turbulence, FadeIn;
    /// <summary>Seconds of motion drawn as a streak; 0 draws a round sprite.</summary>
    internal float Streak;
    /// <summary>Distance from the body's centre it may not fall below; 0 for none.</summary>
    internal double Floor;
    internal SpriteShape Shape; internal SpriteBlend Blend; internal ParticleSpace Space;
}

/// <summary>Fire that lights nearby smoke. Position is in world space.</summary>
internal readonly record struct SmokeGlow(Vec3d Position, Vector3 Color, float Reach);

/// <summary>Fixed-capacity particle simulation. Never allocates after construction; when full the oldest slot is reused.</summary>
internal sealed class ParticlePool(int capacity)
{
    private readonly Particle[] _items = new Particle[capacity];
    private uint _random = 0x9E3779B9; private int _victim;
    internal int Count { get; private set; }
    internal int Capacity => _items.Length;
    internal ReadOnlySpan<Particle> Items => _items.AsSpan(0, Count);
    internal void Clear() => Count = 0;

    internal float Next() { _random ^= _random << 13; _random ^= _random >> 17; _random ^= _random << 5; return (_random & 0xFFFFFF) / 16777216f; }
    internal float Range(float a, float b) => a + (b - a) * Next();
    /// <summary>Uniform direction on the unit sphere.</summary>
    internal Vec3d Direction() { double y = Next() * 2 - 1, a = Next() * Math.PI * 2, r = Math.Sqrt(Math.Max(0, 1 - y * y)); return new(r * Math.Cos(a), y, r * Math.Sin(a)); }

    internal void Add(in Particle particle)
    {
        if (!(particle.Life > 0) || !double.IsFinite(particle.Position.LengthSquared) || !double.IsFinite(particle.Velocity.LengthSquared)) return;
        if (Count < _items.Length) _items[Count++] = particle;
        else { _items[_victim] = particle; _victim = (_victim + 1) % _items.Length; }
    }

    /// <param name="gravityParameter">μ of the body, so orbiting particles fall with the craft that shed them.</param>
    internal void Step(double dt, double gravityParameter)
    {
        float step = (float)dt;
        for (int i = 0; i < Count;)
        {
            ref var p = ref _items[i]; p.Age += step;
            if (p.Age >= p.Life) { _items[i] = _items[--Count]; continue; }
            double radius = p.Position.Length; Vec3d up = radius > 0 ? p.Position / radius : Vec3d.UnitY;
            if (p.Drag > 0) p.Velocity = p.Wind + (p.Velocity - p.Wind) * Math.Exp(-p.Drag * dt);
            if (p.Turbulence > 0) p.Velocity += Direction() * (p.Turbulence * Math.Sqrt(dt));
            double fall = p.Space == ParticleSpace.Orbit ? -gravityParameter / Math.Max(1, radius * radius) : 0;
            p.Velocity += up * ((fall + p.Lift) * dt); p.Position += p.Velocity * dt;
            if (p.Floor > 0 && (radius = p.Position.Length) < p.Floor)
            {
                p.Position *= p.Floor / radius; double sink = Vec3d.Dot(p.Velocity, up);
                if (sink < 0) p.Velocity -= up * (sink * (p.Streak > 0 ? 1.45 : 1)); // sparks bounce, smoke spreads
            }
            i++;
        }
    }

    /// <summary>Where a particle is <paramref name="lead"/> seconds after the last tick, given the middle of the body and its axes at that moment.</summary>
    internal static Vec3d PlaceOf(in Particle p, in Vec3d body, in Vec3d x, in Vec3d y, in Vec3d z, double lead)
    { Vec3d at = p.Position + p.Velocity * lead; return body + (p.Space == ParticleSpace.Air ? x * at.X + y * at.Y + z * at.Z : at); }

    /// <param name="driftAir">Velocity of the viewer in the turning frame, and <paramref name="driftOrbit"/> in the
    /// inertial one: streaks show motion as the camera riding with the craft sees it.</param>
    internal void Draw(SceneRenderer renderer, in Vec3d body, in QuatD orientation, double lead, Vector3 sunlight, in Vec3d driftAir, in Vec3d driftOrbit, ReadOnlySpan<SmokeGlow> glows = default)
    {
        Vec3d x = orientation.Rotate(Vec3d.UnitX), y = orientation.Rotate(Vec3d.UnitY), z = orientation.Rotate(Vec3d.UnitZ);
        for (int i = 0; i < Count; i++)
        {
            ref readonly var p = ref _items[i]; float t = p.Age / p.Life, settle = 1 - (1 - t) * (1 - t);
            Vector4 color = Vector4.Lerp(p.Start, p.End, settle);
            color.W *= Math.Min(1, t / Math.Max(p.FadeIn, .001f)) * (1 - t) * (1 + t);
            bool air = p.Space == ParticleSpace.Air; Vec3d world = PlaceOf(p, body, x, y, z, lead); float size = p.StartSize + (p.EndSize - p.StartSize) * (p.Shape == SpriteShape.Smoke ? MathF.Sqrt(t) : settle); // clouds swell fast, then slowly
            if (p.Blend == SpriteBlend.Alpha)
            {
                float fire = Math.Clamp(Math.Max(color.X, color.Y) - .95f, 0, 1); // burning smoke ignores the sun
                Vector3 light = sunlight;
                foreach (ref readonly var glow in glows) { float d = (float)(world - glow.Position).LengthSquared / (glow.Reach * glow.Reach); if (d < 9) light += glow.Color * ((1 - d / 9) / (1 + d * 6)); }
                // Smoke lit by the exhaust turns warm without passing for flame.
                light = Vector3.Min(light, new(3.1f, 2.5f, 2.1f));
                light = Vector3.Lerp(light, Vector3.One, fire); color = new(color.X * light.X, color.Y * light.Y, color.Z * light.Z, color.W);
            }
            if (p.Streak > 0)
            {
                Vec3d trail = (p.Velocity - (air ? driftAir : driftOrbit)) * -p.Streak; double longest = p.StartSize * 55; if (trail.LengthSquared > longest * longest) trail = trail.Normalized() * longest; if (air) trail = x * trail.X + y * trail.Y + z * trail.Z;
                renderer.DrawStreak(world, world + trail, size, color);
            }
            else if (p.Shape == SpriteShape.Spray)
            { Vec3d flies = p.Velocity * .035; double most = size * 2.5; if (flies.LengthSquared > most * most) flies = flies.Normalized() * most; if (air) flies = x * flies.X + y * flies.Y + z * flies.Z; renderer.DrawSprite(new Sprite(world, size, color, 0, p.Rotation, p.Shape) { Stretch = flies }, p.Blend); }
            else renderer.DrawSprite(new Sprite(world, size, color, 0, p.Rotation, p.Shape), p.Blend);
        }
    }
}
