using System;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Ui;
using ImGuiNET;

namespace Game.Client.Screens;

// The page for a gamepad: what its buttons do, how the sticks feel, and which button is for what.
internal sealed partial class SettingsOverlay
{
    private static readonly PadPage[] Shown = [PadPage.Cockpit, PadPage.CockpitLeft, PadPage.CockpitRight, PadPage.Map, PadPage.Hangar, PadPage.HangarLeft, PadPage.Menus];
    private int _picture; private GameAction? _giving; private string? _answer; private bool _refused;

    internal override (string Sign, string Text)[] Buttons => _giving is not null ? [] : [(PadGlyphs.Of(PadButton.LeftBumper) + PadGlyphs.Of(PadButton.RightBumper), "Pages")];
    internal override bool PadDown(OverlayStack stack, PadPress press)
    {
        if (_binding is not null) { if (press is { Button: PadButton.East, Tap: false }) _binding = null; return true; }
        if (_giving is not { } action) return false;
        if (press.Repeat || press.Stick || press.Tap || press.Button is PadButton.LeftBumper or PadButton.RightBumper) return true;
        if (press.Chord == new PadChord(PadButton.East)) { _giving = null; _answer = null; return true; }
        var before = PadMap.Actions.Where(a => a.Action != action && a.Default is not null).ToDictionary(a => a.Action, a => services.Pad.Map[a.Action]);
        if (!services.Pad.Map.Bind(action, press.Chord))
        { _refused = true; _answer = $"{press.Chord.Sign()} always does the same thing here. Try another, or keep the old one with {PadGlyphs.Of(PadButton.East)}"; services.Audio.PlayUi(Audio.UiSound.Error); return true; }
        _giving = null; _refused = false; string moved = string.Join(", ", before.Where(b => services.Pad.Map[b.Key] != b.Value).Select(b => $"{PadLegend.Short(b.Key)} has moved to {services.Pad.Map[b.Key]!.Value.Sign()}")); _answer = moved.Length > 0 ? moved : null; services.Audio.PlayUi(Audio.UiSound.Confirm); return true;
    }

