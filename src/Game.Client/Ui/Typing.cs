using System;
using System.Numerics;
using System.Text;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Pads;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>A keyboard on the screen, for names and searches without one on the desk. <see cref="Kit.Field"/> opens it and gets the text back.</summary>
internal static class Typing
{
    private static readonly string[] Plain = ["1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm-.,"], Raised = ["!?#&()+/:;", "QWERTYUIOP", "ASDFGHJKL\"", "ZXCVBNM_*%"];
    private const float Key = 58, High = 44, Gap = 6;
    private static readonly StringBuilder Text = new(); private static string _title = ""; private static uint _for, _done, _most; private static string? _result; private static bool _shift, _fresh; private static double _age;

    internal static bool On => _for != 0;
    internal static bool Shifted => _shift;
    /// <summary>Where a letter is, by the name of its cap, and whether that takes the shift.</summary>
    internal static (string Cap, bool Shift)? CapOf(char c)
    {
        for (int r = 0; r < 4; r++)
        { if (Plain[r].IndexOf(c) is >= 0 and var i) return ($"key{r}{i}", false); if (Raised[r].IndexOf(c) is >= 0 and var j) return ($"key{r}{j}", true); }
        return null;
    }
    internal static string Now => Text.ToString();

    internal static void Open(uint field, string title, string text, uint most)
    { _for = field; _title = title; _most = most; Text.Clear().Append(text); _shift = Text.Length == 0; _fresh = true; _age = 0; _done = 0; _result = null; }
    /// <summary>What was typed for a field, once.</summary>
    internal static string? Take(uint field) { if (_done != field || _result is null) return null; string text = _result; _result = null; _done = 0; return text; }
    internal static void Close(bool keep) { if (!On) return; _result = keep ? Text.ToString() : null; _done = _for; _for = 0; }

    /// <summary>The buttons a thumb is on anyway do what is needed most, so that only letters have to be walked to.</summary>
    internal static void PadDown(PadPress press)
    {
        switch (press.Button)
        {
            case PadButton.West: Back(); break;
            case PadButton.North when !press.Repeat: Add(' '); break;
            case PadButton.LeftBumper or PadButton.RightBumper when !press.Tap && !press.Repeat: _shift = !_shift; break;
            case PadButton.Start when !press.Repeat: Kit.Sound?.Invoke(UiSound.Confirm); Close(true); break;
            case PadButton.East when !press.Repeat: Kit.Sound?.Invoke(UiSound.Back); Close(false); break;
            default: Focus.Take(press); break;
        }
    }
    private static void Add(char c)
    {
        if (Text.Length >= _most || c == ' ' && (Text.Length == 0 || Text[^1] == ' ')) { Kit.Sound?.Invoke(UiSound.Error); return; }
        Text.Append(c); _shift = c == ' '; Kit.Sound?.Invoke(UiSound.Click);
    }
    private static void Back() { if (Text.Length == 0) { Kit.Sound?.Invoke(UiSound.Error); return; } Text.Length--; _shift = Text.Length == 0; Kit.Sound?.Invoke(UiSound.Click); }

