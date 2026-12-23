using System;
using System.Numerics;
using Game.Core.Flight;

namespace Game.Client.Ui;

internal enum Icon { Hold, Prograde, Retrograde, Normal, AntiNormal, RadialOut, RadialIn, Maneuver, Target, AntiTarget, Gear, Light, Rcs, Brake, Play, Pause, Close, Check, ArrowUp, ArrowDown, Warning, Dock, Guide, Pin, Clock, Orbit, Stack, List, Gauge }

/// <summary>Line icons drawn at any size. The direction marks are the same shapes everywhere:
/// on the navball, beside it and on the map.</summary>
internal static class Icons
{
    internal static Vector4 ColorOf(Icon icon) => icon switch
    {
        Icon.Prograde or Icon.Retrograde => Theme.Prograde, Icon.Normal or Icon.AntiNormal => Theme.Normal, Icon.RadialIn or Icon.RadialOut => Theme.Radial,
        Icon.Target or Icon.AntiTarget or Icon.Dock => Theme.Target, Icon.Maneuver => Theme.Plan, Icon.Guide => Theme.Guide, _ => Theme.Text,
    };
    internal static Icon Of(SasMode mode) => mode switch
    {
        SasMode.Prograde => Icon.Prograde, SasMode.Retrograde => Icon.Retrograde, SasMode.Normal => Icon.Normal, SasMode.AntiNormal => Icon.AntiNormal,
        SasMode.RadialOut => Icon.RadialOut, SasMode.RadialIn => Icon.RadialIn, SasMode.Maneuver => Icon.Maneuver, SasMode.Target => Icon.Target, SasMode.AntiTarget => Icon.AntiTarget, SasMode.Dock => Icon.Dock, _ => Icon.Hold,
    };

