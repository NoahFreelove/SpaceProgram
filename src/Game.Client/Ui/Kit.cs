using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Game.Client.Audio;
using ImGuiNET;

namespace Game.Client.Ui;

internal enum ButtonKind { Normal, Primary, Quiet, Danger }
internal enum LampState { Off, On, Caution, Alert }

/// <summary>The game's widgets. Panels are placed explicitly in design units; controls flow at
/// the ImGui cursor inside them, so ordinary ImGui layout calls keep working between them.</summary>
internal static class Kit
{
    private static readonly Dictionary<uint, float> Glow = [];
    /// <summary>Set once by the application; widgets click and tick through it.</summary>
    internal static Action<UiSound>? Sound { get; set; }
    /// <summary>Where each control was drawn last, by id or label. Null unless a scripted run wants to press them by name.</summary>
    internal static Dictionary<string, (Vector2 Min, Vector2 Size)>? Seen { get; set; }
    /// <summary>Every pane of glass this frame and what drew it. Null unless a test wants to know what covers what.</summary>
    internal static List<(string Name, Vector2 Min, Vector2 Max)>? Laid { get; set; }
    /// <summary>A pane that has stepped back covers nothing.</summary>
    internal static void Lay(string name, Vector2 min, Vector2 max) { if (Theme.Strength > .5f) Laid?.Add((name, min, max)); }
    private static void Note(string name, Vector2 min, Vector2 size) { if (Seen is { } seen) seen[name] = (min, size); }

    internal static bool Inside(Vector2 p, Vector2 min, Vector2 max) => p.X >= min.X && p.Y >= min.Y && p.X < max.X && p.Y < max.Y;

    // ---- panels ---------------------------------------------------------

    private const ImGuiWindowFlags Fixed = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing;