    private void DrawPad(Canvas canvas, Vector2 min, Vector2 size)
    {
        var s = services.Settings; var pad = services.Pad; const float footer = 44, control = 250; ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("pad", new(size.X + 12, size.Y - footer)); ImGui.PopStyleVar(); Focus.Region(); var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float y = origin.Y, x = origin.X, width = size.X;
        ImGui.SetCursorScreenPos(new(x, y)); _picture = Kit.Segmented("picture", Shown.Select(PadPicture.Name).ToArray(), _picture, width, 28); y += 40;
        PadPicture.Draw(list, new(x, y), width, pad, Shown[_picture]); y += PadPicture.Height + 16;

        void Row(string name, string about, Action draw)
        {
            list.Text(Fonts.Strong, new(x, y + 12), name, Theme.Color(Theme.Text), new(0, .5f)); if (about.Length > 0) list.Text(Fonts.Small, new(x, y + 31), about, Theme.Color(Theme.Dim), new(0, .5f));
            ImGui.SetCursorScreenPos(new(x + width - control, y + 2)); draw(); y += about.Length > 0 ? 54 : 42; list.Rule(new(x, y - 7), width, Theme.Color(Theme.Line, .5f));
        }
        void Switch(string name, string about, bool value, Action<bool> set) => Row(name, about, () => { ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(control - 40, 1)); if (Kit.Toggle(name, ref value)) set(value); });
        void Slider(string name, string about, float value, float from, float to, Func<float, string> say, float step, Action<float> set) =>
            Row(name, about, () => { if (Kit.Slider(name, ref value, from, to, control, say, step)) set(value); });
        Kit.Caption(list, new(x, y + 6), width, "Sticks"); y += 28;
        Row("Sideways on the flying stick", s.PadRollFirst ? $"Rolls. With {PadGlyphs.Of(PadButton.LeftBumper)} it turns" : $"Turns. With {PadGlyphs.Of(PadButton.LeftBumper)} it rolls",
            () => { int now = s.PadRollFirst ? 1 : 0, next = Kit.Segmented("sideways", ["Turns", "Rolls"], now, control); if (next != now) s.PadRollFirst = next == 1; });
        Switch("Pull back to climb", "As in an aeroplane. Turned off, up is up", !s.PadInvertPitch, v => s.PadInvertPitch = !v);
        Switch("Swap the sticks", "Fly with the right one and look around with the left one", s.PadSwapSticks, v => { s.PadSwapSticks = v; PadGlyphs.Swapped = v; });
        Switch("Invert the camera", "Up looks down", s.PadInvertCamera, v => s.PadInvertCamera = v);
        Slider("Camera speed", "How fast the view turns at a full push", s.PadCameraSpeed, .3f, 3, v => $"{v:0.0}×", .1f, v => s.PadCameraSpeed = v);
        Slider("Fine around the middle", "More makes small pushes gentler; a full push stays a full push", s.PadCurve, 1, 3, v => $"{v:0.0}", .1f, v => s.PadCurve = v);
        Slider("Dead zone", "More if something drifts while nobody touches the pad", s.PadDeadZone, .02f, .4f, v => $"{v * 100:0}%", .02f, v => s.PadDeadZone = v);
        y += 6; float half = (width - 40) / 2, top = y, low = y;
        foreach (var (title, column, which) in new (string, int, Func<PadActionInfo, bool>)[]
            { ("In flight", 0, a => a.Place != PadPlace.Hangar && a.Default!.Value.Layer == PadLayer.None), ("With a shoulder", 1, a => a.Place != PadPlace.Hangar && a.Default!.Value.Layer != PadLayer.None), ("In the hangar", 0, a => a.Place == PadPlace.Hangar) })
        {
            float left = x + column * (half + 40), at = column == 0 && title != "In flight" ? low : top; Kit.Caption(list, new(left, at + 6), half, title); at += 26;
            foreach (var a in PadMap.Actions.Where(a => a.Default is not null).Where(which))
            {
                bool listening = _giving == a.Action; list.Text(Fonts.Small, new(left, at + 12), a.Action == GameAction.HangarSymmetry ? "Symmetry" : KeyMap.Actions.First(k => k.Action == a.Action).Name, Theme.Color(Theme.Text), new(0, .5f)); ImGui.SetCursorScreenPos(new(left + half - 96, at));
                if (Kit.Button((listening ? "Press it" : pad.Map[a.Action]!.Value.Sign(a.Hold)) + "##" + a.Action, new(96, 25), listening ? ButtonKind.Primary : ButtonKind.Normal, pad.Deck.Connected) && _giving is null) { _giving = a.Action; _answer = null; _refused = false; }
                at += 28;
            }
            if (column == 0) low = at + 10; else low = Math.Max(low, at);
        }
        ImGui.SetCursorScreenPos(origin); ImGui.Dummy(new(1, low - origin.Y)); ImGui.EndChild();

        string state = pad.Deck.Connected ? pad.Deck.Name ?? "Gamepad" : pad.Deck.Strangers.FirstOrDefault() is { } odd ? $"{odd} is connected, but nobody knows which of its buttons is which" : "No gamepad is connected";
        string note = _answer ?? (_giving is { } g ? $"Press the new button for \"{PadLegend.Short(g)}\", with or without a shoulder. {PadGlyphs.Of(PadButton.East)} keeps the old one" : state); float bottom = min.Y + size.Y;
        canvas.Text(Fonts.Small, new(min.X, bottom - 16), Fonts.Small.Fit(note, size.X - 170), Theme.Color(_refused ? Theme.Warning : _giving is not null || _answer is not null ? Theme.Accent : Theme.Dim), new(0, .5f));
        ImGui.SetCursorScreenPos(new(min.X + size.X - 150, bottom - 32)); if (Kit.Button("Reset all buttons", new(150, 32), enabled: s.PadBindings.Count > 0)) { pad.Map.Reset(); _answer = null; }
    }
    /// <summary>For pictures of the page.</summary>
    internal void Give(GameAction action) => _giving = action;
}
