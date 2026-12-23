using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Pads;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>Walking through the interface with a pad. Every control of the <see cref="Kit"/> reports where it is while it is drawn; a direction goes to
/// the nearest one that way. The control in focus looks and behaves as if the pointer rested on it, so that nothing can only be found with a mouse.</summary>
/// <remarks>Works on the layout of the frame before, which is what the player saw when the button went down.</remarks>
internal static class Focus
{
    /// <param name="Clip">The window it can be seen in. Reaching further than that means it has been scrolled away.</param>
    /// <param name="Slides">Left and right change it instead of leaving it.</param>
    /// <param name="Minor">Something to read or a tab, and not what anybody comes here for.</param>
    /// <param name="Quiet">Shows by itself that it is in focus.</param>
    /// <param name="Apart">Drawn while <see cref="Aside"/> was set.</param>
    internal readonly record struct Spot(uint Id, string Name, Vector2 Min, Vector2 Size, Vector2 ClipMin, Vector2 ClipMax, bool Enabled, bool Primary, bool Slides, bool Minor = false, bool Quiet = false, bool Apart = false)
    { internal Vector2 Max => Min + Size; internal Vector2 Middle => Min + Size / 2; internal float Area => Size.X * Size.Y; }
    internal readonly record struct State(bool On, bool Pressed);

    private static List<Spot> _last = [], _now = []; private static readonly Dictionary<string, uint> Remembered = []; private static Vector2 _at, _ringMin, _ringMax;
    private static uint _current, _fired, _wanted, _slid; private static int _slide, _tab; private static string _scope = "", _next = "", _before = ""; private static string? _wantedName; private static bool _wantMain; private static float _scroll, _rest; private static double _clock;
    private static bool _follow, _tabTaken, _ringed, _scrolled, _scrolls, _main, _mainBefore; private static readonly Queue<(PadButton Button, bool Repeat)> Steps = [];

    /// <summary>True while a pad is being used. Without that everything here is asleep.</summary>
    internal static bool Shown { get; set; }
    /// <summary>False while the cross flies or warps instead. Set anew by the screen every frame.</summary>
    internal static bool Allowed { get; set; } = true;
    internal static bool On => Shown && Allowed;
    /// <summary>Where the player points without pointing at any control, on screens where a stick moves freely. The next step starts from there.</summary>
    internal static Vector2? Loose { get; set; }
    /// <summary>Keeps <see cref="Loose"/> over the change to another scope in this frame.</summary>
    internal static void Hold() => _hold = true;
    private static bool _hold, _astray, _opened;
    /// <summary>A place was entered in the middle of this frame: what has been drawn so far says little about it.</summary>
    internal static void Opened() => _opened = true;
    /// <summary>What to stand on in a place that has nothing of its own to choose.</summary>
    internal static string? Fallback { get; set; }
    internal static uint Current => _current;
    /// <summary>What was drawn last, for whoever wants to find a way through it.</summary>
    internal static IReadOnlyList<Spot> Spots => _last;
    internal static string? CurrentName => _last.FirstOrDefault(s => s.Id == _current).Name;
    /// <summary>Where the control in focus is, for things that belong beside it.</summary>
    internal static (Vector2 Min, Vector2 Size)? Where => On && Loose is null && Find(_last, _current) is { } s ? (s.Min, s.Size) : null;

    // ---- input ----------------------------------------------------------

    /// <summary>Takes a button that means something in a list. Returns false for all others.</summary>
    internal static bool Take(PadPress press)
    {
        if (press.Tap || !On) return false;
        switch (press.Button)
        {
            case PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right: Steps.Enqueue((press.Button, press.Repeat)); return true;
            case PadButton.South when !press.Repeat: Steps.Enqueue((press.Button, false)); return true;
            case PadButton.LeftBumper: _tab = -1; return true;
            case PadButton.RightBumper: _tab = 1; return true;
            default: return false;
        }
    }
    /// <summary>For screens where a shoulder also changes what other buttons mean: only a tap turns to the next tab.</summary>
    internal static void TakeTab(PadPress press) { if (On) _tab = press.Button switch { PadButton.LeftBumper => -1, PadButton.RightBumper => 1, _ => _tab }; }
    /// <summary>Scrolls what is in focus, or the longest list there is. Design units, positive down.</summary>
    internal static void Scroll(float amount) { _scroll += amount; if (amount != 0) _follow = false; }
    /// <summary>Forgets everything, for a new screen.</summary>
    internal static void Clear() { _last.Clear(); _now.Clear(); Remembered.Clear(); Steps.Clear(); _current = _fired = _wanted = 0; _scope = _next = ""; _ringed = false; _tab = 0; _scroll = 0; Loose = null; Allowed = true; _wantedName = Fallback = null; _astray = false; }

