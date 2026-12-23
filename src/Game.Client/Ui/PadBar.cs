using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Platform;
using Game.Client.Flight;
using Game.Client.Pads;
using Game.Core.Flight;

namespace Game.Client.Ui;

/// <summary>A line that says what the buttons do here. Only drawn while a pad is in use.</summary>
internal static class PadBar
{
    private const float Gap = 20;
    internal static float Width(IReadOnlyList<(string Sign, string Text)> items)
    { float width = 0; foreach (var (sign, text) in items) width += Fonts.Body.Width(sign) + 7 + Fonts.Small.Width(text) + Gap; return width - Gap; }

    /// <param name="align">0, .5 or 1: which end of the line <paramref name="at"/> names.</param>
    internal static void Draw(Canvas canvas, Vector2 at, IReadOnlyList<(string Sign, string Text)> items, float align = .5f, bool glass = true, float opacity = 1)
    {
        float width = Width(items), x = at.X - width * align, strength = Theme.Strength; if (glass) Theme.Strength = GiveWay.Strength("pad-bar", new(x - 14, at.Y - 13), new(width + 28, 26));
        if (glass) { canvas.Fill(new(x - 14, at.Y - 13), new(x + width + 14, at.Y + 13), Theme.Color(new Vector4(.03f, .046f, .075f, .84f), opacity), 13); canvas.Outline(new(x - 14, at.Y - 13), new(x + width + 14, at.Y + 13), Theme.Color(Theme.Line, opacity), 13); }
        foreach (var (sign, text) in items)
        {
            x = canvas.Text(Fonts.Body, new(x, at.Y), sign, Theme.Color(Theme.Text, opacity), new(0, .5f)) + 7;
            x = canvas.Text(Fonts.Small, new(x, at.Y), text, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, .45f), opacity), new(0, .5f)) + Gap;
        }
        Theme.Strength = strength;
    }
}

/// <summary>The pointer that a stick pushes.</summary>
internal static class PadPointer
{
    internal static void Draw(Canvas canvas, Vector2 at, bool pressed)
    {
        float r = pressed ? 7.5f : 10; uint shade = Theme.Color(new Vector4(.01f, .02f, .04f, .65f)), ink = Theme.Color(Theme.Accent);
        canvas.Ring(at, r, shade, 4.4f); canvas.Ring(at, r, ink, 2); canvas.Disc(at, 2.6f, shade); canvas.Disc(at, 1.7f, ink);
        for (int i = 0; i < 4; i++) { var d = i switch { 0 => new Vector2(1, 0), 1 => new(-1, 0), 2 => new(0, 1), _ => new(0, -1) }; canvas.Line(at + d * (r + 2), at + d * (r + 7), shade, 4); canvas.Line(at + d * (r + 2), at + d * (r + 6.5f), ink, 1.8f); }
    }
}

