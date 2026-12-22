using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Campaigns;

namespace Game.Client.Ui;

internal enum Expression { Calm, Pleased, Worried }

/// <summary>Drawn likenesses of the cast, and of anybody else who works here: flat shapes, few colours, one light from the left.</summary>
/// <remarks>Everything is vectors on a sheet of 100 units, so the same face serves a radio panel and half a screen.
/// Files: this one holds the anatomy, Portrait.Cast the written characters, Portrait.Crew the faces made up for recruits.</remarks>
internal static partial class Portrait
{
    /// <param name="Seconds">Clock for blinking.</param>
    /// <param name="Talk">0 silent to 1 mouth wide open.</param>
    internal readonly record struct Pose(Expression Expression = Expression.Calm, double Seconds = 0, float Talk = 0);

    private static readonly Vector4 White = new(.97f, .95f, .91f, 1), Line = new(.13f, .11f, .13f, 1);

    /// <summary>What a head is made of. Lengths on the 100-unit sheet.</summary>
    private sealed record Face(string Skin)
    {
        internal float Width = 19, Top = 20, Chin = 71, Jaw = .74f, Eyes = 47, Apart = 8.2f, Brow = 39.5f, BrowWidth = 1.7f, BrowTilt,
            Mouth = 62.5f, MouthWidth = 6.5f, Nose = 5, Lid = .25f, Gaze, Raise;
        internal string Hair = "#3A2C27", BrowColor = "", Lips = ""; internal bool Ears = true, Bags, Lashes;
        internal Vector4 Tone => Ink.Hex(Skin);
        internal Vector4 Shade => Ink.Dark(Ink.Hex(Skin), .17f) * new Vector4(1, .96f, .97f, 1);
    }

    /// <summary>Anyone by character id; people without a drawing of their own get one made up from their name.</summary>
    internal static void Draw(Canvas canvas, Vector2 min, float size, string id, in Pose pose = default, float opacity = 1, CrewRole? role = null,
        bool faded = false)
    {
        var ink = new Ink(canvas, min, size, opacity, faded ? Old : null); canvas.Clip(min, min + new Vector2(size)); id = id.ToLowerInvariant();
        if (Cast.TryGetValue(id, out var draw)) draw(ink, pose); else Recruit(ink, pose, id, role);
        canvas.EndClip();
    }
    internal static bool Known(string id) => Cast.ContainsKey(id.ToLowerInvariant());

    /// <summary>A print that has hung in a corridor for some years.</summary>
    private static Vector4 Old(Vector4 c)
    {
        float grey = c.X * .3f + c.Y * .59f + c.Z * .11f;
        return Vector4.Lerp(new(c.X, c.Y, c.Z, c.W), new(grey * 1.0f + .035f, grey * .97f + .025f, grey * .9f + .01f, c.W), .86f);
    }

    // ---- anatomy --------------------------------------------------------

    private static void Backdrop(Ink ink, string color, string motif)
    {
        ink.Box(Ink.Hex(color), 0, 0, 100, 100); var c = Ink.Hex(motif); ink.Oval(c, 50, 47, 39, 39);
    }

    private static void Shoulders(Ink ink, string color, float slope = 78, float width = 44)
    {
        var c = Ink.Hex(color);
        ink.Shape(c, [50 - width, 118, 50 - width + 1, 98, 50 - width + 8, slope + 9, 38, slope, 50, slope - 2, 62, slope, 50 + width - 8,
            slope + 9, 50 + width - 1, 98, 50 + width, 118, 50, 124]);
        ink.Shape(Ink.Dark(c, .16f), [56, 118, 57, 96, 58, slope + 1, 62, slope, 50 + width - 8, slope + 9, 50 + width - 1, 98, 50 + width, 118]);
    }

    private static void Neck(Ink ink, Face f, float width = 8.5f, float to = 84)
    {
        ink.Cut(f.Shade, [50 - width, f.Chin - 12, 50 + width, f.Chin - 12, 50 + width + 1.5f, to, 50, to + 4, 50 - width - 1.5f, to]);
        ink.Cut(Ink.Dark(f.Shade, .14f),
            [50 - width, f.Chin - 4, 50 + width, f.Chin - 7, 50 + width, f.Chin + 3, 50 + 2, f.Chin + 5.5f, 50 - width, f.Chin + 1]);
    }