    // ---- a frame --------------------------------------------------------

    internal static void Begin(float seconds)
    {
        _clock += seconds; _rest += seconds; _fired = 0; _slide = 0; _now.Clear(); _next = "all"; Aside = false; _tabTaken = _scrolled = _scrolls = _main = false; if (!On) { Steps.Clear(); _tab = 0; _scroll = 0; return; }
        // One step a frame: the next one needs to see where this one led.
        if (!Steps.TryDequeue(out var step)) return; _astray = false;
        var from = Loose is { } free ? new Spot(0, "", free - Vector2.One, new(2), Vector2.Zero, ImGui.GetIO().DisplaySize, false, false, false) : Find(_last, _current);
        if (step.Button == PadButton.South) { if (from is { Id: not 0 } it) { if (it.Enabled) _fired = it.Id; else Kit.Sound?.Invoke(UiSound.Error); } return; }
        if (from is { Slides: true, Enabled: true } slider && step.Button is (PadButton.Left or PadButton.Right)) { _slid = slider.Id; _slide = step.Button == PadButton.Right ? 1 : -1; _rest = 0; return; }
        if (Toward(_last, from, step.Button) is { } to) { Go(to); if (!step.Repeat) Kit.Sound?.Invoke(UiSound.Hover); }
        else if (step.Button is PadButton.Up or PadButton.Down) _scroll += step.Button == PadButton.Down ? 60 : -60;
    }
    private static void Go(Spot to) { Loose = null; _current = to.Id; _at = to.Middle; _follow = true; _rest = 0; }
    private static Spot? Find(List<Spot> spots, uint id) { foreach (var s in spots) if (s.Id == id) return s; return null; }

    /// <summary>The control in a direction, nearest first, where being level counts for more than being close.</summary>
    internal static Spot? Toward(IReadOnlyList<Spot> spots, Spot? from, PadButton way)
    {
        if (from is not { } a) return spots.Count > 0 ? spots[0] : null;
        bool across = way is PadButton.Left or PadButton.Right; float sign = way is PadButton.Right or PadButton.Down ? 1 : -1; Spot? best = null; float least = float.PositiveInfinity;
        (float Near, float Far) Along(in Spot s) => across ? sign > 0 ? (s.Min.X, s.Max.X) : (-s.Max.X, -s.Min.X) : sign > 0 ? (s.Min.Y, s.Max.Y) : (-s.Max.Y, -s.Min.Y);
        (float Low, float High) Beside(in Spot s) => across ? (s.Min.Y, s.Max.Y) : (s.Min.X, s.Max.X);
        var (aNear, aFar) = Along(a); var (aLow, aHigh) = Beside(a); float aMiddle = (aNear + aFar) / 2;
        foreach (var b in spots)
        {
            if (b.Id == a.Id) continue;
            var (near, far) = Along(b); var (low, high) = Beside(b); float middle = (near + far) / 2; if (middle <= aMiddle + 1) continue;
            bool within = b.Min.X >= a.Min.X - 1 && b.Min.Y >= a.Min.Y - 1 && b.Max.X <= a.Max.X + 1 && b.Max.Y <= a.Max.Y + 1;
            // A button on a row is beside its text: sideways leads to it, up and down go on to the next row.
            if (within ? across != a.Size.X >= a.Size.Y : near < aMiddle && far < aFar + 1) continue;
            float gap = Math.Max(0, near - aFar), off = Math.Max(0, Math.Max(low - aHigh, aLow - high)), skew = Math.Abs((low + high) / 2 - (aLow + aHigh) / 2);
            // Out of a window that scrolls only when there is nothing more in it.
            bool leaves = a.ClipMin != b.ClipMin || a.ClipMax != b.ClipMax; float hidden = leaves && Hidden(b) ? 4000 : 0;
            float cost = gap + off * 3.2f + (off > 0 ? 90 : 0) + skew * .12f + (leaves && !across && Scrolls(spots, a) ? 60 : 0) + hidden;
            if (cost < least) { least = cost; best = b; }
        }
        return best;
    }
    private static bool Hidden(in Spot s) => s.Max.Y <= s.ClipMin.Y + 2 || s.Min.Y >= s.ClipMax.Y - 2 || s.Max.X <= s.ClipMin.X + 2 || s.Min.X >= s.ClipMax.X - 2;
    private static bool Scrolls(IReadOnlyList<Spot> spots, in Spot a) { foreach (var s in spots) if (s.ClipMin == a.ClipMin && s.ClipMax == a.ClipMax && (s.Max.Y > s.ClipMax.Y + 2 || s.Min.Y < s.ClipMin.Y - 2)) return true; return false; }