/// <summary>While a shoulder is held: what every other button does now, laid out the way the buttons are.</summary>
internal static class PadLegend
{
    private const float Row = 25; internal const float Top = 56, Height = 178, Width = 690;
    /// <summary>True when it has to go to the bottom of the screen because a planned burn lies where it usually is.</summary>
    internal static bool GoesLow(Vector2 screen) => GiveWay.Meets(new((screen.X - Width) / 2, Top), new((screen.X + Width) / 2, Top + Height), 6);
    internal static void Draw(PadInput pad, PadPlace place, Vector2 screen, float opacity, (PadButton Button, SasMode Mode)[] headings,
        string? title = null, Func<PadButton, string?>? also = null, (string, string)[]? foot = null, bool low = false)
    {
        var size = new Vector2(Width, Height); var min = Canvas.Snap(new((screen.X - size.X) / 2, low ? screen.Y - Height - 14 + (1 - opacity) * 10 : Top - (1 - opacity) * 10)); var canvas = Canvas.Foreground; bool right = pad.Layer == PadLayer.Right;
        canvas.Gradient(min, min + size, new(.045f, .07f, .11f, .95f * opacity), new(.026f, .04f, .068f, .96f * opacity), 8); canvas.Outline(min, min + size, Theme.Color(Theme.Line, opacity), 8);
        canvas.Text(Fonts.Body, min + new Vector2(18, 22), PadGlyphs.Of(PadChord.ShoulderOf(pad.Layer)), Theme.Color(Theme.Text, opacity), new(0, .5f));
        canvas.Label(min + new Vector2(52, 22), title ?? (right ? "Point the nose, and move with thrusters" : "What the craft has"), Theme.Color(Theme.Dim, opacity), new(0, .5f));
        Cluster(canvas, min + new Vector2(172, 96), [PadButton.Up, PadButton.Right, PadButton.Down, PadButton.Left]);
        Cluster(canvas, min + new Vector2(size.X - 172, 96), [PadButton.North, PadButton.East, PadButton.South, PadButton.West]);
        float y = min.Y + size.Y - 16;
        foot ??= right ? [(PadGlyphs.Main(), "Slide sideways"), (PadGlyphs.Of(PadButton.RightTrigger) + PadGlyphs.Of(PadButton.LeftTrigger), "Forward, back"), Named(PadButton.LeftStick), Named(PadButton.RightStick), Named(PadButton.Start)]
            : [(PadGlyphs.Main(StickWay.Across), pad.RollFirst ? "Turn" : "Roll"), (PadGlyphs.View(StickWay.Along), "Zoom"), Named(PadButton.RightTrigger), Named(PadButton.LeftTrigger), Named(PadButton.LeftStick), Named(PadButton.Start), Named(PadButton.Back)];
        PadBar.Draw(canvas, new(min.X + size.X / 2, y), Array.FindAll(foot, f => f.Item2.Length > 0), glass: false, opacity: opacity);

        (string, string) Named(PadButton button) => (PadGlyphs.Of(button), pad.Map.ActionFor(new(button, pad.Layer), place) is { } a ? Short(a.Action) : "");
        void Cluster(Canvas on, Vector2 center, PadButton[] around)
        {
            Vector2[] at = [new(0, -Row * 1.35f), new(26, 0), new(0, Row * 1.35f), new(-26, 0)];
            for (int i = 0; i < 4; i++)
            {
                var spot = center + at[i]; string sign = PadGlyphs.Of(around[i]); on.Text(Fonts.Number, spot, sign, Theme.Color(Theme.Text, opacity), new(.5f, .5f));
                var chord = new PadChord(around[i], pad.Layer); int heading = right ? Array.FindIndex(headings, h => h.Button == around[i]) : -1;
                string text = heading >= 0 ? FlightHud.Title(headings[heading].Mode) : also?.Invoke(around[i]) ?? (pad.Map.ActionFor(chord, place) is { } a ? Short(a.Action) : ""); if (text.Length == 0) continue;
                bool left = i == 3; float x = spot.X + (left ? -20 : 20); var color = Theme.Color(Theme.Text, opacity);
                if (heading >= 0) { var icon = Icons.Of(headings[heading].Mode); Icons.Draw(on, icon, new(x + (left ? -7 : 7), spot.Y), 7.5f, Theme.Color(Icons.ColorOf(icon), opacity), 1.4f); x += left ? -20 : 20; }
                on.Text(Fonts.Strong, new(x, spot.Y), text, color, new(left ? 1 : 0, .5f));
            }
        }
    }
    /// <summary>A name short enough to stand beside its button.</summary>
    internal static string Short(GameAction action) => action switch
    {
        GameAction.DeployParachutes => "Parachutes", GameAction.Programme => "Science", GameAction.WatchEvent => "Watch event", GameAction.PartList => "Parts", GameAction.PreviousCraft => "Previous craft", GameAction.NextCraft => "Next craft",
        GameAction.ThrottleFull => "Full", GameAction.ThrottleCut => "Cut", GameAction.ToggleHud => "Hide all", GameAction.NextTarget => "Next target", GameAction.NextPort => "Next port", GameAction.FlightLog => "Summary", GameAction.Pause => "Pause",
        GameAction.Help => "Help", GameAction.CycleSpeedFrame => "Speed reference", GameAction.ToggleSas => "SAS", GameAction.ToggleRcs => "Thrusters", GameAction.Stage => "Stage",
        GameAction.HangarTurnLeft => "Around", GameAction.HangarTurnRight => "Around", GameAction.HangarRaise => "Up", GameAction.HangarLower => "Down", GameAction.HangarAngleSnap => "Steps", GameAction.HangarSave => "Save",
        GameAction.HangarNew => "New craft", GameAction.HangarSearch => "Search", GameAction.HangarFrame => "Whole craft", GameAction.HangarSymmetry => "Copies", GameAction.HangarOpen => "Open", _ => System.Linq.Enumerable.First(KeyMap.Actions, a => a.Action == action).Name,
    };
}