    private static void Head(Ink ink, Face f)
    {
        float w = f.Width, t = f.Top, c = f.Chin, j = w * f.Jaw;
        if (f.Ears) { ink.Oval(f.Tone, 50 - w - .3f, f.Eyes + 3, 3.4f, 5.2f, -8); ink.Oval(f.Shade, 50 + w + .3f, f.Eyes + 3, 3.4f, 5.2f, 8); }
        ink.Shape(f.Tone, [50, t, 50 + w * .62f, t + 3, 50 + w * .97f, t + 15, 50 + w, f.Eyes + 2, 50 + j, c - 9, 50 + j * .45f, c - .8f, 50, c,
            50 - j * .45f, c - .8f, 50 - j, c - 9, 50 - w, f.Eyes + 2, 50 - w * .97f, t + 15, 50 - w * .62f, t + 3]);
        // The far cheek falls into shadow along one hard edge.
        ink.Shape(f.Shade, [50 + w * .5f, t + 6, 50 + w * .97f, t + 15, 50 + w, f.Eyes + 2, 50 + j, c - 9, 50 + j * .45f, c - .8f, 50 + 1, c - .3f,
            50 + j * .5f, c - 9, 50 + w * .66f, f.Eyes + 6, 50 + w * .6f, f.Eyes - 6]);
    }

    private static void Features(Ink ink, Face f, in Pose pose)
    {
        bool worried = pose.Expression == Expression.Worried, pleased = pose.Expression == Expression.Pleased;
        var brow = f.BrowColor.Length > 0 ? Ink.Hex(f.BrowColor) : Ink.Dark(Ink.Hex(f.Hair), .1f);
        double blink = pose.Seconds % 4.7; bool shut = pose.Seconds > 0 && blink > 4.55;
        for (int side = -1; side <= 1; side += 2)
        {
            float x = 50 + side * f.Apart, y = f.Eyes;
            if (shut) ink.Curve(Line, 1.2f, x - 3.6f, y + .6f, x, y + 2, x + 3.6f, y + .6f);
            else
            {
                float open = pleased ? 2.9f : worried ? 3.7f : 3.4f; ink.Oval(White, x, y, 4.1f, open);
                ink.Oval(Line, x + f.Gaze + (worried ? 0 : .2f), y + .1f, 2.1f, Math.Min(open, 2.7f));
                ink.Dot(White, x + f.Gaze - .5f, y - .8f, .5f);
                // Upper lid: a skin-coloured hood, then the lash line.
                float hood = open * 1.5f * f.Lid;
                ink.Cut(side < 0 ? f.Tone : f.Shade,
                    [x - 4.6f, y - open - .6f, x + 4.6f, y - open - .6f, x + 4.6f, y - open + hood, x - 4.6f, y - open + hood]);
                ink.Curve(Line, 1.15f, x - 4.3f, y - open * .2f + hood * .3f, x, y - open * 1.85f + hood * 1.75f, x + 4.3f,
                    y - open * .2f + hood * .3f);
                if (f.Lashes) ink.Stroke(Line, 1, x + side * 4.1f, y - open * .3f, x + side * 5.6f, y - open * .8f);
                if (pleased)
                    ink.Curve(side < 0 ? f.Shade : Ink.Dark(f.Shade, .15f), .9f, x - 3.6f, y + open + .5f, x, y + open - .4f, x + 3.6f,
                        y + open + .5f);
            }
            if (f.Bags) ink.Curve(side < 0 ? f.Shade : Ink.Dark(f.Shade, .16f), 1.1f, x - 3.4f, y + 4, x, y + 6, x + 3.4f, y + 4);
            // Brows carry most of the mood: inner ends up for worry, whole arch up for pleasure.
            float lift = (pleased ? -1.1f : 0) + (side > 0 ? -f.Raise : 0), inner = f.Brow + lift + (worried ? -2.4f : 0) + f.BrowTilt,
                outer = f.Brow + lift + (worried ? 1.3f : .4f);
            ink.Curve(brow, f.BrowWidth, x - side * 4.4f, inner, x + side * .5f,
                Math.Min(inner, outer) - (pleased ? 1.7f : worried ? .2f : 1.1f) - f.Raise * (side > 0 ? .4f : 0), x + side * 5.2f, outer);
        }
        ink.Cut(Ink.Dark(f.Shade, .08f),
            [50.5f, f.Eyes + 1, 50.5f + f.Nose, f.Eyes + 9.4f, 50.5f + f.Nose * .4f, f.Eyes + 10.8f, 49.5f, f.Eyes + 10.2f]);
        Mouth(ink, f, pose, worried, pleased);
    }

