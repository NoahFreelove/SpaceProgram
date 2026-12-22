using System;
using System.Collections.Generic;
using System.Linq;
using Silk.NET.Input;

namespace Game.Client;

/// <summary>Everything a key can do. Names are stored in the settings file, so append and never rename.</summary>
internal enum GameAction
{
    PitchDown, PitchUp, YawLeft, YawRight, RollLeft, RollRight, ThrottleUp, ThrottleDown, ThrottleFull, ThrottleCut, Stage,
    ToggleSas, ToggleRcs, ToggleGear, ToggleLights, CycleSpeedFrame,
    TranslateForward, TranslateBack, TranslateUp, TranslateDown, TranslateLeft, TranslateRight,
    ToggleMap, NextFocus, WarpUp, WarpDown, WarpStop, Pause, QuickSave, QuickLoad, ToggleHud, Help, Fullscreen,
    DeployParachutes, ToggleSolarPanels, FineControl, PreviousCraft, NextCraft, PartList, FlightLog,
    Programme,
}

/// <param name="Group">Heading in the settings and help screens.</param>
internal sealed record ActionInfo(GameAction Action, string Group, string Name, Key Default);

/// <summary>Key bindings. Screens ask for actions, never for keys, so everything can be rebound.
/// Only differences from the defaults are saved.</summary>
internal sealed class KeyMap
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
        new(GameAction.ToggleRcs, "Systems", "Thrusters (RCS)", Key.R), new(GameAction.CycleSpeedFrame, "Systems", "Change speed reference", Key.V),
        new(GameAction.TranslateForward, "Thrusters", "Move forward", Key.H), new(GameAction.TranslateBack, "Thrusters", "Move back", Key.N), new(GameAction.TranslateUp, "Thrusters", "Move up", Key.I),
        new(GameAction.TranslateDown, "Thrusters", "Move down", Key.K), new(GameAction.TranslateLeft, "Thrusters", "Move left", Key.J), new(GameAction.TranslateRight, "Thrusters", "Move right", Key.L),
        new(GameAction.ToggleMap, "Map and time", "Map", Key.M), new(GameAction.NextFocus, "Map and time", "Focus next object", Key.Tab), new(GameAction.WarpUp, "Map and time", "Warp faster", Key.Period),
        new(GameAction.WarpDown, "Map and time", "Warp slower", Key.Comma), new(GameAction.WarpStop, "Map and time", "Stop warp", Key.Slash), new(GameAction.Pause, "Map and time", "Pause time", Key.P),
        new(GameAction.PreviousCraft, "Map and time", "Previous craft", Key.LeftBracket), new(GameAction.NextCraft, "Map and time", "Next craft", Key.RightBracket),
        new(GameAction.FlightLog, "Game", "Flight summary", Key.F3), new(GameAction.QuickSave, "Game", "Quicksave", Key.F5), new(GameAction.QuickLoad, "Game", "Quickload", Key.F9), new(GameAction.Help, "Game", "Controls help", Key.F1),
        new(GameAction.ToggleHud, "Game", "Hide instruments", Key.F2), new(GameAction.Fullscreen, "Game", "Fullscreen", Key.F11),
    ];
    /// <summary>Escape always opens and closes menus, so it cannot be assigned.</summary>
    internal static bool Bindable(Key key) => key is not (Key.Escape or Key.Unknown);

    private readonly GameSettings _settings; private readonly Dictionary<GameAction, Key> _keys = [];

    internal KeyMap(GameSettings settings)
    {
        _settings = settings;
        foreach (var a in Actions)
            _keys[a.Action] = settings.Bindings.TryGetValue(a.Action.ToString(), out var name) && Enum.TryParse(name, true, out Key key) && Bindable(key) ? key : a.Default;
    }

    internal Key this[GameAction action] => _keys[action];
    internal string NameOf(GameAction action) => NameOf(_keys[action]);
    /// <summary>What a key press means, or null. When two actions share a key the first in <see cref="Actions"/> wins.</summary>
    internal GameAction? ActionFor(Key key) { foreach (var a in Actions) if (_keys[a.Action] == key) return a.Action; return null; }
    /// <summary>Other actions on the same key.</summary>
    internal IReadOnlyList<ActionInfo> ConflictsWith(GameAction action) => Actions.Where(a => a.Action != action && _keys[a.Action] == _keys[action]).ToArray();
    internal bool HasConflicts => _keys.Values.Distinct().Count() != _keys.Count;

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

    /// <summary>Replaces <c>{ActionName}</c> in authored text with the bound key.</summary>
    internal string Expand(string text)
    {
        foreach (var a in Actions) { string token = "{" + a.Action + "}"; if (text.Contains(token, StringComparison.Ordinal)) text = text.Replace(token, NameOf(a.Action), StringComparison.Ordinal); }
        return text;
    }
}