    /// <summary>Opens a glass panel. Always pair with <see cref="EndPanel"/>.</summary>
    /// <param name="pivot">Which corner of the panel <paramref name="position"/> names: (0,0) top-left, (1,1) bottom-right.</param>
    internal static Canvas BeginPanel(string id, Vector2 position, Vector2 size, string? title = null, Vector2 pivot = default, bool scroll = false, bool front = false, float opacity = 1)
    {
        var min = Canvas.Snap(position - size * pivot); Dim(GiveWay.Strength(id, min, size));
        ImGui.SetNextWindowPos(min); ImGui.SetNextWindowSize(size);
        var flags = scroll ? Fixed & ~(ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse) : Fixed | ImGuiWindowFlags.NoScrollWithMouse;
        if (front) flags &= ~ImGuiWindowFlags.NoBringToFrontOnFocus;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0); ImGui.Begin("##" + id, flags); ImGui.PopStyleVar();
        var canvas = Canvas.Window; Glass(canvas, min, min + size, opacity, name: id);
        if (title is not null)
        {
            Caption(canvas, min + new Vector2(Theme.Padding, 11), size.X - Theme.Padding * 2, title);
            ImGui.SetCursorPos(new(Theme.Padding, 34));
        }
        return canvas;
    }
    internal static void EndPanel() { ImGui.End(); ImGui.PopStyleVar(); Theme.Strength = 1; }
    /// <summary>For something on its way in or out: how much of the next panel is there.</summary>
    internal static float Faded { get; set; } = 1;
    private static void Dim(float strength) { strength *= Faded; Theme.Strength = strength; ImGui.PushStyleVar(ImGuiStyleVar.Alpha, strength); }

    /// <summary>An invisible window: catches the mouse over free-form instruments. Pair with <see cref="EndPanel"/>.</summary>
    internal static Canvas BeginArea(string id, Vector2 min, Vector2 size)
    {
        Dim(GiveWay.Strength(id, min, size));
        ImGui.SetNextWindowPos(min); ImGui.SetNextWindowSize(size); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.Begin("##" + id, Fixed | ImGuiWindowFlags.NoScrollWithMouse); ImGui.PopStyleVar(2); Lay(id, min, min + size); return Canvas.Window;
    }

    internal static void Glass(Canvas canvas, Vector2 min, Vector2 max, float opacity = 1, float rounding = Theme.Rounding, string name = "")
    {
        Lay(name, min, max);
        canvas.Gradient(min, max, new Vector4(.05f, .078f, .122f, .82f * opacity), new Vector4(.026f, .04f, .068f, .88f * opacity), rounding);
        canvas.Outline(min, max, Theme.Color(Theme.Line, opacity), rounding);
    }

    /// <summary>A label with a rule running out to the right edge.</summary>
    internal static void Caption(Canvas canvas, Vector2 at, float width, string title, Vector4? color = null)
    {
        float end = canvas.Label(at, title, Theme.Color(color ?? Theme.Dim)); float y = at.Y + Fonts.Label.CapHeight / 2;
        if (at.X + width - end > 14) canvas.Rule(new(end + 10, y), at.X + width - end - 10, Theme.Color(Theme.Line));
    }

    /// <summary>Label left, value right on one row; returns the next row's top.</summary>
    internal static float Row(Canvas canvas, Vector2 at, float width, string label, string value, Vector4? color = null, UiFont? font = null)
    {
        font ??= Fonts.Strong; canvas.Text(Fonts.Small, at + new Vector2(0, 8), label, Theme.Color(Theme.Dim), new(0, .5f));
        canvas.Text(font, at + new Vector2(width, 8), value, Theme.Color(color ?? Theme.Text), new(1, .5f)); return at.Y + 20;
    }

    // ---- controls -------------------------------------------------------

    /// <summary>Eased 0..1 highlight for a hovered item.</summary>
    internal static float Hover(bool hot) => Ease(ImGui.GetItemID(), hot);
    internal static float Ease(uint id, bool on)
    {
        float value = Glow.GetValueOrDefault(id), target = on ? 1 : 0;
        value += (target - value) * Math.Min(1, ImGui.GetIO().DeltaTime * 16); if (Math.Abs(value - target) < .01f) value = target;
        if (value == 0) Glow.Remove(id); else Glow[id] = value;
        return value;
    }

    /// <summary>An invisible clickable region; draw whatever belongs there afterwards.</summary>
    /// <param name="minor">Something to read or a tab, and not what anybody comes here for.</param>
    /// <param name="slides">Left and right change it, which <see cref="Focus.Slide"/> tells.</param>
    internal static bool Hit(string id, Vector2 min, Vector2 size, out bool hovered, out float glow, string? tip = null, bool minor = false, bool slides = false)
    {
        Note(id, min, size); ImGui.SetCursorScreenPos(min); bool clicked = ImGui.InvisibleButton(id, size); hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var focus = Focus.Item(id, ImGui.GetItemID(), min, size, slides: slides, tip: tip, minor: minor); hovered |= focus.On; clicked |= focus.Pressed;
        glow = Hover(hovered || ImGui.IsItemFocused() && NavigationVisible); if (clicked) Sound?.Invoke(UiSound.Click);
        if (tip is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) Tooltip(tip);
        return clicked;
    }
    /// <summary>One of a list whose details stand beside it. A pad picks by moving, and its button goes on to what can be done with it.</summary>
    internal static bool Pick(string id, Vector2 min, Vector2 size, out float glow)
    {
        bool clicked = Hit(id, min, size, out bool over, out glow); if (!Focus.On) return clicked;
        if (clicked) Focus.WantMain(); return over;
    }
    /// <summary>Something to look at rather than to press: true while the pointer or the pad rests on it.</summary>
    internal static bool Look(string id, Vector2 min, Vector2 size) =>
        Focus.Item(id, ImGui.GetID(id), min, size, minor: true).On | Inside(ImGui.GetIO().MousePos, min, min + size);
    private static bool NavigationVisible => (ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.NavEnableKeyboard) != 0;
    /// <summary>Arrow keys and Enter move through buttons. Only for menus: in flight those keys fly.</summary>
    internal static void KeyboardNavigation(bool on)
    { on &= !Focus.Shown; var io = ImGui.GetIO(); if (on) io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard; else if (NavigationVisible) { io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard; ImGui.SetWindowFocus(null); } }

    internal static bool Button(string label, Vector2 size = default, ButtonKind kind = ButtonKind.Normal, bool enabled = true, string? tip = null, Icon? icon = null)
    {
        int hash = label.IndexOf("##", StringComparison.Ordinal); string text = hash < 0 ? label : label[..hash];
        float textWidth = Fonts.Strong.Width(text) + (icon is null ? 0 : text.Length == 0 ? 14 : 22);
        if (size.X <= 0) size.X = textWidth + 28; if (size.Y <= 0) size.Y = 32;
        var min = ImGui.GetCursorScreenPos(); bool clicked;
        Note(text, min, size); ImGui.BeginDisabled(!enabled); clicked = ImGui.InvisibleButton(label, size); ImGui.EndDisabled();
        bool hovered = enabled && ImGui.IsItemHovered(), held = hovered && ImGui.IsMouseDown(ImGuiMouseButton.Left); float glow = Hover(hovered || enabled && NavigationVisible && ImGui.IsItemFocused());
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var focus = Focus.Item(text, ImGui.GetItemID(), min, size, enabled, kind == ButtonKind.Primary, tip: tip); clicked |= focus.Pressed; if (focus.On && enabled) glow = 1;
        if (clicked) Sound?.Invoke(kind == ButtonKind.Primary ? UiSound.Confirm : UiSound.Click);
        if (tip is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort | ImGuiHoveredFlags.AllowWhenDisabled)) Tooltip(tip);
        var canvas = Canvas.Window; var max = min + size; float opacity = enabled ? 1 : .4f;
        Vector4 ink = Theme.Text;
        if (kind == ButtonKind.Primary)
        {
            var top = Theme.Mix(new(1, .69f, .31f, 1), new(1, .77f, .45f, 1), glow); var low = Theme.Mix(new(.93f, .57f, .18f, 1), new(1, .67f, .3f, 1), glow);
            canvas.Gradient(min, max, (held ? low : top) with { W = opacity }, low with { W = opacity }, 4); ink = new(.09f, .06f, .03f, 1);
        }
        else if (kind == ButtonKind.Quiet) { if (glow > 0) canvas.Fill(min, max, Theme.Color(Theme.Raised, glow * .8f), 4); ink = Theme.Mix(Theme.Dim, Theme.Text, glow); }
        else
        {
            var edge = kind == ButtonKind.Danger ? Theme.Danger : Theme.Accent;
            canvas.Gradient(min, max, Theme.Mix(new(.115f, .16f, .222f, .95f), new(.17f, .23f, .31f, 1), glow) * new Vector4(1, 1, 1, opacity), Theme.Mix(new(.075f, .108f, .158f, .95f), new(.12f, .17f, .235f, 1), glow) * new Vector4(1, 1, 1, opacity), 4);
            canvas.Outline(min, max, Theme.Color(Theme.Mix(Theme.Line, edge with { W = .85f }, glow), opacity), 4); if (kind == ButtonKind.Danger) ink = Theme.Mix(Theme.Danger, Theme.Text, glow * .5f);
        }
        float x = min.X + (size.X - textWidth) / 2; uint color = Theme.Color(ink, opacity); float middle = min.Y + size.Y / 2;
        if (icon is { } symbol) { Icons.Draw(canvas, symbol, new(x + 7, middle), 7, color); x += 22; }
        canvas.Text(Fonts.Strong, new(x, middle), text, color, new(0, .5f));
        return clicked && enabled;
    }

    /// <summary>Large left-aligned entry for title and pause menus.</summary>
    internal static bool MenuItem(string label, float width, string? detail = null, bool enabled = true, float height = 44)
    {
        var min = ImGui.GetCursorScreenPos(); Note(label, min, new(width, height)); ImGui.BeginDisabled(!enabled); bool clicked = ImGui.InvisibleButton(label, new(width, height)); ImGui.EndDisabled();
        bool hovered = enabled && ImGui.IsItemHovered(); float glow = Hover(hovered || enabled && NavigationVisible && ImGui.IsItemFocused());
        var focus = Focus.Item(label, ImGui.GetItemID(), min, new(width, height), enabled); clicked |= focus.Pressed; if (focus.On) glow = 1;
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); if (clicked) Sound?.Invoke(UiSound.Click);
        var canvas = Canvas.Window; float opacity = enabled ? 1 : .35f, middle = min.Y + height / 2;
        if (glow > 0) { canvas.Fill(min, min + new Vector2(width, height), Theme.Color(new(.5f, .7f, .9f, .09f), glow), 4); canvas.Fill(min + new Vector2(0, height * .5f * (1 - glow)), min + new Vector2(3, height * (1 - .5f * (1 - glow))), Theme.Color(Theme.Accent, glow), 1.5f); }
        canvas.Text(Fonts.Number, new(min.X + 16 + glow * 4, detail is null ? middle : middle - 8), label, Theme.Color(Theme.Mix(new(.84f, .89f, .94f, 1), Vector4.One, glow), opacity), new(0, .5f));
        if (detail is not null) canvas.Text(Fonts.Small, new(min.X + 16 + glow * 4, middle + 11), Fonts.Small.Fit(detail, width - 28), Theme.Color(Theme.Dim, opacity), new(0, .5f));
        return clicked && enabled;
    }

    internal static bool Toggle(string label, ref bool value, string? tip = null)
    {
        var min = ImGui.GetCursorScreenPos(); var size = new Vector2(40, 22); bool clicked = Hit(label, min, size, out _, out float glow, tip); if (clicked) value = !value;
        float on = Ease(ImGui.GetItemID() ^ 0x5bd1e995, value); var canvas = Canvas.Window;
        canvas.Fill(min, min + size, Theme.Color(Theme.Mix(new(.09f, .13f, .19f, 1), new(.62f, .41f, .16f, 1), on)), 11); canvas.Outline(min, min + size, Theme.Color(Theme.Mix(Theme.Line, Theme.Accent, Math.Max(glow, on) * .8f)), 11);
        canvas.Disc(min + new Vector2(11 + 18 * on, 11), 7, Theme.Color(Theme.Mix(Theme.Dim, new(1, .93f, .82f, 1), on))); return clicked;
    }

    /// <summary>Drag or click anywhere on the track; Ctrl-free precise steps with the wheel.</summary>
    internal static bool Slider(string id, ref float value, float min, float max, float width, Func<float, string>? format = null, float step = .05f)
    {
        var at = ImGui.GetCursorScreenPos(); const float height = 26, readout = 58; float track = width - readout;
        ImGui.InvisibleButton(id, new(track, height)); bool hovered = ImGui.IsItemHovered(), held = ImGui.IsItemActive(), changed = false; float before = value;
        bool moved = held; if (held) value = min + (max - min) * Math.Clamp((ImGui.GetIO().MousePos.X - at.X - 7) / (track - 14), 0, 1);
        if (hovered && ImGui.GetIO().MouseWheel is var wheel and not 0) { value += Math.Sign(wheel) * step; moved = true; }
        Note(id, at, new(track, height)); uint item = ImGui.GetItemID(); hovered |= Focus.Item(id, item, at, new(width, height), slides: true).On; if (Focus.Slide(item) is var slid and not 0) { value += slid * step; moved = true; }
        // Only a hand moves it to a step: what lies between two of them stays there for as long as nobody touches it.
        if (moved) value = Math.Clamp(MathF.Round(value / step) * step, min, max); changed = value != before;
        float glow = Hover(hovered || held), f = Math.Clamp((value - min) / (max - min), 0, 1), y = at.Y + height / 2, x = at.X + 7 + (track - 14) * f; var canvas = Canvas.Window;
        canvas.Fill(new(at.X, y - 2), new(at.X + track, y + 2), Theme.Color(new Vector4(.16f, .22f, .3f, 1)), 2); canvas.Fill(new(at.X, y - 2), new(x, y + 2), Theme.Color(Theme.Accent), 2);
        canvas.Disc(new(x, y), 6 + glow * 1.5f, Theme.Color(new Vector4(1, .9f, .76f, 1)));
        canvas.Text(Fonts.Strong, new(at.X + width, y), format?.Invoke(value) ?? (value * 100).ToString("0", CultureInfo.InvariantCulture) + "%", Theme.Color(Theme.Text), new(1, .5f)); return changed;
    }

    /// <summary>A line of text. With a pad it opens a keyboard on the screen.</summary>
    /// <param name="title">What is being asked for.</param>
    /// <param name="hint">Shown while it is empty.</param>
    /// <param name="ready">Puts the caret in it, for whoever has a keyboard.</param>
    internal static bool Field(string id, ref string text, uint most, float width, string title, string? hint = null, ImGuiInputTextFlags flags = 0, bool ready = false, float tall = 0)
    {
        if (ready && !Focus.Shown) ImGui.SetKeyboardFocusHere();
        var at = ImGui.GetCursorScreenPos(); ImGui.SetNextItemWidth(width);
        bool said = tall > 0 ? ImGui.InputTextMultiline(id, ref text, most, new(width, tall), flags) : hint is null ? ImGui.InputText(id, ref text, most, flags) : ImGui.InputTextWithHint(id, hint, ref text, most, flags);
        uint item = ImGui.GetItemID(); var size = new Vector2(width, tall > 0 ? tall : ImGui.GetItemRectSize().Y); Note(id, at, size);
        if (Focus.Item(id, item, at, size).Pressed) { Sound?.Invoke(UiSound.Click); Typing.Open(item, title, text, most); }
        if (Typing.Take(item) is not { } typed) return said;
        bool changed = typed != text; text = typed; return changed && (flags & ImGuiInputTextFlags.EnterReturnsTrue) == 0;
    }

    /// <summary>Joined choices, one selected. Returns the new index.</summary>
    /// <param name="tabs">They are pages, which the shoulder buttons of a pad turn.</param>
    internal static int Segmented(string id, IReadOnlyList<string> options, int selected, float width, float height = 30, bool tabs = false)
    {
        var at = ImGui.GetCursorScreenPos(); var canvas = Canvas.Window; float side = tabs && Focus.On ? 27 : 0, cell = (width - side * 2) / options.Count; ImGui.PushID(id);
        if (tabs && Focus.Tabs() is var by and not 0) { selected = (selected + by + options.Count) % options.Count; Sound?.Invoke(UiSound.Click); }
        canvas.Fill(at, at + new Vector2(width, height), Theme.Color(new Vector4(.045f, .068f, .105f, .95f)), 4);
        for (int i = 0; i < options.Count; i++)
        {
            var min = at + new Vector2(side + cell * i, 0); if (Hit(options[i], min, new(cell, height), out _, out float glow, minor: tabs || i != selected)) selected = i;
            float on = Ease(ImGui.GetItemID() ^ 0x5bd1e995, i == selected);
            if (on > 0 || glow > 0) canvas.Fill(min + new Vector2(2, 2), min + new Vector2(cell - 2, height - 2), Theme.Color(Theme.Mix(new(.15f, .21f, .29f, glow), new(.2f, .27f, .36f, 1), on)), 3);
            if (on > 0) canvas.Fill(min + new Vector2(cell / 2 - 10 * on, height - 4), min + new Vector2(cell / 2 + 10 * on, height - 2), Theme.Color(Theme.Accent, on));
            canvas.Text(Fonts.Strong, min + new Vector2(cell / 2, height / 2), options[i], Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, Math.Max(on, glow))), new(.5f, .5f));
        }
        if (tabs && Focus.On)
        {
            canvas.Text(Fonts.Small, at + new Vector2(5, height / 2), PadGlyphs.Of(Engine.Platform.PadButton.LeftBumper), Theme.Color(Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, at + new Vector2(width - 5, height / 2), PadGlyphs.Of(Engine.Platform.PadButton.RightBumper), Theme.Color(Theme.Text), new(1, .5f));
        }
        canvas.Outline(at, at + new Vector2(width, height), Theme.Color(Theme.Line), 4); ImGui.PopID(); ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(width, height)); return selected;
    }

    internal static float KeyCapWidth(string key) => key.AsSpan().ContainsAnyInRange(PadGlyphs.First, PadGlyphs.Last) ? Fonts.Body.Width(key) : Math.Max(22, Fonts.Small.Width(key) + 12);
    /// <summary>A keyboard key cap; returns its width so hints can flow around it.</summary>
    internal static float KeyCap(Canvas canvas, Vector2 leftMiddle, string key)
    {
        // What is on a pad brings its own shape.
        if (key.AsSpan().ContainsAnyInRange(PadGlyphs.First, PadGlyphs.Last)) return canvas.Text(Fonts.Body, leftMiddle, key, Theme.Color(Theme.Text), new(0, .5f)) - leftMiddle.X;
        float width = Math.Max(22, Fonts.Small.Width(key) + 12); var min = leftMiddle - new Vector2(0, 11); var max = min + new Vector2(width, 22);
        canvas.Fill(min, max, Theme.Color(new Vector4(.02f, .03f, .05f, .9f)), 4); canvas.Gradient(min, max - new Vector2(0, 2), new(.22f, .29f, .38f, 1), new(.15f, .2f, .275f, 1), 4); canvas.Outline(min, max, Theme.Color(Theme.Line), 4);
        canvas.Text(Fonts.Small, (min + max) / 2 - new Vector2(0, 1), key, Theme.Color(Theme.Text), new(.5f, .5f)); return width;
    }

    // ---- instruments ----------------------------------------------------

    /// <summary>Horizontal bar split into cells, filling from the left.</summary>
    internal static void SegmentedBar(Canvas canvas, Vector2 min, Vector2 size, double fraction, Vector4 color, int segments = 0)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0; var max = min + size; canvas.Fill(min, max, Theme.Color(new Vector4(.45f, .6f, .75f, .13f)), 1.5f);
        if (fraction > 0) canvas.Fill(min, new(min.X + Math.Max(2, size.X * (float)fraction), max.Y), Theme.Color(color), 1.5f);
        for (int i = 1; i < segments; i++) { float x = min.X + size.X * i / segments; canvas.Fill(new(x - .75f, min.Y), new(x + .75f, max.Y), Theme.Color(new Vector4(.03f, .045f, .075f, 1))); }
    }

    /// <summary>Dial gauge along an arc. Angles in radians, clockwise from the right; it fills from <paramref name="from"/>.</summary>
    internal static void Gauge(Canvas canvas, Vector2 center, float radius, float from, float to, double fraction, Vector4 color, float thickness = 6, int ticks = 0)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0; canvas.Arc(center, radius, from, to, Theme.Color(new Vector4(.45f, .6f, .75f, .16f)), thickness);
        if (fraction > .002) canvas.Arc(center, radius, from, from + (to - from) * (float)fraction, Theme.Color(color), thickness);
        for (int i = 0; i <= ticks && ticks > 0; i++)
        { float a = from + (to - from) * i / ticks; var d = new Vector2(MathF.Cos(a), MathF.Sin(a)); canvas.Line(center + d * (radius + thickness / 2 + 1), center + d * (radius + thickness / 2 + (i % (ticks / 2) == 0 ? 6 : 4)), Theme.Color(Theme.Faint), 1); }
    }

    /// <summary>Vertical moving scale: the value stays at the centre line while graduations slide past.</summary>
    /// <param name="unitsPerPixel">Scale of the strip.</param><param name="major">Spacing of labelled marks.</param>
    internal static void Tape(Canvas canvas, Vector2 min, Vector2 size, double value, double unitsPerPixel, double major, int minors, bool ticksOnLeft, Func<double, string> label)
    {
        var max = min + size; float middle = min.Y + size.Y / 2; canvas.Clip(min, max); double minor = major / minors, span = size.Y / 2 * unitsPerPixel;
        for (double k = Math.Ceiling((value - span) / minor); k * minor <= value + span; k++)
        {
            double mark = k * minor; float y = middle - (float)((mark - value) / unitsPerPixel), fade = 1 - MathF.Pow(Math.Abs(y - middle) / (size.Y / 2), 3); bool big = Math.Abs(k % minors) < .5;
            float length = big ? 9 : 5, x = ticksOnLeft ? min.X : max.X - length; canvas.Rule(new(x, y), length, Theme.Color(big ? Theme.Dim : Theme.Faint, fade));
            if (big) canvas.Text(Fonts.Label, new(ticksOnLeft ? min.X + 13 : max.X - 13, y), label(mark), Theme.Color(Theme.Dim, fade), new(ticksOnLeft ? 0 : 1, .5f));
        }
        canvas.EndClip();
    }

    /// <summary>Annunciator tile: dark when off, lit when on.</summary>
    internal static void Lamp(Canvas canvas, Vector2 min, Vector2 size, string label, LampState state, float glow = 0)
    {
        var color = state switch { LampState.On => Theme.Good, LampState.Caution => Theme.Warning, LampState.Alert => Theme.Danger, _ => Theme.Faint }; var max = min + size; bool lit = state != LampState.Off;
        canvas.Fill(min, max, Theme.Color(color, lit ? .2f + glow * .1f : .07f + glow * .15f), 3); canvas.Outline(min, max, Theme.Color(color, lit ? .75f : .3f + glow * .4f), 3);
        canvas.Label((min + max) / 2, label, Theme.Color(lit ? Theme.Mix(color, Vector4.One, .25f) : Theme.Mix(Theme.Faint, Theme.Text, glow * .7f)), new(.5f, .5f));
    }

    // ---- floating help --------------------------------------------------

    internal static void Tooltip(string body, string? title = null)
    {
        if (Focus.Where is not { } on) { Tooltip(ImGui.GetIO().MousePos + new Vector2(16, 18), body, title); return; }
        // Beside whatever is in focus, where it hides the fewest other things that could be walked to.
        var (_, size) = Measure(body, title); var screen = ImGui.GetIO().DisplaySize; var max = on.Min + on.Size; float level = Math.Clamp(on.Min.Y, 6, Math.Max(6, screen.Y - 6 - size.Y)), best = float.PositiveInfinity; var at = Vector2.Zero;
        float along = Math.Clamp(on.Min.X, 6, Math.Max(6, screen.X - 6 - size.X));
        foreach (var spot in (ReadOnlySpan<Vector2>)[new(along, max.Y + 9), new(along, on.Min.Y - 9 - size.Y), new(max.X + 12, level), new(on.Min.X - 12 - size.X, level)])
        {
            float cost = spot.X < 5 || spot.Y < 5 || spot.X + size.X > screen.X - 5 || spot.Y + size.Y > screen.Y - 5 ? 1000 : 0;
            foreach (var s in Focus.Spots) if (s.Id != Focus.Current && s.Min.X < spot.X + size.X && s.Max.X > spot.X && s.Min.Y < spot.Y + size.Y && s.Max.Y > spot.Y) cost++;
            if (cost < best) (best, at) = (cost, spot);
        }
        Tooltip(at, body, title);
    }
    private static (IReadOnlyList<string> Lines, Vector2 Size) Measure(string body, string? title)
    {
        var lines = Fonts.Small.Wrap(body, 260); float width = title is null ? 0 : Fonts.Strong.Width(title); foreach (string line in lines) width = Math.Max(width, Fonts.Small.Width(line));
        return (lines, new(width + 22, lines.Count * 17 + 13 + (title is null ? 0 : 20)));
    }
    /// <summary>Help beside something round that it must not hide any part of, always on the same side while there is room for it there.</summary>
    internal static void TooltipBeside(Vector2 middle, float radius, string body, string? title = null)
    {
        var (_, size) = Measure(body, title); var screen = ImGui.GetIO().DisplaySize; float level = Math.Clamp(middle.Y - size.Y / 2, 6, Math.Max(6, screen.Y - 6 - size.Y));
        float along = Math.Clamp(middle.X - size.X / 2, 6, Math.Max(6, screen.X - 6 - size.X));
        foreach (var spot in (ReadOnlySpan<Vector2>)[new(middle.X + radius, level), new(middle.X - radius - size.X, level), new(along, middle.Y + radius), new(along, middle.Y - radius - size.Y)])
            if (spot.X > 5 && spot.Y > 5 && spot.X + size.X < screen.X - 5 && spot.Y + size.Y < screen.Y - 5) { Tooltip(spot, body, title); return; }
        Tooltip(new Vector2(6), body, title);
    }
    internal static void Tooltip(Vector2 at, string body, string? title = null)
    {
        var canvas = Canvas.Foreground; var (lines, size) = Measure(body, title); var screen = ImGui.GetIO().DisplaySize; float strength = Theme.Strength; Theme.Strength = 1;
        if (at.X + size.X > screen.X - 6) at.X = at.X - size.X - 28; if (at.Y + size.Y > screen.Y - 6) at.Y = at.Y - size.Y - 32; at = Vector2.Max(at, new(6)); Lay("tooltip", at, at + size);
        canvas.Fill(at, at + size, Theme.Color(new Vector4(.03f, .046f, .075f, .96f)), 4); canvas.Outline(at, at + size, Theme.Color(Theme.Line with { W = .32f }), 4); float y = at.Y + 9;
        if (title is not null) { canvas.Text(Fonts.Strong, new(at.X + 11, y), title, Theme.Color(Theme.Text)); y += 20; }
        foreach (string line in lines) { canvas.Text(Fonts.Small, new(at.X + 11, y), line, Theme.Color(title is null ? Theme.Text : Theme.Dim)); y += 17; }
        Theme.Strength = strength;
    }
}

