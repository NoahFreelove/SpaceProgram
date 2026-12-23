using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Ui;
using Silk.NET.Input;

namespace Game.Client;

/// <summary>Everything a key can do. Names are stored in the settings file, so append and never rename.</summary>
internal enum GameAction
{
    PitchDown, PitchUp, YawLeft, YawRight, RollLeft, RollRight, ThrottleUp, ThrottleDown, ThrottleFull, ThrottleCut, Stage,
    ToggleSas, ToggleRcs, ToggleGear, ToggleLights, CycleSpeedFrame,
    TranslateForward, TranslateBack, TranslateUp, TranslateDown, TranslateLeft, TranslateRight,
    ToggleMap, NextFocus, WarpUp, WarpDown, WarpStop, Pause, QuickSave, QuickLoad, ToggleHud, Help, Fullscreen, WatchEvent,
    HangarUndo, HangarRedo, HangarSave, HangarOpen, HangarNew, HangarSearch, HangarDelete, HangarSymmetry, HangarAngleSnap, HangarFrame,
    HangarTurnLeft, HangarTurnRight, HangarRaise, HangarLower,
    DeployParachutes, ToggleSolarPanels, FineControl, PreviousCraft, NextCraft, PartList, FlightLog,
    Programme, PlanTrip, NextTarget, NextPort,
    ShowEverything, Computer,
}

/// <param name="Group">Heading in the settings and help screens.</param>
internal sealed record ActionInfo(GameAction Action, string Group, string Name, Key Default)
{
    /// <summary>Works in the hangar only. Flight and hangar never listen together, so they may share keys.</summary>
    internal bool Hangar { get; init; }
    /// <summary>Pressed together with Ctrl.</summary>
    internal bool Ctrl { get; init; }
}

/// <summary>Key bindings. Screens ask for actions, never for keys, so everything can be rebound.
/// Only differences from the defaults are saved.</summary>
internal sealed partial class KeyMap
{
    internal static readonly IReadOnlyList<ActionInfo> Actions =
    [
        new(GameAction.PitchDown, "Attitude", "Pitch down", Key.W), new(GameAction.PitchUp, "Attitude", "Pitch up", Key.S),
        new(GameAction.YawLeft, "Attitude", "Yaw left", Key.A), new(GameAction.YawRight, "Attitude", "Yaw right", Key.D),
        new(GameAction.RollLeft, "Attitude", "Roll left", Key.Q), new(GameAction.RollRight, "Attitude", "Roll right", Key.E),
        new(GameAction.ToggleSas, "Attitude", "Stability assist (SAS)", Key.T), new(GameAction.FineControl, "Attitude", "Fine control", Key.CapsLock),
        new(GameAction.ThrottleUp, "Engines", "Throttle up", Key.ShiftLeft), new(GameAction.ThrottleDown, "Engines", "Throttle down", Key.ControlLeft),
        new(GameAction.ThrottleFull, "Engines", "Full throttle", Key.Z), new(GameAction.ThrottleCut, "Engines", "Cut throttle", Key.X), new(GameAction.Stage, "Engines", "Activate next stage", Key.Space),
        new(GameAction.ToggleGear, "Systems", "Landing gear", Key.G), new(GameAction.ToggleLights, "Systems", "Lights", Key.U), new(GameAction.DeployParachutes, "Systems", "Open parachutes", Key.C),
        new(GameAction.ToggleSolarPanels, "Systems", "Solar panels", Key.O), new(GameAction.PartList, "Systems", "Parts and craft", Key.F), new(GameAction.Programme, "Systems", "Science and missions (career)", Key.B),
        new(GameAction.Computer, "Systems", "Computer and its programs", Key.F6),
        new(GameAction.ToggleRcs, "Systems", "Thrusters (RCS)", Key.R), new(GameAction.CycleSpeedFrame, "Systems", "Change speed reference", Key.V),
        new(GameAction.TranslateForward, "Thrusters", "Move forward", Key.H), new(GameAction.TranslateBack, "Thrusters", "Move back", Key.N), new(GameAction.TranslateUp, "Thrusters", "Move up", Key.I),
        new(GameAction.TranslateDown, "Thrusters", "Move down", Key.K), new(GameAction.TranslateLeft, "Thrusters", "Move left", Key.J), new(GameAction.TranslateRight, "Thrusters", "Move right", Key.L),
        new(GameAction.NextTarget, "Thrusters", "Target the next craft", Key.Apostrophe), new(GameAction.NextPort, "Thrusters", "Next docking port", Key.BackSlash),
        new(GameAction.ToggleMap, "Map and time", "Map", Key.M), new(GameAction.PlanTrip, "Map and time", "Plan a trip", Key.Semicolon), new(GameAction.NextFocus, "Map and time", "Focus next object", Key.Tab), new(GameAction.WarpUp, "Map and time", "Warp faster", Key.Period),
        new(GameAction.WarpDown, "Map and time", "Warp slower", Key.Comma), new(GameAction.WarpStop, "Map and time", "Stop warp", Key.Slash),
        new(GameAction.WatchEvent, "Map and time", "Watch the current event", Key.Y), new(GameAction.Pause, "Map and time", "Pause time", Key.P),
        new(GameAction.PreviousCraft, "Map and time", "Previous craft", Key.LeftBracket), new(GameAction.NextCraft, "Map and time", "Next craft", Key.RightBracket),
        new(GameAction.FlightLog, "Game", "Flight summary", Key.F3), new(GameAction.QuickSave, "Game", "Quicksave", Key.F5), new(GameAction.QuickLoad, "Game", "Quickload", Key.F9), new(GameAction.Help, "Game", "Controls help", Key.F1),
        new(GameAction.ShowEverything, "Game", "Show every instrument", Key.F4), new(GameAction.ToggleHud, "Game", "Hide instruments", Key.F2), new(GameAction.Fullscreen, "Game", "Fullscreen", Key.F11),
        new(GameAction.HangarSymmetry, HangarGroup, "Symmetry (with Shift: fewer)", Key.X) { Hangar = true }, new(GameAction.HangarAngleSnap, HangarGroup, "Snap to steps", Key.C) { Hangar = true },
        new(GameAction.HangarTurnLeft, HangarGroup, "Turn part or view left", Key.Q) { Hangar = true }, new(GameAction.HangarTurnRight, HangarGroup, "Turn part or view right", Key.E) { Hangar = true },
        new(GameAction.HangarRaise, HangarGroup, "Raise part or view", Key.W) { Hangar = true }, new(GameAction.HangarLower, HangarGroup, "Lower part or view", Key.S) { Hangar = true },
        new(GameAction.HangarFrame, HangarGroup, "Show the whole craft", Key.F) { Hangar = true }, new(GameAction.HangarDelete, HangarGroup, "Throw away", Key.Delete) { Hangar = true },
        new(GameAction.HangarUndo, HangarGroup, "Undo", Key.Z) { Hangar = true, Ctrl = true }, new(GameAction.HangarRedo, HangarGroup, "Redo", Key.Y) { Hangar = true, Ctrl = true },
        new(GameAction.HangarSave, HangarGroup, "Save craft", Key.S) { Hangar = true, Ctrl = true }, new(GameAction.HangarOpen, HangarGroup, "Open craft", Key.O) { Hangar = true, Ctrl = true },
        new(GameAction.HangarNew, HangarGroup, "New craft", Key.N) { Hangar = true, Ctrl = true }, new(GameAction.HangarSearch, HangarGroup, "Search the shelf", Key.F) { Hangar = true, Ctrl = true },
    ];
    internal const string HangarGroup = "Hangar";
    /// <summary>Escape always opens and closes menus, so it cannot be assigned.</summary>
    internal static bool Bindable(Key key) => key is not (Key.Escape or Key.Unknown);

