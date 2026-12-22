using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Craft;

namespace Game.Client.Screens.Centre;

internal enum Mark { Funds, Science, Reputation, Clock, Board, Hangar, Flask, Helmet, Dish, Desk, Lock, Sun, Menu, Log, Skip, Flag, Letter }

/// <summary>Line drawings of the space centre: places, currencies and small signs.</summary>
internal static class Marks
{
    internal static readonly Vector4 Funds = new(.98f, .8f, .42f, 1), Science = new(.5f, .84f, .98f, 1), Reputation = new(.98f, .62f, .56f, 1);
    internal static Mark Of(Place place) =>
        place switch { Place.Missions => Mark.Board, Place.Hangar => Mark.Hangar, Place.Research => Mark.Flask, Place.Crew => Mark.Helmet,
        Place.Observatory => Mark.Dish, _ => Mark.Desk };

    /// <param name="r">Half of the overall size.</param>
    internal static void Draw(Canvas canvas, Mark mark, Vector2 c, float r, uint color, float weight = 1.5f)
    {
        Vector2 At(float x, float y) => c + new Vector2(x, y) * r;
        void L(float x0, float y0, float x1, float y1) => canvas.Line(At(x0, y0), At(x1, y1), color, weight);
        void P(ReadOnlySpan<float> xy, bool closed)
        {
            Span<Vector2> p = stackalloc Vector2[xy.Length / 2];
            for (int i = 0; i < p.Length; i++) p[i] = At(xy[i * 2], xy[i * 2 + 1]);
            canvas.Path(p, color, weight, closed);
        }
        switch (mark)
        {
            case Mark.Funds:
                canvas.Ring(c, r * .95f, color, weight);
                P([-.5f, .3f, -.55f, -.35f, -.2f, 0, 0, -.45f, .2f, 0, .55f, -.35f, .5f, .3f], true); break;
            case Mark.Science:
                canvas.Disc(c, r * .16f, color);
                for (int i = 0; i < 3; i++) Orbit(canvas, c, r, i * MathF.PI / 3, color, weight);
                break;
            case Mark.Reputation: Star(canvas, c, r, color, weight); break;
            case Mark.Clock: canvas.Ring(c, r * .95f, color, weight); L(0, 0, 0, -.6f); L(0, 0, .42f, .2f); break;
            case Mark.Board:
                P([-.8f, -.65f, .8f, -.65f, .8f, .9f, -.8f, .9f], true);
                P([-.28f, -.65f, -.28f, -.95f, .28f, -.95f, .28f, -.65f], false); L(-.4f, -.15f, .4f, -.15f);
                L(-.4f, .2f, .4f, .2f); L(-.4f, .55f, .1f, .55f); break;
            case Mark.Hangar:
                P([-.9f, .9f, -.9f, -.45f, 0, -.95f, .9f, -.45f, .9f, .9f], true);
                P([-.45f, .9f, -.45f, -.1f, .45f, -.1f, .45f, .9f], false); L(0, -.1f, 0, .9f); break;
            case Mark.Flask:
                P([-.3f, -.9f, -.3f, -.25f, -.8f, .7f, -.62f, .9f, .62f, .9f, .8f, .7f, .3f, -.25f, .3f, -.9f], false);
                L(-.45f, -.9f, .45f, -.9f); L(-.55f, .3f, .55f, .3f); break;
            case Mark.Helmet:
                canvas.Arc(At(0, 0), r * .92f, MathF.PI * .8f, MathF.PI * 2.2f, color, weight);
                L(-.74f, .54f, .74f, .54f); P([-.6f, .54f, -.75f, .95f, .75f, .95f, .6f, .54f], false);
                canvas.Arc(At(0, -.05f), r * .52f, 0, MathF.PI * 2, color, weight); break;
            case Mark.Dish:
                canvas.Arc(At(.18f, -.28f), r * .85f, MathF.PI * .28f, MathF.PI * 1.22f, color, weight);
                L(.72f, .38f, -.62f, -.62f); L(.05f, -.12f, .5f, -.62f); canvas.Disc(At(.52f, -.64f), r * .13f, color);
                P([-.35f, .4f, -.6f, .95f, .4f, .95f, .1f, .52f], false); break;
            case Mark.Desk:
                L(-.95f, -.05f, .95f, -.05f); P([-.75f, -.05f, -.75f, .9f], false);
                P([.15f, -.05f, .15f, .9f, .75f, .9f, .75f, -.05f], false); L(.35f, .4f, .55f, .4f);
                P([-.6f, -.05f, -.45f, -.6f, .05f, -.9f], false); P([-.12f, -.98f, .3f, -.62f], false); break;
            case Mark.Lock:
                P([-.6f, -.05f, .6f, -.05f, .6f, .85f, -.6f, .85f], true);
                canvas.Arc(At(0, -.1f), r * .4f, MathF.PI, MathF.PI * 2, color, weight); L(-.4f, -.1f, -.4f, 0);
                L(.4f, -.1f, .4f, 0); break;
            case Mark.Sun:
                canvas.Arc(At(0, .3f), r * .5f, MathF.PI, MathF.PI * 2, color, weight); L(-.95f, .32f, .95f, .32f);
                for (int i = 0; i < 5; i++)
                {
                    float a = MathF.PI * (1.1f + i * .2f);
                    canvas.Line(At(MathF.Cos(a) * .72f, .3f + MathF.Sin(a) * .72f), At(MathF.Cos(a), .3f + MathF.Sin(a)), color, weight);
                }
                L(-.5f, .65f, .5f, .65f); break;
            case Mark.Menu: L(-.8f, -.5f, .8f, -.5f); L(-.8f, 0, .8f, 0); L(-.8f, .5f, .8f, .5f); break;
            case Mark.Log:
                P([-.75f, -.85f, .75f, -.85f, .75f, .85f, -.75f, .85f], true); L(-.4f, -.4f, .4f, -.4f);
                L(-.4f, 0, .4f, 0); L(-.4f, .4f, .1f, .4f); break;
            case Mark.Skip: P([-.75f, -.6f, -.05f, 0, -.75f, .6f], false); P([0, -.6f, .7f, 0, 0, .6f], false); break;
            case Mark.Flag: L(-.6f, -.95f, -.6f, .95f); P([-.6f, -.85f, .8f, -.45f, -.6f, 0], false); break;
            case Mark.Letter: P([-.9f, -.6f, .9f, -.6f, .9f, .65f, -.9f, .65f], true); P([-.9f, -.6f, 0, .15f, .9f, -.6f], false); break;
        }
    }
    private static void Orbit(Canvas canvas, Vector2 c, float r, float turn, uint color, float weight)
    {
        Span<Vector2> p = stackalloc Vector2[24]; var (s, k) = MathF.SinCos(turn);
        for (int i = 0; i < p.Length; i++)
        {
            var (y, x) = MathF.SinCos(i * MathF.PI / 12); y *= .36f; p[i] = c + new Vector2(x * k - y * s, x * s + y * k) * r;
        }
        canvas.Path(p, color, weight, true);
    }
    internal static void Star(Canvas canvas, Vector2 c, float r, uint color, float weight, bool filled = false)
    {
        Span<Vector2> p = stackalloc Vector2[10];
        for (int i = 0; i < 10; i++)
        {
            var (y, x) = MathF.SinCos(i * MathF.PI / 5 - MathF.PI / 2); p[i] = c + new Vector2(x, y) * (i % 2 == 0 ? r : r * .45f);
        }
        if (filled) canvas.FillShape(p, color); else canvas.Path(p, color, weight, true);
    }