    /// <summary>Called by a control right after it has made its ImGui item. Tells it whether it is in focus and whether it was pressed.</summary>
    internal static State Item(string name, uint id, Vector2 min, Vector2 size, bool enabled = true, bool primary = false, bool slides = false, string? tip = null, bool minor = false)
    {
        if (!Shown && Kit.Seen is null) return default;
        var clip = ImGui.GetWindowPos(); var clipMax = clip + ImGui.GetWindowSize(); if (enabled || tip is not null) _now.Add(new(id, name, min, size, clip, clipMax, enabled, primary && !Aside, slides, minor || Aside, Apart: Aside));
        if (!On || id != _current || Loose is not null) return default;
        if (_follow) Follow(min, size, clip, clipMax);
        if (_scroll != 0 && !_mainBefore && ImGui.GetScrollMaxY() > 0) { ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + _scroll, 0, ImGui.GetScrollMaxY())); _scrolled = true; }
        if (tip is { Length: > 0 } && _rest > .3f) Kit.Tooltip(tip);
        return new(true, id == _fired);
    }
    /// <summary>For things in the world that can be chosen like a control. They light up by themselves.</summary>
    internal static State Thing(string name, uint id, Vector2 middle, float size, bool minor = true)
    {
        if (!Shown) return default;
        _now.Add(new(id, name, middle - new Vector2(size / 2), new(size), Vector2.Zero, ImGui.GetIO().DisplaySize, true, false, false, minor, true)); return On && id == _current ? new(true, id == _fired) : default;
    }
    /// <summary>Brings the control into view, softly.</summary>
    private static void Follow(Vector2 min, Vector2 size, Vector2 clip, Vector2 clipMax)
    {
        if (ImGui.GetScrollMaxY() <= 0) return;
        const float margin = 14; float above = clip.Y + margin - min.Y, below = min.Y + size.Y - (clipMax.Y - margin), by = above > 0 ? -above : below > 0 ? Math.Min(below, -above) : 0; if (Math.Abs(by) < .5f) return;
        float step = by * Math.Min(1, ImGui.GetIO().DeltaTime * 16); if (Math.Abs(step) < 1) step = Math.Sign(by) * Math.Min(1, Math.Abs(by));
        ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + step, 0, ImGui.GetScrollMaxY()));
    }

    /// <summary>What left and right asked of the slider in focus: -1, 0 or 1.</summary>
    internal static int Slide(uint id) => id == _slid ? _slide : 0;

    /// <summary>For a row of tabs: how many places the shoulder buttons have moved on. The first row that asks gets the answer.</summary>
    internal static int Tabs() { if (!On || _tabTaken) return 0; _tabTaken = true; int by = _tab; _tab = 0; if (by != 0 && Find(_last, _current) is { Apart: true }) _astray = true; return by; }
    /// <summary>Whether the last frame had a row of tabs for the shoulder buttons, and something to scroll.</summary>
    internal static bool HasTabs { get; private set; }
    internal static bool CanScroll { get; private set; }

    /// <summary>Right after a window that scrolls was opened: the stick moves it even when there is nothing in it to walk to.</summary>
    /// <param name="main">What there is to read here: it moves even when the control in focus is in another list.</param>
    internal static void Region(bool main = false)
    {
        if (On && ImGui.GetScrollMaxY() > 0) { _scrolls = true; _main |= main; }
        if (main && On && _scroll != 0 && ImGui.GetScrollMaxY() > 0) { ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + _scroll, 0, ImGui.GetScrollMaxY())); return; }
        if (!On || _mainBefore || _scroll == 0 || _scrolled || ImGui.GetScrollMaxY() <= 0 || Find(_last, _current) is { } s && s.ClipMin != ImGui.GetWindowPos() && Scrolls(_last, s)) return;
        ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + _scroll, 0, ImGui.GetScrollMaxY())); _scrolled = true;
    }

    /// <summary>What follows belongs to something of its own, which gets its own focus and keeps it while it is covered.</summary>
    /// <param name="modal">Nothing drawn before can be reached.</param>
    internal static void Scope(string name, bool modal = false) { _next = name; if (modal) { _now.Clear(); _tabTaken = _scrolled = _scrolls = _main = false; } }
    /// <summary>Asks for a control by the name it reports; it is in focus as soon as it is there.</summary>
    internal static void Want(string name) => _wantedName = name;
    /// <summary>Goes to the button most people want, if there is one.</summary>
    internal static void WantMain() => _wantMain = true;
    /// <summary>While set, what is drawn is there all the time and not what anybody comes to this place for.</summary>
    internal static bool Aside { get; set; }
    /// <summary>Remembers this place in the frame, for <see cref="Enter"/>.</summary>
    internal static int Mark() => _now.Count;
    /// <summary>Moves into what has been drawn since the mark, to the button most people want or else to the first. False when there is nothing yet.</summary>
    internal static bool Enter(int mark)
    {
        Spot? to = null;
        for (int i = mark; i < _now.Count; i++) if (_now[i] is { Enabled: true, Minor: false } s && !s.Name.Contains("close", StringComparison.Ordinal) && (to is null || s.Primary && !to.Value.Primary)) to = s;
        if (to is { } found) _wanted = found.Id; return to is not null;
    }

    internal static void End(float seconds)
    {
        if (On)
        {
            if (_next != _scope)
            {
                if (_scope.Length > 0) Remembered[_scope] = _current;
                _scope = _next; if (!_hold) Loose = null; _current = Remembered.GetValueOrDefault(_scope); _ringed = false; _rest = 0; _follow = true; _astray = _opened; _opened = false;
                if (Find(_now, _current) is null) _current = 0;
            }
            if (_wantedName is { } name) foreach (var s in _now) if (s.Name == name) { _wanted = s.Id; _wantedName = null; break; }
            if (_wantMain) { _wantMain = false; foreach (var s in _now) if (s is { Primary: true, Enabled: true }) { _wanted = s.Id; break; } }
            if (_wanted != 0 && Find(_now, _wanted) is { } asked) { Go(asked); _wanted = 0; _astray = false; }
            // The place was still empty, and by now there is something in it.
            if (_astray && _scope == _before && Loose is null && _now.Count > 0) { var better = First(); if (better.Id != _current) Go(better); _astray = better.Apart || better.Minor; }
            if (Loose is not null) _ringed = false;
            else if (Find(_now, _current) is { } here) _at = here.Middle;
            else if (_now.Count > 0) { Go(_current == 0 ? First() : _now.Where(s => !Hidden(s)).DefaultIfEmpty(_now[0]).MinBy(s => Vector2.DistanceSquared(s.Middle, _at))); _astray |= Find(_now, _current) is { Apart: true }; _ringed = false; }
            Ring(seconds);
        }
        else _ringed = false;
        _scroll = 0; _hold = false; HasTabs = _tabTaken; CanScroll = _scrolls; _mainBefore = _main; _before = _scope; if (!_tabTaken) _tab = 0; (_last, _now) = (_now, _last);
    }
    /// <summary>The button most people want, or else whatever comes first that is not the way out.</summary>
    private static Spot First()
    {
        foreach (var s in _now) if (s is { Primary: true, Enabled: true } && !Hidden(s)) return s;
        foreach (var s in _now) if (s is { Enabled: true, Minor: false } && !s.Name.Contains("close", StringComparison.Ordinal) && !Hidden(s)) return s;
        foreach (var s in _now) if (s is { Enabled: true, Apart: false } && !Hidden(s)) return s;
        foreach (var s in _now) if (s.Name == Fallback) return s;
        return _now[0];
    }

    /// <summary>The frame around the control in focus. It slides over rather than jumping, so that the eye can follow.</summary>
    private static void Ring(float seconds)
    {
        if (Loose is not null || Find(_now, _current) is not { } s) return;
        if (s.Quiet) { _ringed = false; return; }
        var screen = ImGui.GetIO().DisplaySize; if (s.Area > screen.X * screen.Y * .5f) { _ringed = false; return; }
        const float pad = 3; Vector2 min = Vector2.Max(s.Min - new Vector2(pad), s.ClipMin - new Vector2(pad)), max = Vector2.Min(s.Max + new Vector2(pad), s.ClipMax + new Vector2(pad)); if (max.X - min.X < 4 || max.Y - min.Y < 4) return;
        float ease = _ringed ? 1 - MathF.Exp(-seconds / .042f) : 1; _ringMin += (min - _ringMin) * ease; _ringMax += (max - _ringMax) * ease; _ringed = true;
        var canvas = Canvas.Foreground; float round = Math.Min(7, (_ringMax.Y - _ringMin.Y) / 2), breath = .82f + .18f * (float)Math.Cos(_clock * 3.2);
        for (int i = 4; i >= 1; i--) canvas.Outline(_ringMin - new Vector2(i * 1.5f), _ringMax + new Vector2(i * 1.5f), Theme.Color(Theme.Accent, .11f * breath * (5 - i) / 2), round + i * 1.5f, 2);
        canvas.Outline(_ringMin, _ringMax, Theme.Color(new Vector4(1, .8f, .52f, 1)), round, 2);
    }
}