    private static void Mouth(Ink ink, Face f, in Pose pose, bool worried, bool pleased)
    {
        float y = f.Mouth, w = f.MouthWidth * (pleased ? 1.15f : worried ? .85f : 1), bend = pleased ? 3.4f : worried ? -2.2f : .6f;
        var lip = f.Lips.Length > 0 ? Ink.Hex(f.Lips) : Ink.Dark(f.Shade, .45f);
        if (pose.Talk > .12f)
        {
            float gape = 1.2f + 3.6f * pose.Talk;
            ink.Shape(Ink.Hex("#4A1F22"),
                [50 - w * .8f, y, 50, y - 1 - (pleased ? 0 : .4f), 50 + w * .8f, y, 50 + w * .45f, y + gape, 50, y + gape * 1.15f, 50 - w * .45f,
                y + gape]);
            if (pose.Talk > .4f) ink.Cut(White, [50 - w * .5f, y - .6f, 50 + w * .5f, y - .6f, 50 + w * .4f, y + .8f, 50 - w * .4f, y + .8f]);
        }
        else
        if (f.Lips.Length > 0)
        {
            ink.Shape(lip, [50 - w, y - bend * .3f, 50 - w * .3f, y - 1.5f, 50, y - .9f, 50 + w * .3f, y - 1.5f, 50 + w, y - bend * .3f,
                50 + w * .3f, y + 1.6f + bend * .4f, 50 - w * .3f, y + 1.6f + bend * .4f]);
            ink.Curve(Ink.Dark(lip, .35f), .7f, 50 - w * .8f, y - bend * .2f, 50, y + bend * .45f, 50 + w * .8f, y - bend * .2f);
        }
        else ink.Curve(lip, 1.5f, 50 - w, y - bend * .4f, 50, y + bend, 50 + w, y - bend * .4f);
    }

    private static void Glasses(Ink ink, string color, float y, float apart, float r, float weight = 1.1f, bool round = true)
    {
        var c = Ink.Hex(color);
        for (int side = -1; side <= 1; side += 2)
        {
            float x = 50 + side * apart;
            if (round)
            {
                ink.Oval(new(1, 1, 1, .16f), x, y, r, r); ink.Hoop(c, x, y, r, weight);
            }
            else
            {
                ink.Box(new(1, 1, 1, .16f), x - r, y - r * .7f, x + r, y + r * .7f, 1.5f);
                foreach (float dy in (ReadOnlySpan<float>)[-r * .7f, r * .7f]) ink.Stroke(c, weight, x - r, y + dy, x + r, y + dy);
                foreach (float dx in (ReadOnlySpan<float>)[-r, r]) ink.Stroke(c, weight, x + dx, y - r * .7f, x + dx, y + r * .7f);
            }
        }
        ink.Curve(c, weight, 50 - apart + r, y - .6f, 50, y - 2.4f, 50 + apart - r, y - .6f);
    }

    /// <summary>How far the mouth is open while a line is being spoken.</summary>
    internal static float Talking(double seconds) =>
        (float)Math.Clamp(.45 + .5 * Math.Sin(seconds * 17) * Math.Sin(seconds * 6.1 + 1) + .2 * Math.Sin(seconds * 29), 0, 1);
}