/// <summary>Short notices that stack under the top edge and fade by themselves.</summary>
internal sealed class Toasts
{
    private sealed record Toast(string Text, Vector4 Color, double Lifetime, string? Key, string? Caption) { internal double Age; internal float Aside; }
    private readonly List<Toast> _items = [];
    /// <param name="key">A later toast with the same key takes this one's place.</param>
    /// <param name="caption">A small heading, for news that needs a source.</param>
    internal void Add(string text, Vector4? color = null, double seconds = 4, string? key = null, string? caption = null)
    {
        // A repeated notice refreshes the one on screen instead of piling up.
        int same = _items.FindIndex(t => t.Text == text || key is not null && t.Key == key); var toast = new Toast(text, color ?? Theme.Text, seconds, key, caption);
        if (same >= 0) { toast.Age = Math.Min(_items[same].Age, .3); toast.Aside = _items[same].Aside; _items[same] = toast; return; }
        _items.Add(toast); if (_items.Count > 8) _items.RemoveAt(0);
    }
    internal void Clear() => _items.Clear();

    /// <summary>A stack from the top centre down. One that would cover the obstacle steps to the right of it; those without room wait their turn, and their time does not run.</summary>
    /// <param name="floor">Lowest the stack may reach.</param>
    /// <param name="right">Furthest right one may step.</param>
    internal void Draw(Canvas canvas, Vector2 topCenter, double frameSeconds, float floor = float.PositiveInfinity, float right = float.PositiveInfinity,
        (Vector2 Min, Vector2 Max)? obstacle = null)
    {
        float y = topCenter.Y; const int most = 5;
        for (int i = 0; i < _items.Count; i++)
        {
            var t = _items[i]; float width = 0; var lines = Fonts.Strong.Wrap(t.Text, 440);
            foreach (string line in lines) width = Math.Max(width, Fonts.Strong.Width(line));
            float head = t.Caption is null ? 0 : 17, height = 12 + lines.Count * 18 + head, aside = 0; width += 38;
            if (obstacle is { } o && y < o.Max.Y + 8 && y + height > o.Min.Y - 8) aside = Math.Max(0, o.Max.X + 10 - (topCenter.X - width / 2));
            if (i >= most || i > 0 && y + height > floor || topCenter.X + width / 2 + aside > Math.Max(right, topCenter.X + width / 2)) return;
            t.Age += frameSeconds; if (t.Age > t.Lifetime) { _items.RemoveAt(i--); continue; }
            t.Aside = t.Age <= frameSeconds ? aside : t.Aside + (aside - t.Aside) * (1 - MathF.Exp(-(float)frameSeconds / .07f));
            float opacity = (float)Math.Min(Math.Clamp(t.Age / .18, 0, 1), Math.Clamp((t.Lifetime - t.Age) / .6, 0, 1));
            var min = new Vector2(topCenter.X - width / 2 + t.Aside, y - (1 - opacity) * 6); var max = min + new Vector2(width, height);
            Theme.Strength = GiveWay.Strength("toast" + i, min, max - min); Kit.Glass(canvas, min, max, opacity, 4, Kit.Laid is null ? "" : "toast: " + t.Text);
            canvas.Fill(min + new Vector2(1, 5), new(min.X + 4, max.Y - 5), Theme.Color(t.Color, opacity), 1.5f); if (t.Caption is not null) canvas.Label(min + new Vector2(20, 10), t.Caption, Theme.Color(t.Color, opacity));
            for (int k = 0; k < lines.Count; k++) canvas.Text(Fonts.Strong, new(min.X + 20, min.Y + head + 15 + k * 18), lines[k], Theme.Color(Theme.Text, opacity), new(0, .5f));
            y += (height + 6) * opacity; Theme.Strength = 1;
        }
    }
}
