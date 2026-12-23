using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Ui;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens;

/// <summary>A panel over whatever screen is running: settings, saves, a question.</summary>
internal abstract class Overlay
{
    internal abstract string Title { get; }
    internal virtual Vector2 Size => new(720, 560);
    internal virtual bool CloseButton => true;
    /// <summary>False when one of its buttons has to be chosen, because there is nothing to go back to.</summary>
    internal virtual bool HasBack => true;
    /// <summary>Keys typed while <see cref="Listening"/> go to <see cref="KeyDown"/> only.</summary>
    internal virtual bool Listening => false;
    /// <param name="min">Top left of the space below the title.</param>
    internal abstract void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size);
    internal virtual bool KeyDown(OverlayStack stack, Key key) => false;
    /// <summary>A button of the pad, before anything else gets it.</summary>
    internal virtual bool PadDown(OverlayStack stack, PadPress press) => false;
    /// <summary>What other buttons of a pad do here.</summary>
    internal virtual IEnumerable<(string Sign, string Text)> Buttons => [];
    internal virtual void Closed() { }
}

/// <summary>Modal panels for a screen. The screen draws the stack last, offers it every key first and
/// holds still while <see cref="Any"/> is true.</summary>
internal sealed class OverlayStack(GameServices services)
{
    private readonly List<Overlay> _open = []; private double _age; private float _veil; private bool _focus;
    internal GameServices Services => services;
    internal bool Any => _open.Count > 0;
    internal Overlay? Top => _open.Count > 0 ? _open[^1] : null;

    internal void Push(Overlay overlay) { _open.Add(overlay); _age = 0; _focus = true; }
    internal void Pop() { if (_open.Count == 0) return; var top = _open[^1]; _open.RemoveAt(_open.Count - 1); top.Closed(); _age = 0; _focus = true; }
    internal void Clear() { while (Any) Pop(); }

    /// <summary>Returns true when the key has been dealt with. Escape closes the top panel; fullscreen works everywhere.</summary>
    internal bool KeyDown(Key key)
    {
        if (Top is { } top) { if (top.KeyDown(this, key)) return true; if (key == Key.Escape) { services.Audio.PlayUi(Audio.UiSound.Click); Pop(); return true; } }
        if (services.Keys.ActionFor(key) == GameAction.Fullscreen) { services.Settings.Fullscreen = !services.Settings.Fullscreen; services.App.ApplyDisplay(); if (!services.IsCapture) services.Settings.Save(); return true; }
        return Any;
    }

    /// <summary>Returns true when a panel is open, which then has the pad for itself.</summary>
    internal bool PadDown(PadPress press)
    {
        if (Top is not { } top) return false; if (top.PadDown(this, press) || Focus.Take(press) || press is not { Tap: false, Repeat: false, Button: PadButton.East or PadButton.Start }) return true;
        KeyDown(Key.Escape); return true;
    }

    /// <param name="menu">True when the screen underneath is itself a menu and wants arrow keys.</param>
    internal void Draw(double frameSeconds, bool menu = false)
    {
        Kit.KeyboardNavigation((menu || Any) && Top?.Listening != true); _age += frameSeconds; float target = Any ? 1 : 0; _veil += (target - _veil) * (float)Math.Min(1, frameSeconds * 14); if (_veil < .01f && !Any) { _veil = 0; return; }
        var screen = ImGui.GetIO().DisplaySize; if (Top is not { } top) { Canvas.Foreground.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.008f, .014f, .026f, .62f * _veil))); return; }
        ImGui.SetNextWindowPos(Vector2.Zero); ImGui.SetNextWindowSize(screen); if (_focus) { ImGui.SetNextWindowFocus(); _focus = false; }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0); ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.Begin("##overlay", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse); ImGui.PopStyleVar(3);
        var canvas = Canvas.Window; canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.008f, .014f, .026f, .62f * _veil)));
        var size = Vector2.Min(top.Size, screen - new Vector2(32, 32)); float rise = (float)Math.Pow(1 - Math.Clamp(_age / .16, 0, 1), 2) * 14; var min = Canvas.Snap((screen - size) / 2 + new Vector2(0, rise)); var max = min + size;
        canvas.Gradient(min, max, new(.058f, .088f, .135f, .97f), new(.032f, .048f, .08f, .98f), 8); canvas.Outline(min, max, Theme.Color(Theme.Line), 8); canvas.Fill(min + new Vector2(24, 0), min + new Vector2(64, 2), Theme.Color(Theme.Accent));
        canvas.Text(Fonts.Number, min + new Vector2(24, 33), top.Title, Theme.Color(Theme.Text), new(0, .5f)); canvas.Rule(new(min.X + 24, min.Y + 58), size.X - 48, Theme.Color(Theme.Line));
        ImGui.PushID(_open.Count); ImGui.PushID(top.GetType().Name); Focus.Scope($"{top.GetType().Name}{_open.Count}", true);
        if (Focus.Shown) DrawButtons(top, canvas, min + new Vector2(size.X - 24, 33), size.X - 70 - Fonts.Number.Width(top.Title));
        else if (top.CloseButton) { if (Kit.Hit("close", new(max.X - 50, min.Y + 17), new(32, 32), out _, out float glow, "Close (Esc)")) { Pop(); ImGui.PopID(); ImGui.PopID(); ImGui.End(); return; } Icons.Draw(canvas, Icon.Close, new(max.X - 34, min.Y + 33), 7, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)), 1.6f); }
        top.Draw(this, canvas, min + new Vector2(24, 76), size - new Vector2(48, 100)); ImGui.PopID(); ImGui.PopID(); ImGui.End();
    }
    /// <summary>What the pad does here, where the cross to close it would be. The rarest come last and are left out first.</summary>
    private static void DrawButtons(Overlay top, Canvas canvas, Vector2 at, float room)
    {
        var all = new List<(string, string)> { (PadGlyphs.Of(PadButton.South), "Choose") }; if (top.HasBack) all.Insert(0, (PadGlyphs.Of(PadButton.East), "Back")); if (Focus.CanScroll) all.Add((PadGlyphs.View(StickWay.Along), "Scroll"));
        all.AddRange(top.Buttons); while (all.Count > 1 && PadBar.Width(all) > room) all.RemoveAt(all.Count - 1);
        all.Reverse(); PadBar.Draw(canvas, at, all, 1, false);
    }
}

/// <summary>Asks before something that cannot be undone.</summary>
internal sealed class ConfirmOverlay(string title, string text, string action, Action confirmed) : Overlay
{
    internal override string Title => title;
    internal override Vector2 Size => new(460, 176 + Fonts.Body.Wrap(text, 412).Count * 20);
    internal override bool CloseButton => false;
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var lines = Fonts.Body.Wrap(text, size.X); for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Body, min + new Vector2(0, 4 + i * 20), lines[i], Theme.Color(Theme.Text));
        ImGui.SetCursorScreenPos(new(min.X + size.X - 260, min.Y + size.Y - 36)); if (Kit.Button("Cancel", new(120, 36))) stack.Pop();
        ImGui.SetCursorScreenPos(new(min.X + size.X - 130, min.Y + size.Y - 36)); if (Kit.Button(action, new(130, 36), ButtonKind.Danger)) { stack.Pop(); confirmed(); }
    }
}