    private readonly GameSettings _settings; private readonly Dictionary<GameAction, Key> _keys = [];

    internal KeyMap(GameSettings settings)
    {
        _settings = settings;
        foreach (var a in Actions)
            _keys[a.Action] = settings.Bindings.TryGetValue(a.Action.ToString(), out var name) && Enum.TryParse(name, true, out Key key) && Enum.IsDefined(key) && Bindable(key) ? key : a.Default;
    }

    internal Key this[GameAction action] => _keys[action];
    /// <summary>The pad, when the player has one. While it is in use every text names its buttons instead of keys.</summary>
    internal PadInput? Pad { get; set; }
    /// <summary>What to press, on whatever the player used last.</summary>
    internal string NameOf(GameAction action) => Pad is { InUse: true } pad ? pad.Map.NameOf(action) : KeyName(action);
    internal string KeyName(GameAction action) => (Info(action).Ctrl ? "Ctrl+" : "") + NameOf(_keys[action]);
    private static ActionInfo Info(GameAction action) => Actions.First(a => a.Action == action);
    /// <summary>What a key press means, or null. When two actions share a key the first in <see cref="Actions"/> wins.</summary>
    internal GameAction? ActionFor(Key key) { foreach (var a in Actions) if (!a.Hangar && _keys[a.Action] == key) return a.Action; return null; }
    /// <summary>The same in the hangar, where some actions want Ctrl held as well.</summary>
    internal GameAction? HangarActionFor(Key key, bool ctrl)
    { foreach (var a in Actions) if (a.Hangar && a.Ctrl == ctrl && _keys[a.Action] == key) return a.Action; return null; }
    /// <summary>Other actions on the same key.</summary>
    internal IReadOnlyList<ActionInfo> ConflictsWith(GameAction action) =>
        Actions.Where(a => a.Action != action && _keys[a.Action] == _keys[action] && Meet(a, Info(action))).ToArray();
    /// <summary>Whether two actions are listened for at the same time. The hangar has its own keys, but help is there too, and full screen is asked about before anything else.</summary>
    private static bool Meet(ActionInfo a, ActionInfo b) => (a.Hangar, a.Ctrl) == (b.Hangar, b.Ctrl) || a.Action == GameAction.Fullscreen || b.Action == GameAction.Fullscreen
        || a.Action == GameAction.Help && !b.Ctrl || b.Action == GameAction.Help && !a.Ctrl;
    internal bool HasConflicts => Actions.Any(a => ConflictsWith(a.Action).Count > 0);

