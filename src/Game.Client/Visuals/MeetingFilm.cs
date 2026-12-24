using System;
using Engine.Core;
using Engine.Sim;
using Game.Core.World;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>What is seen of two worlds that run into each other, for every second after they touch. SI units.</summary>
/// <remarks>The simulation puts everything in its last place at once. The eye has to see the smaller world go under, the fire run
/// round the larger one, and the rubble leave. All of that is a function of the record of the collision and the time since.</remarks>
internal sealed class MeetingFilm
{
    internal WorldCollision Collision { get; }
    /// <summary>From the middle of the larger world to that of the smaller when they touched, and along the ground the way the smaller one went. Axes of the root.</summary>
    internal Vec3d Normal { get; }
    internal Vec3d Onward { get; }
    /// <summary>Seconds until the smaller world has gone under.</summary>
    internal double Sinking { get; }
    /// <summary>Seconds until the old ground is no longer seen anywhere: the new one can be drawn from then on.</summary>
    internal double Renewed { get; }
    internal CurtainSheet[] Sheets { get; }
    internal double Fastest { get; }
    internal double Pace { get; }
    internal float Seed { get; }
    private readonly double _down, _over, _sum, _form;

    internal double Radius => Collision.OldRadius;
    internal double FarRadius => Collision.OldFarRadius;
    /// <summary>The larger world stays what it is but for a hole.</summary>
    internal bool Basin => !Collision.NewGround;
    /// <summary>Whether the smaller one goes under. If they only graze, both are still there to be seen.</summary>
    internal bool Sinks => Collision.SmallerIsGone;