    /// <summary>An amount of money, science or good name with its sign; returns the x past it.</summary>
    internal static float Amount(Canvas canvas, Vector2 leftMiddle, Mark mark, string text, Vector4 color, UiFont? font = null, Vector4? sign = null)
    {
        font ??= Fonts.Strong; float r = font.Size * .42f;
        Draw(canvas, mark, leftMiddle + new Vector2(r, 0), r, Theme.Color(sign ?? ColorOf(mark)), 1.3f);
        return canvas.Text(font, leftMiddle + new Vector2(r * 2 + 6, 0), text, Theme.Color(color), new(0, .5f));
    }
    internal static Vector4 ColorOf(Mark mark) =>
        mark switch { Mark.Funds => Funds, Mark.Science => Science, Mark.Reputation => Reputation, _ => Theme.Dim };

    /// <summary>Silhouette of a kind of part, for lists too small for a picture.</summary>
    internal static void Part(Canvas canvas, PartDefinition part, Vector2 c, float r, uint color)
    {
        Vector2 At(float x, float y) => c + new Vector2(x, y) * r;
        void F(ReadOnlySpan<float> xy)
        {
            Span<Vector2> p = stackalloc Vector2[xy.Length / 2];
            for (int i = 0; i < p.Length; i++) p[i] = At(xy[i * 2], xy[i * 2 + 1]);
            canvas.FillShape(p, color);
        }
        void Bar(float x0, float y0, float x1, float y1, float w = 2) => canvas.Line(At(x0, y0), At(x1, y1), color, w);
        switch (part.Kind)
        {
            case PartKind.Command: F([-.35f, -.8f, .35f, -.8f, .8f, .7f, -.8f, .7f]); break;
            case PartKind.Engine:
                F([-.35f, -.85f, .35f, -.85f, .35f, -.3f, -.35f, -.3f]);
                F([-.22f, -.24f, .22f, -.24f, .7f, .85f, -.7f, .85f]); break;
            case PartKind.SolidBooster:
                F([0, -.95f, .35f, -.6f, .35f, .5f, -.35f, .5f, -.35f, -.6f]);
                F([-.2f, .56f, .2f, .56f, .42f, .95f, -.42f, .95f]); break;
            case PartKind.Tank: F([-.55f, -.85f, .55f, -.85f, .55f, .1f, -.55f, .1f]); F([-.55f, .2f, .55f, .2f, .55f, .85f, -.55f, .85f]); break;
            case PartKind.Parachute:
                F([-.95f, 0, -.7f, -.6f, 0, -.9f, .7f, -.6f, .95f, 0, .5f, -.12f, 0, 0, -.5f, -.12f]);
                Bar(-.9f, 0, 0, .9f, 1); Bar(.9f, 0, 0, .9f, 1); Bar(0, 0, 0, .9f, 1); break;
            case PartKind.Fins: F([-.6f, -.8f, .1f, -.8f, .75f, .8f, -.6f, .8f]); break;
            case PartKind.Decoupler or PartKind.RadialDecoupler:
                F([-.8f, -.45f, .8f, -.45f, .8f, -.1f, -.8f, -.1f]); F([-.8f, .1f, .8f, .1f, .8f, .45f, -.8f, .45f]);
                break;
            case PartKind.Adapter: F([-.35f, -.6f, .35f, -.6f, .85f, .6f, -.85f, .6f]); break;
            case PartKind.NoseCone or PartKind.Fairing: F([0, -.95f, .4f, -.3f, .6f, .8f, -.6f, .8f, -.4f, -.3f]); break;
            case PartKind.HeatShield: F([-.9f, -.35f, .9f, -.35f, .6f, .2f, 0, .45f, -.6f, .2f]); break;
            case PartKind.LandingLeg or PartKind.LandingGear:
                Bar(-.4f, -.85f, .4f, .7f, 2.4f); Bar(-.4f, .1f, .1f, .1f); Bar(0, .8f, .85f, .8f, 2.6f); break;
            case PartKind.SolarPanel:
                for (int i = 0; i < 4; i++) { float x = -.95f + i * .5f; F([x, -.5f, x + .42f, -.5f, x + .42f, .5f, x, .5f]); }
                break;
            case PartKind.Antenna: Draw(canvas, Mark.Dish, c, r * .9f, color, 1.4f); break;
            case PartKind.Battery: F([-.5f, -.6f, .5f, -.6f, .5f, .85f, -.5f, .85f]); F([-.2f, -.9f, .2f, -.9f, .2f, -.66f, -.2f, -.66f]); break;
            case PartKind.Science: Draw(canvas, Mark.Flask, c, r * .9f, color, 1.4f); break;
            case PartKind.Light: Draw(canvas, Mark.Sun, c, r * .9f, color, 1.4f); break;
            case PartKind.ReactionWheel: canvas.Ring(c, r * .75f, color, 2.4f); canvas.Disc(c, r * .25f, color); break;
            case PartKind.Rcs:
                F([-.3f, -.3f, .3f, -.3f, .3f, .3f, -.3f, .3f]);
                foreach (var (x, y) in (ReadOnlySpan<(float, float)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
                    Bar(x * .4f, y * .4f, x * .9f, y * .9f, 2.6f);
                break;
            default: Bar(-.8f, .8f, .8f, -.8f); Bar(-.8f, -.8f, .8f, .8f); Bar(-.8f, -.8f, .8f, -.8f); Bar(-.8f, .8f, .8f, .8f); break;
        }
    }
}

/// <summary>Things people wrote are on paper; instruments are glass. This is the paper.</summary>
internal static class Paper
{
    internal static readonly Vector4 Sheet = new(.935f, .905f, .84f, 1), Ink = new(.16f, .145f, .13f, 1), Faded = new(.45f, .41f, .36f, 1),
        Rule = new(.2f, .16f, .1f, .22f), Red = new(.72f, .22f, .16f, 1), Blue = new(.16f, .3f, .5f, 1), Green = new(.2f, .44f, .27f, 1),
        Amber = new(.72f, .42f, .08f, 1);

    internal static void Leaf(Canvas canvas, Vector2 min, Vector2 max, Vector4? edge = null)
    {
        canvas.Fill(min + new Vector2(3, 5), max + new Vector2(3, 5), Theme.Color(new Vector4(0, 0, 0, .28f)), 3);
        canvas.Gradient(min, max, new(.955f, .928f, .868f, 1), new(.915f, .88f, .81f, 1), 2);
        if (edge is { } c) canvas.Fill(min, new(max.X, min.Y + 4), Theme.Color(c));
    }

    /// <summary>Wrapped text; returns the y below it.</summary>
    internal static float Write(Canvas canvas, UiFont font, Vector2 at, float width, string text, Vector4 color, float leading = 0)
    {
        if (leading <= 0) leading = MathF.Round(font.Size * 1.42f);
        foreach (string line in font.Wrap(text, width)) { canvas.Text(font, at, line, Theme.Color(color)); at.Y += leading; }
        return at.Y;
    }
    internal static float Height(UiFont font, float width, string text, float leading = 0) =>
        font.Wrap(text, width).Count * (leading > 0 ? leading : MathF.Round(font.Size * 1.42f));

    /// <summary>A rubber stamp, a little crooked.</summary>
    internal static void Stamp(Canvas canvas, Vector2 centre, string text, Vector4 color, float opacity = .8f)
    {
        // Draw lists have no rotation, so the letters are set one by one along a slope.
        string upper = text.ToUpperInvariant(); const float slope = -.12f, tracking = 2.4f; var font = Fonts.Number;
        float width = font.Width(upper, tracking); var along = Vector2.Normalize(new(1, slope));
        var down = new Vector2(-along.Y, along.X); uint ink = Theme.Color(color, opacity);
        Vector2 half = along * (width / 2 + 13), rise = down * 17;
        Span<Vector2> box = [centre - half - rise, centre + half - rise, centre + half + rise, centre - half + rise];
        canvas.Path(box, ink, 2.2f, true);
        rise = down * 13.5f; half = along * (width / 2 + 9.5f);
        box = [centre - half - rise, centre + half - rise, centre + half + rise, centre - half + rise];
        canvas.Path(box, ink, 1, true);
        float x = -width / 2; foreach (char c in upper)
        {
            ref readonly var g = ref font[c];
            float cap = font.CapHeight / 2, y0 = g.Y0 - font.Baseline + cap, y1 = g.Y1 - font.Baseline + cap;
            Vector2 P(float px, float py) => centre + along * px + down * py;
            if (g.Visible) canvas.Glyph(g, P(x + g.X0, y0), P(x + g.X1, y0), P(x + g.X1, y1), P(x + g.X0, y1), ink); x += g.Advance + tracking;
        }
    }
}
