using System;
using System.Numerics;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Hangar;

internal enum Glyph
{
    All, Command, Tanks, Engines, Staging, Aerodynamics, Control, Power, Recovery, Science, Structure,
    Menu, New, Open, Save, Undo, Redo, Search, Frame, Steps, Mass, Thrust, Pressure, Lock, Bin, Pencil, Funds, Plus, Merge, Down,
}

/// <summary>Line drawings used only in the hangar, in the same weight as <see cref="Icons"/>.</summary>
internal static class HangarGlyphs
{
    internal static Glyph Of(PartCategory category) => Enum.Parse<Glyph>(category.ToString());

    /// <summary>A square button showing a glyph.</summary>
    internal static bool Button(string id, Glyph glyph, Vector2 min, float size, string tip, bool on = false, bool enabled = true)
    {
        ImGui.BeginDisabled(!enabled); bool clicked = Kit.Hit(id, min, new(size), out _, out float glow, tip); ImGui.EndDisabled();
        var canvas = Canvas.Window; var max = min + new Vector2(size); if (!enabled) glow = 0;
        if (on)
        {
            canvas.Fill(min, max, Theme.Color(new Vector4(.2f, .27f, .36f, 1)), 4);
            canvas.Fill(new(min.X + 6, max.Y - 2.5f), new(max.X - 6, max.Y - .5f), Theme.Color(Theme.Accent));
        }
        else if (glow > 0) canvas.Fill(min, max, Theme.Color(Theme.Raised, glow), 4);
        Draw(canvas, glyph, (min + max) / 2, size * .27f, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, on ? 1 : glow), enabled ? 1 : .35f));
        return clicked && enabled;
    }

    /// <param name="r">Half of the overall size.</param>
    internal static void Draw(Canvas canvas, Glyph glyph, Vector2 c, float r, uint color, float weight = 1.5f)
    {
        Vector2 P(float x, float y) => c + new Vector2(x, y) * r;
        void Line(float x0, float y0, float x1, float y1) => canvas.Line(P(x0, y0), P(x1, y1), color, weight);
        void Box(float x0, float y0, float x1, float y1, float round = 0) => canvas.Outline(P(x0, y0), P(x1, y1), color, round, weight);
        void Path(params ReadOnlySpan<float> xy)
        {
            Span<Vector2> points = stackalloc Vector2[xy.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = P(xy[i * 2], xy[i * 2 + 1]);
            canvas.Path(points, color, weight);
        }
        switch (glyph)
        {
            case Glyph.All: for (int i = 0; i < 4; i++)
            {
                float x = i % 2 == 0 ? -.85f : .15f, y = i < 2 ? -.85f : .15f; Box(x, y, x + .7f, y + .7f, 1.5f);
            }
            break;
            case Glyph.Command: Path(-.9f, .75f, -.35f, -.75f, .35f, -.75f, .9f, .75f, -.9f, .75f); canvas.Ring(P(0, .05f), r * .22f, color, weight); break;
            case Glyph.Tanks: Box(-.55f, -.95f, .55f, .95f, r * .35f); Line(-.55f, -.35f, .55f, -.35f); Line(-.55f, .4f, .55f, .4f); break;
            case Glyph.Engines: Path(-.35f, -.9f, .35f, -.9f, .3f, -.3f, .85f, .7f, -.85f, .7f, -.3f, -.3f, -.35f, -.9f); Line(-.3f, -.3f, .3f, -.3f);
            Line(0, .85f, 0, 1.1f); break;
            case Glyph.Staging: Path(-.7f, -.95f, -.7f, -.35f, .7f, -.35f, .7f, -.95f); Path(-.7f, .95f, -.7f, .35f, .7f, .35f, .7f, .95f);
            Line(-1, 0, -.4f, 0); Line(-.2f, 0, .2f, 0); Line(.4f, 0, 1, 0); break;
            case Glyph.Aerodynamics: Path(-.45f, .9f, -.45f, -.1f, 0, -.95f, .45f, -.1f, .45f, .9f, -.45f, .9f);
            Path(-.45f, .25f, -.95f, .9f, -.45f, .9f); Path(.45f, .25f, .95f, .9f, .45f, .9f); break;
            case Glyph.Control: canvas.Ring(c, r * .32f, color, weight);
            for (int i = 0; i < 4; i++)
            {
                float a = i * MathF.PI / 2, x = MathF.Cos(a), y = MathF.Sin(a); Line(x * .32f, y * .32f, x * .95f, y * .95f);
                Path(x * .95f - y * .22f - x * .2f, y * .95f + x * .22f - y * .2f, x * .95f, y * .95f, x * .95f + y * .22f - x * .2f,
                    y * .95f - x * .22f - y * .2f);
            }
            break;
            case Glyph.Power: Path(.25f, -.95f, -.5f, .15f, 0, .15f, -.25f, .95f, .5f, -.2f, 0, -.2f, .25f, -.95f); break;
            case Glyph.Recovery: canvas.Arc(P(0, -.1f), r * .85f, MathF.PI, MathF.Tau, color, weight);
            Path(-.85f, -.1f, 0, .95f, .85f, -.1f, -.85f, -.1f); Line(0, -.1f, 0, .95f); break;
            case Glyph.Science: Path(-.28f, -.9f, -.28f, -.2f, -.8f, .85f, .8f, .85f, .28f, -.2f, .28f, -.9f); Line(-.45f, -.9f, .45f, -.9f);
            Line(-.55f, .35f, .55f, .35f); break;
            case Glyph.Structure: Box(-.8f, -.8f, .8f, .8f); Line(-.8f, -.8f, .8f, .8f); Line(-.8f, .8f, .8f, -.8f); break;
            case Glyph.Menu: for (int i = -1; i <= 1; i++) Line(-.85f, i * .6f, .85f, i * .6f); break;
            case Glyph.New: Path(.2f, -.95f, -.7f, -.95f, -.7f, .95f, .7f, .95f, .7f, -.45f, .2f, -.95f, .2f, -.45f, .7f, -.45f); break;
            case Glyph.Open: Path(-.95f, .75f, -.95f, -.7f, -.3f, -.7f, -.05f, -.4f, .8f, -.4f, .8f, -.05f);
            Path(-.95f, .75f, -.55f, -.05f, 1.1f, -.05f, .75f, .75f, -.95f, .75f); break;
            case Glyph.Save: Path(-.85f, -.85f, .5f, -.85f, .85f, -.5f, .85f, .85f, -.85f, .85f, -.85f, -.85f);
            Path(-.4f, -.85f, -.4f, -.35f, .35f, -.35f, .35f, -.85f); Path(-.5f, .85f, -.5f, .15f, .5f, .15f, .5f, .85f); break;
            case Glyph.Undo: canvas.Arc(P(.05f, .15f), r * .7f, MathF.PI * 1.05f, MathF.PI * 2.35f, color, weight);
            Path(-.98f, -.45f, -.65f, .08f, -.12f, -.22f); break;
            case Glyph.Redo: canvas.Arc(P(-.05f, .15f), r * .7f, MathF.PI * .65f, MathF.PI * 1.95f, color, weight);
            Path(.98f, -.45f, .65f, .08f, .12f, -.22f); break;
            case Glyph.Search: canvas.Ring(P(-.2f, -.2f), r * .6f, color, weight); Line(.25f, .25f, .9f, .9f); break;
            case Glyph.Frame: foreach (int sx in stackalloc[] { -1, 1 }) foreach (int sy in stackalloc[] { -1, 1 }) Path(sx * .9f, sy * .4f, sx * .9f,
                sy * .9f, sx * .4f, sy * .9f);
            Box(-.28f, -.5f, .28f, .5f); break;
            case Glyph.Steps: canvas.Arc(P(-.7f, .7f), r * 1.45f, -MathF.PI / 2, 0, color, weight);
            for (int i = 0; i <= 3; i++)
            {
                float a = -i * MathF.PI / 6;
                Line(-.7f + MathF.Cos(a) * 1.15f, .7f + MathF.Sin(a) * 1.15f, -.7f + MathF.Cos(a) * 1.45f, .7f + MathF.Sin(a) * 1.45f);
            }
            Path(-.7f, -.75f, -.7f, .7f, .75f, .7f); break;
            case Glyph.Mass: canvas.Ring(c, r * .8f, color, weight); Quarter(canvas, c, r * .8f, 0, color); Quarter(canvas, c, r * .8f, 2, color); break;
            case Glyph.Thrust: Line(0, -.9f, 0, .4f); Path(-.4f, -.45f, 0, -.9f, .4f, -.45f); Path(-.45f, .9f, -.2f, .4f, .2f, .4f, .45f, .9f); break;
            case Glyph.Pressure: canvas.Ring(c, r * .5f, color, weight); canvas.Disc(c, weight, color);
            for (int i = -1; i <= 1; i++) Line(i * .55f, -.98f, i * .55f, -.66f);
            Line(0, .5f, 0, .95f); break;
            case Glyph.Lock: Box(-.65f, -.1f, .65f, .85f, 2); canvas.Arc(P(0, -.15f), r * .42f, MathF.PI, MathF.Tau, color, weight);
            Line(0, .25f, 0, .5f); break;
            case Glyph.Bin: Line(-.8f, -.6f, .8f, -.6f); Path(-.3f, -.6f, -.3f, -.9f, .3f, -.9f, .3f, -.6f);
            Path(-.6f, -.6f, -.5f, .9f, .5f, .9f, .6f, -.6f); Line(-.17f, -.2f, -.15f, .55f); Line(.17f, -.2f, .15f, .55f); break;
            case Glyph.Pencil: Path(-.85f, .85f, -.7f, .3f, .4f, -.8f, .8f, -.4f, -.3f, .7f, -.85f, .85f); Line(.15f, -.55f, .55f, -.15f); break;
            case Glyph.Funds: canvas.Ring(c, r * .85f, color, weight); Path(.32f, -.38f, 0, -.52f, -.32f, -.3f, .32f, .28f, 0, .5f, -.32f, .36f);
            Line(0, -.72f, 0, .72f); break;
            case Glyph.Plus: Line(-.75f, 0, .75f, 0); Line(0, -.75f, 0, .75f); break;
            case Glyph.Merge: Path(-.5f, -.1f, 0, .4f, .5f, -.1f); Line(0, -.9f, 0, .4f); Line(-.8f, .85f, .8f, .85f); break;
            case Glyph.Down: Path(-.55f, -.25f, 0, .3f, .55f, -.25f); break;
        }
    }

    private static void Quarter(Canvas canvas, Vector2 c, float r, int quarter, uint color)
    {
        Span<Vector2> fan = stackalloc Vector2[8]; fan[0] = c;
        for (int i = 0; i < 7; i++) { float a = (quarter + i / 6f) * MathF.PI / 2; fan[i + 1] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r; }
        canvas.FillConvex(fan, color);
    }

    /// <summary>The surveyor's target that marks a centre of mass.</summary>
    internal static void MassMark(Canvas canvas, Vector2 c, float r)
    {
        canvas.Disc(c, r + 1.5f, Theme.Color(new Vector4(.03f, .04f, .06f, .9f))); canvas.Disc(c, r, Theme.Color(new Vector4(1, .84f, .3f, 1)));
        uint dark = Theme.Color(new Vector4(.05f, .06f, .08f, 1)); Quarter(canvas, c, r, 0, dark); Quarter(canvas, c, r, 2, dark);
    }

    /// <summary>Copies around an axis: a hub and one dot per copy.</summary>
    internal static void Copies(Canvas canvas, Vector2 c, float r, int copies, uint color)
    {
        canvas.Ring(c, r * .34f, color, 1.5f);
        for (int i = 0; i < copies; i++)
        {
            float a = MathF.Tau * i / copies - MathF.PI / 2;
            canvas.Disc(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r * .82f, r * (copies > 4 ? .16f : .2f), color);
        }
    }
}
