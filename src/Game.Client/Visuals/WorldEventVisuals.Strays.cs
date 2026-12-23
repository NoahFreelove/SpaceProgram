using System;
using System.Globalization;
using System.Numerics;
using Engine.Core;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

// The small thing going by: a lump that turns over slowly, and behind it, when it is made of ice, what the Sun blows off it.
internal sealed partial class WorldEventVisuals
{
    internal StrayBeside? Passing { get; set; }

    private void DrawStray(FlightSession session, StrayBeside passing, double now)
    {
        var stray = passing.Stray; Vec3d far = stray.At(now).Position, at = session.Vessel.Parent.AbsolutePosition(now) + far; double distance = (at - _eye).Length, radius = stray.Radius;
        _ = int.TryParse(stray.Id.AsSpan(stray.Id.LastIndexOf('/') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number); double seed = number * .6180339887 % 1, turn = 7000 + 26000 * (seed * 7 % 1);
        var color = Ink.Hex(stray.Kind.Color); Vector3 tint = new(Linear(color.X), Linear(color.Y), Linear(color.Z));
        services.Renderer.DrawRock(new(at, QuatD.FromAxisAngle(new Vec3d(.3 + seed, .9, seed * 3 % 1 - .5).Normalized(), now % turn / turn * 2 * Math.PI), radius, (float)seed, Elongation: (float)(.4 + .6 * (seed * 5 % 1)), Tint: tint * .34f));
        double near = Smooth((stray.Family.Pass - distance) / (.5 * stray.Family.Pass));
        // Before it is anything but a point it still catches the light, as satellites do in the evening.
        double glint = near * Math.Min(1.2, .5 * Math.Sqrt(radius / 1000) * Math.Pow(1e6 / Math.Max(1e4, distance), .5)) * Smooth((distance / radius - 60) / 200);
        if (glint > .01) services.Renderer.DrawSprite(new(at, (float)Math.Max(radius, distance * .0008), new Vector4(1, .96f, .9f, 1) * (float)glint, 2.6f), SpriteBlend.Additive);
        if (stray.Kind.Tail > 0) DrawTail(at, far, radius, stray.Kind.Tail, distance);
    }

    /// <summary>Straight away from the Sun, wider and fainter as it goes.</summary>
    private void DrawTail(in Vec3d at, in Vec3d fromSun, double radius, double length, double distance)
    {
        Vec3d away = fromSun.Normalized(); var blue = new Vector4(.55f, .72f, .95f, 1); double reach = radius * 1.1; const double step = 1.11;
        for (double d = radius * .4; d < length; d *= step)
        {
            double wide = reach + d * .15, thin = Math.Pow(1 + d / (radius * 3), -.85) * (1 - Smooth((d / length - .55) / .45)); Vec3d spot = at + away * (d + wide * .35);
            // Seen from inside a puff there is only its light all round, and nobody wants to look at that.
            double clear = Smooth(((spot - _eye).Length / wide - .6) / 1.4); float light = (float)(.2 * thin * clear); if (light < .0006f) continue;
            services.Renderer.DrawSprite(new(spot, (float)wide, blue * light), SpriteBlend.Additive);
        }
        // The side towards the Sun steams.
        services.Renderer.DrawSprite(new(at - away * (radius * .35), (float)(radius * 2.1), blue * (float)(.3 * Smooth(1 - distance / (radius * 4000)))), SpriteBlend.Additive);
    }
    private static float Linear(float srgb) => MathF.Pow(srgb, 2.2f);
}
