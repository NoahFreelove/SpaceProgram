using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Flight;
using Game.Client.Ui;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens;

/// <summary>Player preferences. Changes apply at once and are stored when the panel closes.</summary>
internal sealed partial class SettingsOverlay(GameServices services) : Overlay
{
    internal enum Page { Sound, Display, Flight, Keys, Pad }
    private static readonly string[] Pages = ["Sound", "Display", "Flight", "Keys", "Gamepad"], Qualities = ["Auto", "Low", "Medium", "High"], Amounts = ["Full", "Calm", "Bare"], ScaleNames = ["80%", "90%", "100%", "115%", "130%", "150%"];
    private static readonly float[] Scales = [.8f, .9f, 1, 1.15f, 1.3f, 1.5f];
    private GameAction? _binding; private double _settled;
    internal Page Current { get; set; }

    internal override string Title => "Settings";
    internal override Vector2 Size => new(820, 700);
    internal override bool Listening => _binding is not null || _giving is not null || ImGui.GetTime() < _settled;
    internal override void Closed() { if (!services.IsCapture) services.Settings.Save(); }

    internal override bool KeyDown(OverlayStack stack, Key key)
    {
        if (_binding is not { } action) return false;
        if (key != Key.Escape) services.Keys.Bind(action, key);
        // The same press must not also activate the button that is still focused.
        _binding = null; _settled = ImGui.GetTime() + .25; return true;
    }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min); int page = Kit.Segmented("page", Pages, (int)Current, size.X, 34, true); if (page != (int)Current) { Current = (Page)page; _binding = _giving = null; _answer = null; }
        min.Y += 58; size.Y -= 58; if (Current == Page.Keys) { DrawKeys(canvas, min, size); return; } if (Current == Page.Pad) { DrawPad(canvas, min, size); return; }
        var s = services.Settings; float y = min.Y; const float control = 280;
        void Row(string name, string about, Action draw)
        {
            canvas.Text(Fonts.Strong, new(min.X, y + 13), name, Theme.Color(Theme.Text), new(0, .5f)); if (about.Length > 0) canvas.Text(Fonts.Small, new(min.X, y + 34), about, Theme.Color(Theme.Dim), new(0, .5f));
            ImGui.SetCursorScreenPos(new(min.X + size.X - control, y + 2)); draw(); y += about.Length > 0 ? 64 : 52; canvas.Rule(new(min.X, y - 10), size.X, Theme.Color(Theme.Line, .5f));
        }
        void Volume(string name, string about, float value, Action<float> set) => Row(name, about, () => { if (Kit.Slider(name, ref value, 0, 1, control)) set(value); });
        void Switch(string name, string about, bool value, Action<bool> set) => Row(name, about, () => { ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(control - 40, 1)); if (Kit.Toggle(name, ref value)) set(value); });
        switch (Current)
        {
            case Page.Sound:
                Volume("Overall", "", s.MasterVolume, v => s.MasterVolume = v); Volume("Music", "", s.MusicVolume, v => s.MusicVolume = v); Volume("Effects", "Engines, staging and wind", s.EffectsVolume, v => s.EffectsVolume = v); Volume("Voices", "Radio and mission control", s.VoiceVolume, v => s.VoiceVolume = v);
                Volume("Interface", "Clicks, confirmations and notices", s.UiVolume, v => s.UiVolume = v);
                canvas.Text(Fonts.Small, new(min.X, y + 4),
                    services.Audio.Looking ? $"{services.Audio.State}. Sound comes back by itself as soon as there is one to play on."
                    : services.Audio.Broken ? $"{services.Audio.State}. The game goes on without; start it again to try once more."
                    : $"Device: {services.Audio.State}",
                    Theme.Color(services.Audio.Broken ? Theme.Warning : Theme.Dim));
                break;
            case Page.Display:
                Row("Interface size", "Text and instruments; the picture is unaffected", () => { int now = Nearest(s.UiScaleForNow ?? s.UiScale), next = Kit.Segmented("scale", ScaleNames, now, control); if (next != now) { s.UiScale = Scales[next]; s.UiScaleForNow = null; } });
                Row("Graphics quality", services.Renderer?.DeviceName ?? "", () => { var picked = (GraphicsQuality)Kit.Segmented("quality", Qualities, (int)s.Graphics, control); if (picked != s.Graphics) { s.Graphics = picked; services.App.ApplyDisplay(); } });
                Switch("Fullscreen", Focus.Shown ? "Without a frame around it" : $"Also {services.Keys.NameOf(GameAction.Fullscreen)} at any time", s.Fullscreen, v => { s.Fullscreen = v; services.App.ApplyDisplay(); }); Switch("Vertical sync", "Prevents tearing; turn off for the lowest delay", s.VSync, v => { s.VSync = v; services.App.ApplyDisplay(); }); break;
            case Page.Flight:
                Row("Instruments", s.Instruments switch { HowMuch.Full => "Everything, all of the time", HowMuch.Calm => "What this part of the flight needs; the rest waits at the edge", _ => "Only what flies the craft, and what cannot wait" },
                    () => { var picked = (HowMuch)Kit.Segmented("instruments", Amounts, (int)s.Instruments, control); if (picked != s.Instruments) s.Instruments = picked; });
                if (s.PinnedInstruments.Count > 0) Row("Pinned instruments", s.PinnedInstruments.Count == 1 ? "One is kept open" : $"{s.PinnedInstruments.Count} are kept open", () => { ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(control - 100, 0)); if (Kit.Button("Unpin", new(100, 32))) s.PinnedInstruments.Clear(); });
                Row("Camera speed", "How far the view turns with the mouse; a gamepad has its own", () => { float v = s.CameraSensitivity; if (Kit.Slider("camera", ref v, .2f, 3, control, x => $"{x:0.0}×", .1f)) s.CameraSensitivity = v; }); Switch("Invert vertical camera", "", s.InvertCameraY, v => s.InvertCameraY = v);
                Row("Camera shake", "When something large strikes nearby; zero keeps the picture still", () => { float v = s.CameraShake; if (Kit.Slider("shake", ref v, 0, 1, control, x => $"{x * 100:0}%")) s.CameraShake = v; });
                Row("Bright flashes", "Turn down if sudden light is hard on your eyes", () => { float v = s.BrightFlashes; if (Kit.Slider("flashes", ref v, 0, 1, control, x => $"{x * 100:0}%")) s.BrightFlashes = v; });
                Switch("Flight coaching", "Short hints that appear until you have done what they teach", s.ShowHints, v => s.ShowHints = v);
                Switch("Guide marks", "Pink marks on the ball and the throttle that lead to orbit and down to a landing", s.GuideMarks, v => s.GuideMarks = v);
                Row("Start coaching over", s.LearnedHints.Count == 0 ? "No hints learned yet" : $"{s.LearnedHints.Count} learned so far", () => { ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(control - 100, 0)); if (Kit.Button("Reset", new(100, 32), enabled: s.LearnedHints.Count > 0)) s.LearnedHints.Clear(); }); break;
        }
    }
    internal static int Nearest(float scale) => Enumerable.Range(0, Scales.Length).MinBy(i => Math.Abs(Scales[i] - scale));

    private void DrawKeys(Canvas canvas, Vector2 min, Vector2 size)
    {
        const float footer = 44, line = 27; ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("keys", new(size.X + 12, size.Y - footer)); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float width = (size.X - 40) / 2; bool quiet = Listening; float lowest = 0;
        foreach (var (groups, column) in Columns())
        {
            float x = origin.X + column * (width + 40), y = origin.Y;
            foreach (var group in groups)
            {
                Kit.Caption(list, new(x, y + 6), width, group.Key); y += 26;
                foreach (var a in group)
                {
                    bool listening = _binding == a.Action; var clash = services.Keys.ConflictsWith(a.Action); list.Text(Fonts.Small, new(x, y + 12), a.Name, Theme.Color(clash.Count > 0 ? Theme.Warning : Theme.Text), new(0, .5f)); ImGui.SetCursorScreenPos(new(x + width - 108, y));
                    string? tip = clash.Count > 0 ? $"Also used for: {string.Join(", ", clash.Select(c => c.Name))}" : null; if (Kit.Button((listening ? "Press a key" : services.Keys.KeyName(a.Action)) + "##" + a.Action, new(108, 24), listening ? ButtonKind.Primary : ButtonKind.Normal, tip: tip) && !quiet) _binding = a.Action;
                    if (clash.Count > 0) Icons.Draw(list, Icon.Warning, new(x + width - 122, y + 12), 7, Theme.Color(Theme.Warning), 1.5f); y += line;
                }
                y += 8;
            }
            lowest = Math.Max(lowest, y - origin.Y);
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(0, lowest)); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
        string note = _binding is not null ? $"Press the new key, or {services.Keys.Say("Escape", Engine.Platform.PadButton.East)} to keep the old one" : services.Keys.HasConflicts ? "Some keys are used twice. Only one of the two will do anything." : Focus.Shown ? "Choose a key, then press the new one on the keyboard" : "Click a key to change it"; float bottom = min.Y + size.Y;
        canvas.Text(Fonts.Small, new(min.X, bottom - 16), note, Theme.Color(_binding is not null ? Theme.Accent : services.Keys.HasConflicts ? Theme.Warning : Theme.Dim), new(0, .5f)); ImGui.SetCursorScreenPos(new(min.X + size.X - 140, bottom - 32)); if (Kit.Button("Reset all keys", new(140, 32), enabled: services.Settings.Bindings.Count > 0)) services.Keys.Reset();
    }
    /// <summary>Key groups split over two columns in their authored order.</summary>
    internal static IEnumerable<(IGrouping<string, ActionInfo>[] Groups, int Column)> Columns() { var groups = KeyMap.Actions.GroupBy(a => a.Group).ToArray(); int half = (groups.Length + 1) / 2; yield return (groups[..half], 0); yield return (groups[half..], 1); }
    internal void Listen(GameAction action) => _binding = action;
}