    internal void Bind(GameAction action, Key key)
    {
        if (!Bindable(key)) return;
        _keys[action] = key; if (key == Actions.First(a => a.Action == action).Default) _settings.Bindings.Remove(action.ToString()); else _settings.Bindings[action.ToString()] = key.ToString();
    }
    internal void Reset() { _settings.Bindings.Clear(); foreach (var a in Actions) _keys[a.Action] = a.Default; }

    internal static string NameOf(Key key) => key switch
    {
        Key.ShiftLeft => "Shift", Key.ShiftRight => "Right Shift", Key.ControlLeft => "Ctrl", Key.ControlRight => "Right Ctrl", Key.AltLeft => "Alt", Key.AltRight => "Right Alt",
        Key.Period => ".", Key.Comma => ",", Key.Slash => "/", Key.BackSlash => "\\", Key.Semicolon => ";", Key.Apostrophe => "'", Key.LeftBracket => "[", Key.RightBracket => "]", Key.Minus => "-", Key.Equal => "=", Key.GraveAccent => "`", Key.CapsLock => "Caps Lock",
        Key.Up => "↑", Key.Down => "↓", Key.Left => "←", Key.Right => "→", Key.PageUp => "Page Up", Key.PageDown => "Page Down", Key.KeypadEnter => "Num Enter",
        >= Key.Number0 and <= Key.Number9 => ((int)(key - Key.Number0)).ToString(), >= Key.Keypad0 and <= Key.Keypad9 => "Num " + (int)(key - Key.Keypad0), _ => key.ToString(),
    };

    /// <summary>For the few keys that cannot be changed: the key, or the button that does the same.</summary>
    internal string Say(string key, PadButton button) => Pad is { InUse: true } ? PadGlyphs.Of(button) : key;

    /// <summary>Things that are done with a pointer, and how they are done with a pad. With a small letter it stands in the middle of a sentence.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Pointer, string Pad)> Gestures = new Dictionary<string, (string, string)>
    {
        ["Look"] = ("Drag with the right button", $"Push {PadGlyphs.View()}"), ["zoom"] = ("scroll", $"press {PadGlyphs.Pad(StickWay.Along)}"),
        ["Click"] = ("Click", $"Point with {PadGlyphs.Main()} and press {PadGlyphs.Of(PadButton.South)} on"),
        ["pull"] = ("pull", $"hold {PadGlyphs.Of(PadButton.South)} to pull"), ["Twice"] = ("Double-click", $"Press {PadGlyphs.Of(PadButton.South)} twice"),
        ["Sign"] = ("Rest the pointer on one", $"Walk to one with {PadGlyphs.Pad()}"), ["Hold"] = ("Drag", $"Hold {PadGlyphs.Of(PadButton.South)} and push"), ["notch"] = ("scroll", PadGlyphs.Pad(StickWay.Along)),
    };

    /// <summary>Replaces <c>{ActionName}</c> in authored text with the bound key, and <c>{Gesture}</c> with what to do.</summary>
    internal string Expand(string text)
    {
        if (!text.Contains('{')) return text;
        return Token().Replace(text, m =>
        {
            string name = m.Groups[1].Value;
            foreach (var (gesture, (pointer, pad)) in Gestures) if (gesture.Equals(name, StringComparison.OrdinalIgnoreCase)) return Cased(Pad is { InUse: true } ? pad : pointer, char.IsUpper(name[0]));
            if (!Enum.TryParse(name, out GameAction action)) return m.Value;
            string before = text[..m.Index].TrimEnd(), said = Spoken(action); return before.Length == 0 || before[^1] is '.' or '?' or '!' ? Cased(said, true) : said;
        });
        static string Cased(string s, bool upper) => s.Length == 0 ? s : (upper ? char.ToUpperInvariant(s[0]) : char.ToLowerInvariant(s[0])) + s[1..];
    }
    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex Token();
    /// <summary>As it is said in a sentence, where a lone full stop would look like the end of it.</summary>
    internal string Spoken(GameAction action) => Pad is { InUse: true } || Info(action).Ctrl ? NameOf(action) : _keys[action] switch
    {
        Key.Period => "the full stop key", Key.Comma => "the comma key", Key.Semicolon => "the semicolon key", Key.Apostrophe => "the apostrophe key",
        var key => NameOf(key) is { Length: 1 } sign && !char.IsLetterOrDigit(sign[0]) ? $"the {sign} key" : NameOf(key),
    };
}