    /// <summary>Drawn after everything else, and the only thing that can be reached while it is there.</summary>
    internal static void Draw(double seconds)
    {
        if (!On) return;
        // Whoever has a keyboard after all goes on with that.
        if (!Focus.Shown) { Close(true); return; }
        _age += seconds; Focus.Allowed = true; Focus.Scope("typing", true); var screen = ImGui.GetIO().DisplaySize; float wide = 10 * (Key + Gap) - Gap; var size = new Vector2(wide + 48, 5 * (High + Gap) + 138);
        float rise = (float)Math.Pow(1 - Math.Clamp(_age / .16, 0, 1), 2) * 18; var min = Canvas.Snap(new((screen.X - size.X) / 2, screen.Y - size.Y - 22 + rise)); var max = min + size;
        ImGui.SetNextWindowPos(Vector2.Zero); ImGui.SetNextWindowSize(screen); if (_fresh) ImGui.SetNextWindowFocus(); ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.Begin("##typing", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground); ImGui.PopStyleVar(); var canvas = Canvas.Window;
        canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.008f, .014f, .026f, .5f * (float)Math.Min(1, _age / .16)))); canvas.Gradient(min, max, new(.058f, .088f, .135f, .985f), new(.032f, .048f, .08f, .99f), 8); canvas.Outline(min, max, Theme.Color(Theme.Line), 8);
        canvas.Label(min + new Vector2(24, 20), _title, Theme.Color(Theme.Dim)); string count = $"{Text.Length} of {_most}"; canvas.Text(Fonts.Small, new(max.X - 24, min.Y + 20), count, Theme.Color(Text.Length >= _most ? Theme.Warning : Theme.Dim), new(1, 0));
        var field = min + new Vector2(24, 38); canvas.Fill(field, field + new Vector2(wide, 40), Theme.Color(new Vector4(.02f, .032f, .055f, 1)), 4); canvas.Outline(field, field + new Vector2(wide, 40), Theme.Color(Theme.Accent, .5f), 4);
        string shown = Text.ToString(); while (Fonts.Number.Width(shown) > wide - 34) shown = shown[1..];
        float caret = canvas.Text(Fonts.Number, field + new Vector2(12, 20), shown, Theme.Color(Theme.Text), new(0, .5f)); if (_age % 1.1 < .65) canvas.Fill(new(caret + 2, field.Y + 9), new(caret + 4, field.Y + 31), Theme.Color(Theme.Accent));
        float y = field.Y + 52; var rows = _shift ? Raised : Plain;
        for (int r = 0; r < 4; r++, y += High + Gap)
            for (int i = 0; i < rows[r].Length; i++) if (Cap($"key{r}{i}", rows[r][i].ToString(), new(min.X + 24 + i * (Key + Gap), y), Key)) { Add(rows[r][i]); }
        float x = min.X + 24, side = 2 * Key + Gap;
        if (Cap("shift", PadGlyphs.Of(PadButton.LeftBumper) + " Shift", new(x, y), side, _shift)) _shift = !_shift; x += side + Gap;
        if (Cap("space", PadGlyphs.Of(PadButton.North) + " Space", new(x, y), 3 * Key + 2 * Gap)) Add(' '); x += 3 * (Key + Gap);
        if (Cap("delete", PadGlyphs.Of(PadButton.West) + " Delete", new(x, y), side)) Back(); x += side + Gap;
        if (Cap("done", PadGlyphs.Of(PadButton.Start) + " Done", new(x, y), 3 * Key + 2 * Gap, kind: true)) Close(true);
        PadBar.Draw(canvas, new(min.X + size.X / 2, max.Y - 20), [(PadGlyphs.Pad(), "Move"), (PadGlyphs.Of(PadButton.South), "Type"), (PadGlyphs.Of(PadButton.East), "Cancel")], glass: false);
        ImGui.End();
        if (_fresh) { _fresh = false; Focus.Want("key10"); }
    }
    private static bool Cap(string id, string text, Vector2 min, float width, bool lit = false, bool kind = false)
    {
        var size = new Vector2(width, High); bool clicked = Kit.Hit(id, min, size, out _, out float glow); var canvas = Canvas.Window; var top = kind ? new Vector4(.36f, .25f, .1f, 1) : new Vector4(.115f, .16f, .222f, 1);
        canvas.Gradient(min, min + size, Theme.Mix(top, new(.24f, .32f, .42f, 1), glow), Theme.Mix(top * new Vector4(.7f, .7f, .7f, 1), new(.15f, .21f, .29f, 1), glow), 5);
        canvas.Outline(min, min + size, Theme.Color(lit || kind ? Theme.Accent with { W = .8f } : Theme.Line), 5); canvas.Text(text.Length == 1 ? Fonts.Number : Fonts.Strong, min + size / 2, text, Theme.Color(Theme.Text), new(.5f, .5f)); return clicked;
    }
}
