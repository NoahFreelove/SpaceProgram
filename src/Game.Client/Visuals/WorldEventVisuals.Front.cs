using System;
using System.Numerics;
using Engine.Core;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

// The blast as it crosses the ground around an observer: a wall of dust that comes at the speed of sound, minutes after the light.
internal sealed partial class WorldEventVisuals
{
    private const double FrontSeen = 9, FrontLife = 50, WallHalf = 1900;

    /// <summary>0..1: how much dust the front still raises at an overpressure in pascals. Loose soil begins to move at about 1 kPa.</summary>
    internal static double DustRaised(double overpressure) => Smooth(Math.Log10(Math.Max(1, overpressure / 900)) / 1.1);

    /// <summary>How far a puff has been carried, and how thick it still is, some seconds after the front went over it.</summary>
    internal static (double Carried, double Radius, double Alpha) Puff(double since)
    {
        if (since <= 0) return (0, 0, 0); double thick = Smooth(since / .22) * Math.Exp(-since / 10) * Smooth((FrontLife - since) / 12);
        return (170 * (1 - Math.Exp(-since / 3.2)), 9 + 21 * Math.Sqrt(since), thick);
    }

    private void DrawFront(FlightSession session, Strike s, double now)
    {
        if (s.Body.Atmosphere is not { } air || now < s.Landing) return; double age = now - s.Landing;
        Vec3d centre = s.Body.AbsolutePosition(now), local = _eye - centre, up = local.Normalized();
        Vec3d fixedUp = (s.Body.Rotation?.ToBodyFixed(up, now) ?? up).Normalized(); double floor = s.Body.SurfaceRadiusAt(fixedUp);
        if (local.Length - floor > 2500) return;
        Vec3d here = centre + up * floor, from = s.Ground(now) - here; double distance = from.Length; if (distance < 4000) return;
        double since = age - EventPhysics.ShockArrival(s.Energy, air.SeaLevelDensity, distance);
        float strength = (float)DustRaised(EventPhysics.Overpressure(s.Energy, distance)); if (strength <= 0 || since < -FrontSeen || since > FrontLife) return;
        Vec3d outward = (up * Vec3d.Dot(from, up) - from).Normalized(), across = Vec3d.Cross(up, outward); int seed = (int)(s.Seed * 1000);
        // Dust shows what falls on it: the sun, or whatever lamps and embers there are at night.
        var light = EffectLight.Sun(session, s.Body, local, now) * EffectLight.Daylight(session, s.Body, local, now) * .55f + new Vector3(.062f, .054f, .047f);
        var soil = new Vector3(.74f, .62f, .47f) * light;
        int many = services.Renderer.Quality switch { RenderQuality.Low => 110, RenderQuality.Medium => 210, _ => 330 };
        double Any(int i, int what) => Hash(seed + i * 5 + what);
        void Dust(double x, double y, double radius, double lift, float shade, double alpha, double spin)
        {
            Vec3d at = here + outward * x + across * y + up * (radius * lift - (x * x + y * y) / (2 * floor));   // the ground curves away
            services.Renderer.DrawSprite(new(at, (float)radius, new Vector4(soil * shade, (float)alpha * strength), 0, (float)spin, SpriteShape.Smoke));
        }
        for (int i = 0; i < many; i++)
        {
            double x = -420 + 900 * Any(i, 0), y = (Any(i, 1) - .5) * 900, over = since - x / EventPhysics.SoundSpeed;
            var (carried, radius, alpha) = Puff(over); if (alpha < .01) continue;
            Dust(x + carried, y, radius * (.7 + .6 * Any(i, 2)), .42, (float)(.8 + .35 * Any(i, 3)), alpha * .55, Any(i, 4) * 6.28 + over * .05);
        }
        // The front itself, still coming or just gone over.
        double lead = since * EventPhysics.SoundSpeed, there = Smooth((since + FrontSeen) / 2) * Smooth((3 - since) / 2.5); int wall = many / 3;
        if (there < .01) return;
        for (int i = 0; i < wall; i++)
        {
            int n = i + 5000; double y = (i + Any(n, 0)) / wall * 2 * WallHalf - WallHalf, big = 34 + 46 * Any(n, 1), x = lead - big * .7 - 40 * Any(n, 2);
            Dust(x, y, big, .35, (float)(.85 + .3 * Any(n, 3)), there * .6, Any(n, 4) * 6.28 + since * .4);
        }
    }
}
