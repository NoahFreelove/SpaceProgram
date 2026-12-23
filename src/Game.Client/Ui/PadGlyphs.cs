using System;
using System.Numerics;
using Engine.Platform;

namespace Game.Client.Ui;

/// <summary>Which way a stick is pushed in a sign.</summary>
internal enum StickWay { Any, Up, Right, Down, Left, Across, Along }

/// <summary>Signs for the buttons of a pad, drawn where they are and not by what is printed on them. Each is a character, so that it can stand in
/// the middle of a sentence and be measured, wrapped and coloured like the words around it; <see cref="Canvas.Text"/> draws it.</summary>
internal static class PadGlyphs
{
    internal const char First = '\uE100', Last = '\uE15F'; private const char Held = '\uE120', MainStick = '\uE140', ViewStick = '\uE148', Cross = '\uE150';

    internal static bool Is(char c) => c is >= First and <= Last;
    /// <param name="hold">With a ring around it that closes while the button is held.</param>
    internal static string Of(PadButton button, bool hold = false) => ((char)((hold ? Held : First) + (int)button)).ToString();
    /// <summary>The stick that flies and walks through lists.</summary>
    internal static string Main(StickWay way = StickWay.Any) => ((char)(MainStick + (int)way)).ToString();
    /// <summary>The stick that looks around and scrolls.</summary>
    internal static string View(StickWay way = StickWay.Any) => ((char)(ViewStick + (int)way)).ToString();
    internal static string Pad(StickWay way = StickWay.Any) => ((char)(Cross + (int)way)).ToString();

    /// <summary>How far the button that is being held has come, 0 to 1. Shown by every sign with a ring.</summary>
    internal static float Progress { get; set; }
    /// <summary>Set by the application when the player has swapped the sticks.</summary>
    internal static bool Swapped { get; set; }

    /// <summary>Room it takes, in sizes of the font.</summary>
    internal static float Width(char c) => c switch
    {
        >= Cross => 1.5f, >= MainStick => 1.6f, >= Held => 1.95f,
        _ => (PadButton)(c - First) switch { PadButton.LeftBumper or PadButton.RightBumper => 1.95f, PadButton.LeftTrigger or PadButton.RightTrigger => 1.65f, PadButton.Start or PadButton.Back => 1.65f, _ => 1.5f },
    };

    /// <param name="em">Size of the text it stands in.</param>
    internal static void Draw(Canvas canvas, char c, Vector2 center, float em, uint color)
    {
        float opacity = (color >> 24) / 255f; bool shade = (color & 0xFF) + (color >> 8 & 0xFF) + (color >> 16 & 0xFF) < 36;
        if (shade) { canvas.Disc(center, em * .74f, color); return; }
        var ink = Theme.Color(Theme.Text, opacity); var faint = Theme.Color(new Vector4(.52f, .61f, .71f, 1), opacity * .85f); var body = Theme.Color(new Vector4(.13f, .18f, .25f, 1), opacity * .96f);
        float line = Math.Max(1, em * .085f);
        if (c >= Cross) { Plus(canvas, center, em, (StickWay)(c - Cross), ink, faint, body, line); return; }
        if (c >= MainStick) { bool view = c >= ViewStick; Stick(canvas, center, em, (StickWay)(c - (view ? ViewStick : MainStick)), view != Swapped ? "R" : "L", false, ink, faint, body, line); return; }
        bool hold = c >= Held; var button = (PadButton)(c - (hold ? Held : First));
        if (hold)
        {
            canvas.Ring(center, em * .86f, Theme.Color(Theme.Accent, opacity * .35f), line);
            if (Progress > 0) canvas.Arc(center, em * .86f, -MathF.PI / 2, -MathF.PI / 2 + MathF.Tau * Math.Min(1, Progress), Theme.Color(Theme.Accent, opacity), line * 1.9f);
            else for (int i = 0; i < 4; i++) canvas.Arc(center, em * .86f, -MathF.PI / 2 + i * MathF.PI / 2 + .25f, -MathF.PI / 2 + i * MathF.PI / 2 + 1.05f, Theme.Color(Theme.Accent, opacity), line * 1.2f);
        }
        switch (button)
        {
            case <= PadButton.North:
                // Four buttons in a diamond, and the one that is meant.
                float reach = em * .4f, size = em * .19f; canvas.Disc(center, em * .68f, body);
                foreach (var (at, way) in Diamond)
                    if (at == button) canvas.Disc(center + way * reach, size * 1.32f, Theme.Color(Theme.Accent, opacity)); else canvas.Ring(center + way * reach, size * .8f, faint, line * .8f);
                break;
            case PadButton.LeftBumper or PadButton.RightBumper:
                Shell(canvas, center, new(em * 1.66f, em * 1.08f), button == PadButton.LeftBumper, false, ink, body, line); Letter(canvas, center, em, button == PadButton.LeftBumper ? "L1" : "R1", ink); break;
            case PadButton.LeftTrigger or PadButton.RightTrigger:
                Shell(canvas, center, new(em * 1.36f, em * 1.42f), button == PadButton.LeftTrigger, true, ink, body, line); Letter(canvas, center, em, button == PadButton.LeftTrigger ? "L2" : "R2", ink); break;
            case PadButton.LeftStick or PadButton.RightStick: Stick(canvas, center, em, StickWay.Any, button == PadButton.LeftStick ? "L" : "R", true, ink, faint, body, line); break;
            case PadButton.Start:
                Cap(canvas, center, em, body, faint, line);
                for (int i = -1; i <= 1; i++) canvas.Line(center + new Vector2(-em * .3f, i * em * .23f), center + new Vector2(em * .3f, i * em * .23f), ink, line * 1.2f);
                break;
            case PadButton.Back:
                Cap(canvas, center, em, body, faint, line);
                var a = new Vector2(em * .3f, em * .24f); var b = new Vector2(em * .09f, em * .08f); canvas.Outline(center - a, center + b, ink, em * .06f, line); canvas.Outline(center - b, center + a, ink, em * .06f, line); break;
            case PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right:
                Plus(canvas, center, em, button switch { PadButton.Up => StickWay.Up, PadButton.Down => StickWay.Down, PadButton.Left => StickWay.Left, _ => StickWay.Right }, ink, faint, body, line); break;
            default: canvas.Ring(center, em * .55f, ink, line); break;
        }
    }
    private static readonly (PadButton At, Vector2 Way)[] Diamond = [(PadButton.South, new(0, 1)), (PadButton.East, new(1, 0)), (PadButton.West, new(-1, 0)), (PadButton.North, new(0, -1))];