    /// <param name="r">Half of the icon's overall size.</param>
    internal static void Draw(Canvas canvas, Icon icon, Vector2 center, float r, uint color, float weight = 1.5f)
    {
        Vector2 At(float degrees, float radius) { float a = degrees * MathF.PI / 180; return center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius; }
        void Spoke(float degrees, float from, float to) => canvas.Line(At(degrees, from), At(degrees, to), color, weight);
        float ring = r * .55f;
        switch (icon)
        {
            case Icon.Prograde:
                canvas.Ring(center, ring, color, weight); canvas.Disc(center, weight * .95f, color); Spoke(-90, ring, r); Spoke(0, ring, r); Spoke(180, ring, r); break;
            case Icon.Retrograde:
                canvas.Ring(center, ring, color, weight); Spoke(-90, ring, r); Spoke(30, ring, r); Spoke(150, ring, r);
                Spoke(45, -ring, ring); Spoke(135, -ring, ring); break;
            case Icon.Normal:
                canvas.TriangleOutline(At(-90, r), At(30, r), At(150, r), color, weight); canvas.Disc(center, weight * .95f, color); break;
            case Icon.AntiNormal:
                canvas.TriangleOutline(At(90, r * .85f), At(210, r * .85f), At(330, r * .85f), color, weight); canvas.Disc(center, weight * .95f, color);
                Spoke(-90, r * .43f, r); Spoke(30, r * .43f, r); Spoke(150, r * .43f, r); break;
            case Icon.RadialOut:
                canvas.Ring(center, ring, color, weight); canvas.Disc(center, weight * .95f, color); foreach (float a in Diagonals) Spoke(a, ring, r); break;
            case Icon.RadialIn:
                canvas.Ring(center, r * .85f, color, weight); foreach (float a in Diagonals) Spoke(a, r * .3f, r * .85f); break;
            case Icon.Maneuver:
                canvas.DiamondOutline(center, r * .62f, color, weight); canvas.Disc(center, weight * .95f, color); foreach (float a in Axes) Spoke(a, r * .62f, r); break;
            case Icon.Target:
                for (int i = 0; i < 4; i++) canvas.Arc(center, r * .8f, (i * 90 + 18) * MathF.PI / 180, (i * 90 + 72) * MathF.PI / 180, color, weight);
                canvas.Disc(center, weight * 1.3f, color); break;
            case Icon.AntiTarget:
                Spoke(-90, r * .25f, r); Spoke(30, r * .25f, r); Spoke(150, r * .25f, r); canvas.Disc(center, weight * .95f, color); break;
            case Icon.Hold:
                canvas.Line(center - new Vector2(r * .95f, 0), center - new Vector2(r * .35f, 0), color, weight); canvas.Line(center + new Vector2(r * .35f, 0), center + new Vector2(r * .95f, 0), color, weight);
                canvas.Path([center + new Vector2(-r * .35f, 0), center + new Vector2(0, r * .42f), center + new Vector2(r * .35f, 0)], color, weight); canvas.Disc(center - new Vector2(0, r * .3f), weight * .95f, color); break;
            case Icon.Dock:
                canvas.Ring(center, r * .48f, color, weight); foreach (float a in Axes) Spoke(a, r * .48f, r); break;
            case Icon.Guide:
                // A gate to fly the nose into: four corners, open in the middle.
                foreach (var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                {
                    var corner = center + new Vector2(x, y) * r; canvas.Path([corner - new Vector2(x * r * .55f, 0), corner, corner - new Vector2(0, y * r * .55f)], color, weight);
                }
                break;
            case Icon.Gear:
                canvas.Line(center + new Vector2(0, -r * .9f), center + new Vector2(0, r * .1f), color, weight); canvas.Ring(center + new Vector2(0, r * .5f), r * .4f, color, weight); canvas.Line(center + new Vector2(-r * .55f, -r * .9f), center + new Vector2(r * .55f, -r * .9f), color, weight); break;
            case Icon.Light:
                canvas.Ring(center, r * .4f, color, weight); for (int i = 0; i < 8; i++) Spoke(i * 45, r * .62f, r * .95f); break;
            case Icon.Rcs:
                foreach (float a in Axes) { canvas.TriangleOutline(At(a, r * .95f), At(a - 24, r * .5f), At(a + 24, r * .5f), color, weight); } break;
            case Icon.Brake:
                canvas.Ring(center, r * .55f, color, weight); canvas.Arc(center, r * .95f, -.7f, .7f, color, weight); canvas.Arc(center, r * .95f, MathF.PI - .7f, MathF.PI + .7f, color, weight); break;
            case Icon.Play: canvas.Triangle(center + new Vector2(-r * .5f, -r * .7f), center + new Vector2(r * .75f, 0), center + new Vector2(-r * .5f, r * .7f), color); break;
            case Icon.Pause: canvas.Fill(center + new Vector2(-r * .6f, -r * .7f), center + new Vector2(-r * .15f, r * .7f), color); canvas.Fill(center + new Vector2(r * .15f, -r * .7f), center + new Vector2(r * .6f, r * .7f), color); break;
            case Icon.Pin:
                canvas.Line(center + new Vector2(0, r * .15f), center + new Vector2(0, r), color, weight);
                canvas.Path([center + new Vector2(-r * .6f, r * .15f), center + new Vector2(r * .6f, r * .15f), center + new Vector2(r * .3f, -r * .25f), center + new Vector2(r * .3f, -r * .85f), center + new Vector2(-r * .3f, -r * .85f), center + new Vector2(-r * .3f, -r * .25f)], color, weight, true); break;
            case Icon.Clock: canvas.Ring(center, r * .9f, color, weight); canvas.Path([center + new Vector2(0, -r * .5f), center, center + new Vector2(r * .38f, r * .2f)], color, weight); break;
            case Icon.Orbit: canvas.Ring(center, r * .32f, color, weight); canvas.Arc(center, r * .95f, -2.6f, 2.1f, color, weight); canvas.Disc(At(148, r * .95f), weight * 1.25f, color); break;
            case Icon.Stack: for (int i = -1; i <= 1; i++) canvas.Outline(center + new Vector2(-r * .62f, i * r * .62f - r * .22f), center + new Vector2(r * .62f, i * r * .62f + r * .22f), color, 1, weight); break;
            case Icon.List: for (int i = -1; i <= 1; i++) { canvas.Disc(center + new Vector2(-r * .75f, i * r * .55f), weight * .8f, color); canvas.Line(center + new Vector2(-r * .3f, i * r * .55f), center + new Vector2(r * .85f, i * r * .55f), color, weight); } break;
            case Icon.Gauge: canvas.Arc(center + new Vector2(0, r * .25f), r * .9f, MathF.PI, MathF.Tau, color, weight); canvas.Line(center + new Vector2(0, r * .25f), center + new Vector2(r * .4f, -r * .35f), color, weight); break;
            case Icon.Close: Spoke(45, -r * .75f, r * .75f); Spoke(135, -r * .75f, r * .75f); break;
            case Icon.Check: canvas.Path([center + new Vector2(-r * .7f, 0), center + new Vector2(-r * .15f, r * .55f), center + new Vector2(r * .75f, -r * .55f)], color, weight); break;
            case Icon.ArrowUp: canvas.Path([center + new Vector2(-r * .6f, r * .3f), center + new Vector2(0, -r * .35f), center + new Vector2(r * .6f, r * .3f)], color, weight); break;
            case Icon.ArrowDown: canvas.Path([center + new Vector2(-r * .6f, -r * .3f), center + new Vector2(0, r * .35f), center + new Vector2(r * .6f, -r * .3f)], color, weight); break;
            case Icon.Warning:
                canvas.TriangleOutline(At(-90, r), At(30, r), At(150, r), color, weight); canvas.Line(center - new Vector2(0, r * .4f), center + new Vector2(0, r * .08f), color, weight); canvas.Disc(center + new Vector2(0, r * .3f), weight * .7f, color); break;
        }
    }
    private static readonly float[] Diagonals = [45, 135, 225, 315], Axes = [0, 90, 180, 270];
}