    /// <param name="mu">Of the larger world, m³/s².</param>
    internal MeetingFilm(WorldCollision c, double mu)
    {
        Collision = c; Normal = Vector(c.Normal).Normalized(); Vec3d motion = Vector(c.Motion); _down = Math.Max(motion.Length * .15, -Vec3d.Dot(motion, Normal)); Vec3d along = motion - Normal * Vec3d.Dot(motion, Normal); _over = along.Length; _sum = c.OldRadius + c.OldFarRadius;
        Onward = _over > 1 ? along / _over : Vec3d.Cross(Normal, Math.Abs(Normal.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(); Seed = (float)(Math.Abs(c.Tick * .6180339887) % 1);
        Sinking = Math.Clamp(Under * c.OldFarRadius / Math.Max(1, _down), 12, 1500); double gravity = mu / (c.OldRadius * c.OldRadius), orbit = Math.Sqrt(mu / c.OldRadius);
        _form = Basin ? Math.Sqrt(Math.Max(1, c.CraterRadius) / gravity) * .9 : Sinking; Renewed = Basin ? _form * 1.1 : Math.Max(Math.PI * c.OldRadius / MoltenGround.Front, Sinking) + 12;
        Pace = Math.Sqrt(c.OldRadius * c.OldRadius * c.OldRadius / mu); Fastest = Basin ? Math.Clamp(.62 * motion.Length / orbit, .3, 1.3) : motion.Length / orbit is var hard && hard > 3 ? Math.Min(2.4, .55 * hard) : Math.Clamp(hard, 1.22, 1.36);
        Sheets = new CurtainSheet[SceneRenderer.MostSheets]; for (int i = 0; i < Sheets.Length; i++) { double t = _form * Throws[i]; Sheets[i] = new(t, Math.Max(.35 * Math.Min(1, c.OldFarRadius / c.OldRadius), Rim(t)), Slide(t), Shares[i]); }
    }
    private const double Under = 2.1;
    private static readonly double[] Throws = [0, .07, .18, .33, .52, .76];
    private static readonly float[] Shares = [.95f, 1, .95f, .85f, .7f, .5f];
    internal static Vec3d Vector(double[] v) => new(v[0], v[1], v[2]);

    /// <summary>If neither is left: seconds until both have gone to pieces, and how fast the fastest of those fly, m/s.</summary>
    internal double Through => Math.Clamp(1.5 * _sum / _down, 4, 400);
    internal double Fling => .4 * Math.Sqrt(_down * _down + _over * _over);
    /// <summary>From the middle of the larger to that of the smaller one while they go into each other: as fast as they came at first, and slower and slower.</summary>
    internal Vec3d Passing(double age) { double u = Math.Clamp(age / Through, 0, 1), g = u * (2 - u); return Normal * (_sum - .5 * _down * Through * g) + Onward * (.5 * _over * Through * g); }

    /// <summary>How far the wound has moved on along the ground, radians.</summary>
    internal double Slide(double age) { double slows = .7 * Sinking; return _over / _sum * slows * (1 - Math.Exp(-Math.Min(age, Sinking * 3) / slows)); }
    internal Vec3d Over(double age) { double a = Slide(age); return Normal * Math.Cos(a) + Onward * Math.Sin(a); }

    /// <summary>Where the smaller world is, from the middle of the larger one; and by how much it is squashed, as a share of its height.</summary>
    internal (Vec3d Middle, double Squash) Smaller(double age) { double u = Math.Clamp(age / Sinking, 0, 1); return (Over(age) * (_sum - Under * FarRadius * u), .36 * Smooth(u * 1.1)); }

    /// <summary>Angle from the middle of the wound to its edge.</summary>
    internal double Rim(double age)
    {
        if (Basin) return Collision.CraterRadius / Radius * Math.Pow(Math.Clamp(age / _form, 0, 1), .45);
        // The line along which two spheres cut each other, until the wound is as wide as what made it.
        double r = _sum - Under * FarRadius * Math.Clamp(age / Sinking, 0, 1), c = (r * r + Radius * Radius - FarRadius * FarRadius) / (2 * r * Radius), widest = Math.Asin(Math.Min(1, FarRadius / Radius)) * 1.12;
        return r * r < Radius * Radius - FarRadius * FarRadius ? widest : Math.Min(widest, 1.12 * Math.Acos(Math.Clamp(c, -1, 1)));
    }

    /// <summary>The ground of the larger world.</summary>
    /// <param name="turn">From the axes of the ground that is drawn to those of the ground there is now.</param>
    internal MoltenWorld Larger(double age, in QuatD turn)
    {
        float kelvin = (float)MoltenGround.Temperature(age); var (at, squash) = Smaller(age); bool there = Sinks && age < Sinking; double after = age - .8 * Sinking, swing = Basin ? 0 : .045 * Radius * Smooth(age / Sinking * 1.4) * (after < 0 ? 1 : Math.Exp(-after / (.9 * Sinking)) * Math.Cos(after / (.42 * Sinking)));
        double front = Basin ? Rim(age) * 1.5 + 1e-3 : age * MoltenGround.Front / Radius + 1e-3;
        return new(Collision.Larger, Vector(Collision.Site), front, kelvin, Basin ? Collision.CraterRadius / Radius * .86 : 4, at, there ? FarRadius * (1 - .3 * squash) : 0, Touch(age), Basin ? 0 : .009 * Radius * Smooth(age / 8), swing, Math.Asin(Math.Min(1, FarRadius / Radius)) * 1.5, Basin ? 0 : Glow(kelvin), Flow(age), Seed, turn);
    }
    /// <summary>That of the smaller one while it goes under.</summary>
    /// <param name="site">Where it was struck, fixed to its old ground.</param>
    internal MoltenWorld Lesser(double age, in Vec3d site)
    {
        var (at, _) = Smaller(age); return new(Collision.Smaller, site, age * MoltenGround.Front / FarRadius + 1e-3, (float)MoltenGround.Temperature(age), 4, -at, Radius, Touch(age), .012 * FarRadius * Smooth(age / 8), 0, .1, 1, Flow(age), Seed * .71f + .1f, QuatD.Identity);
    }
    /// <summary>One of two that only scrape along each other and go on.</summary>
    /// <param name="other">From the middle of this one to that of the other.</param>
    internal MoltenWorld Grazed(double age, bool larger, in Vec3d other, in QuatD turn)
    {
        double radius = larger ? Radius : FarRadius, far = larger ? FarRadius : Radius, gap = other.Length - radius - far; bool close = gap < .35 * Math.Min(radius, far);
        return new(larger ? Collision.Larger : Collision.Smaller, Vector(larger ? Collision.Site : Collision.FarSite), age * MoltenGround.Front / radius + 1e-3, (float)MoltenGround.Temperature(age), 4, other, close ? far : 0, close ? (float)(Smooth(age / 1.5) * Math.Exp(-Math.Max(0, gap) / (.08 * Math.Min(radius, far)))) : 0,
            .013 * radius * Smooth(age / 8), 0, .1, Glow(MoltenGround.Temperature(age)), Flow(age), larger ? Seed : Seed * .71f + .1f, turn);
    }
    private float Touch(double age) => (float)(Smooth(age / 1.5) * (1 - .92 * Smooth((age / Sinking - .35) / .5)));
    /// <summary>Clock of the currents: they slow down as the melt thickens.</summary>
    internal static float Flow(double age) => (float)(Math.Log(1 + age / 900) * .55);
    /// <summary>Light the ground throws into the air, for its temperature.</summary>
    internal static float Glow(double kelvin) => (float)Math.Pow(Smooth((kelvin - 760) / 1540), 1.6);

    /// <param name="look">Of the world the rock comes from. What comes from below is darker than what has lain in the sun.</param>
    internal Curtain Curtain(double age, PlanetAppearance look) => new(Collision.Larger, Normal, Onward, age, Fastest, Pace, Basin ? 2500 : 3000, Basin ? .3f : 1, _form, Stuff(look), Seed);
    private static System.Numerics.Vector3 Stuff(PlanetAppearance look) { var c = (Of(look.LowColor) + Of(look.MidColor)) / 2; c = System.Numerics.Vector3.Lerp(new(.20f, .165f, .14f), c, .6f); return c * Math.Min(1, .15f / Math.Max(.01f, .21f * c.X + .72f * c.Y + .07f * c.Z)); static System.Numerics.Vector3 Of(float[] v) => new(v[0], v[1], v[2]); }
    /// <summary>When the bottom of a basin has lost its glow, s.</summary>
    internal double Healed => MoltenGround.Until(480);
    /// <summary>When the last of what was thrown has come down or gone out of sight.</summary>
    internal double Settled => _form + Pace * (Fastest is > 1.2 and < 1.5 ? 26 : 7);
    internal static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
}