    private static void Letter(Canvas canvas, Vector2 center, float em, string text, uint ink)
    {
        // The nearest font below the size wanted, so that the letters stay inside their button.
        var font = em >= 26 ? Fonts.Number : em >= 17 ? Fonts.Strong : Fonts.Label; canvas.Text(font, center, text, ink, new(.5f, .5f));
    }
    private static void Cap(Canvas canvas, Vector2 center, float em, uint body, uint rim, float line)
    { var half = new Vector2(em * .72f, em * .56f); canvas.Fill(center - half, center + half, body, em * .5f); canvas.Outline(center - half, center + half, rim, em * .5f, line); }

    /// <summary>A shoulder button: one upper corner is much rounder than the other, as on the pad.</summary>
    private static void Shell(Canvas canvas, Vector2 center, Vector2 size, bool left, bool tall, uint ink, uint body, float line)
    {
        Span<Vector2> rim = stackalloc Vector2[14]; int n = 0; var half = size / 2; float big = half.Y * (tall ? 1.05f : .95f), small = half.Y * .3f, side = left ? 1 : -1;
        void Corner(Span<Vector2> to, Vector2 at, float radius, float from) { for (int i = 0; i < 5; i++) { float a = from + i * MathF.PI / 8; to[n++] = at + new Vector2(MathF.Cos(a) * side, MathF.Sin(a)) * radius; } }
        Corner(rim, center + new Vector2((-half.X + big) * side, -half.Y + big), big, MathF.PI); Corner(rim, center + new Vector2((half.X - small) * side, -half.Y + small), small, -MathF.PI / 2);
        rim[n++] = center + new Vector2(half.X * side, half.Y); rim[n++] = center + new Vector2(-half.X * side, half.Y);
        canvas.FillShape(rim[..n], body); canvas.Path(rim[..n], ink, line, true);
    }

    private static void Stick(Canvas canvas, Vector2 center, float em, StickWay way, string letter, bool pressed, uint ink, uint faint, uint body, float line)
    {
        canvas.Disc(center, em * .56f, pressed ? ink : body); canvas.Ring(center, em * .56f, ink, line);
        if (pressed) { canvas.Ring(center, em * .74f, faint, line); Letter(canvas, center, em, letter, Theme.Color(new Vector4(.05f, .08f, .12f, 1), (ink >> 24) / 255f)); return; }
        Letter(canvas, center, em, letter, ink); uint amber = Theme.Color(Theme.Accent, (ink >> 24) / 255f);
        foreach (var (at, toward) in Ways)
            if (Means(way, at)) { var side = new Vector2(-toward.Y, toward.X) * em * .2f; var foot = center + toward * em * .64f; canvas.Triangle(center + toward * em * .88f, foot + side, foot - side, amber); }
    }
    private static readonly (StickWay At, Vector2 Way)[] Ways = [(StickWay.Up, new(0, -1)), (StickWay.Right, new(1, 0)), (StickWay.Down, new(0, 1)), (StickWay.Left, new(-1, 0))];
    private static bool Means(StickWay way, StickWay one) => way == one || way == StickWay.Across && one is (StickWay.Left or StickWay.Right)
        || way == StickWay.Along && one is (StickWay.Up or StickWay.Down);

    private static void Plus(Canvas canvas, Vector2 center, float em, StickWay way, uint ink, uint faint, uint body, float line)
    {
        float arm = em * .62f, half = em * .21f; ReadOnlySpan<Vector2> rim =
        [
            center + new Vector2(-half, -arm), center + new Vector2(half, -arm), center + new Vector2(half, -half), center + new Vector2(arm, -half), center + new Vector2(arm, half), center + new Vector2(half, half),
            center + new Vector2(half, arm), center + new Vector2(-half, arm), center + new Vector2(-half, half), center + new Vector2(-arm, half), center + new Vector2(-arm, -half), center + new Vector2(-half, -half),
        ];
        canvas.FillShape(rim, body); uint amber = Theme.Color(Theme.Accent, (ink >> 24) / 255f);
        foreach (var (at, toward) in Ways)
            if (Means(way, at)) { var from = center + toward * half; var to = center + toward * arm; var side = new Vector2(Math.Abs(toward.Y), Math.Abs(toward.X)) * half; canvas.Fill(Vector2.Min(from, to) - side, Vector2.Max(from, to) + side, amber); }
        canvas.Path(rim, way == StickWay.Any ? ink : faint, line, true);
    }
}
