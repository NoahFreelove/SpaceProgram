using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Platform;
using Game.Client.Ui;

namespace Game.Client.Pads;

/// <summary>Which shoulder is held down while another button is pressed. Never both: one hand must stay free.</summary>
internal enum PadLayer { None, Left, Right }

/// <summary>Where a button means something. The same button may do another thing elsewhere.</summary>
[Flags] internal enum PadPlace { Cockpit = 1, Map = 2, Flight = Cockpit | Map, Hangar = 4 }

/// <summary>A button, with or without a shoulder.</summary>
internal readonly record struct PadChord(PadButton Button, PadLayer Layer = PadLayer.None)
{
    /// <summary>As written in the settings file: "Left+South".</summary>
    public override string ToString() => Layer == PadLayer.None ? Button.ToString() : $"{Layer}+{Button}";
    internal static PadChord? Parse(string? text)
    {
        if (text is null) return null; var parts = text.Split('+'); var layer = PadLayer.None;
        if (parts.Length > 2 || parts.Length == 2 && !(Enum.TryParse(parts[0], true, out layer) && Enum.IsDefined(layer))) return null;
        return Enum.TryParse(parts[^1], true, out PadButton button) && Enum.IsDefined(button) ? new(button, layer) : null;
    }
    internal static PadButton ShoulderOf(PadLayer layer) => layer == PadLayer.Right ? PadButton.RightBumper : PadButton.LeftBumper;
    /// <summary>The way it is drawn in the middle of a sentence.</summary>
    internal string Sign(bool hold = false) => (Layer == PadLayer.None ? "" : PadGlyphs.Of(ShoulderOf(Layer)) + "+") + PadGlyphs.Of(Button, hold);
}

/// <param name="Default">Null when a stick or trigger does it, which stay where they are; then <see cref="Shown"/> says which.</param>
internal sealed record PadActionInfo(GameAction Action, PadChord? Default, PadPlace Place = PadPlace.Flight)
{
    /// <summary>Has to be held for a moment, because it cannot be taken back.</summary>
    internal bool Hold { get; init; }
    internal string? Shown { get; init; }
}

/// <summary>What the buttons of a pad do. Every action of <see cref="KeyMap"/> has a place here; a test sees to that.</summary>
internal sealed class PadMap
{
    private static PadActionInfo On(GameAction action, PadButton button, PadLayer layer = PadLayer.None, PadPlace place = PadPlace.Flight, bool hold = false) =>
        new(action, new(button, layer), place) { Hold = hold };
    private static PadActionInfo Stick(GameAction action, string shown) => new(action, null) { Shown = shown };
    private static string Shoulder(PadLayer layer) => PadGlyphs.Of(PadChord.ShoulderOf(layer)) + "+";

    internal static readonly IReadOnlyList<PadActionInfo> Actions =
    [
        On(GameAction.Stage, PadButton.South, place: PadPlace.Cockpit, hold: true), On(GameAction.ToggleSas, PadButton.West), On(GameAction.ToggleMap, PadButton.North),
        On(GameAction.WarpDown, PadButton.Left), On(GameAction.WarpUp, PadButton.Right), On(GameAction.ToggleRcs, PadButton.Up, place: PadPlace.Cockpit),
        On(GameAction.ToggleGear, PadButton.Down, place: PadPlace.Cockpit), On(GameAction.FineControl, PadButton.LeftStick), On(GameAction.CycleSpeedFrame, PadButton.RightStick, place: PadPlace.Cockpit),
        On(GameAction.NextFocus, PadButton.RightStick, place: PadPlace.Map),

        On(GameAction.DeployParachutes, PadButton.South, PadLayer.Left), On(GameAction.Programme, PadButton.West, PadLayer.Left), On(GameAction.PlanTrip, PadButton.North, PadLayer.Left),
        On(GameAction.WatchEvent, PadButton.East, PadLayer.Left), On(GameAction.PartList, PadButton.Up, PadLayer.Left), On(GameAction.ToggleSolarPanels, PadButton.Down, PadLayer.Left),
        On(GameAction.PreviousCraft, PadButton.Left, PadLayer.Left), On(GameAction.NextCraft, PadButton.Right, PadLayer.Left), On(GameAction.ToggleLights, PadButton.LeftStick, PadLayer.Left),
        On(GameAction.ToggleHud, PadButton.RightStick, PadLayer.Left), On(GameAction.ThrottleFull, PadButton.RightTrigger, PadLayer.Left), On(GameAction.ThrottleCut, PadButton.LeftTrigger, PadLayer.Left),
        On(GameAction.QuickSave, PadButton.Start, PadLayer.Left), On(GameAction.Pause, PadButton.Back, PadLayer.Left),

        On(GameAction.NextTarget, PadButton.LeftStick, PadLayer.Right), On(GameAction.NextPort, PadButton.RightStick, PadLayer.Right),
        On(GameAction.FlightLog, PadButton.Start, PadLayer.Right), On(GameAction.Help, PadButton.Back, PadLayer.Right),

        On(GameAction.HangarUndo, PadButton.North, place: PadPlace.Hangar), On(GameAction.HangarRedo, PadButton.North, PadLayer.Left, PadPlace.Hangar),
        On(GameAction.HangarSymmetry, PadButton.West, place: PadPlace.Hangar), On(GameAction.HangarAngleSnap, PadButton.West, PadLayer.Left, PadPlace.Hangar),
        On(GameAction.HangarDelete, PadButton.East, PadLayer.Left, PadPlace.Hangar), On(GameAction.HangarFrame, PadButton.RightStick, place: PadPlace.Hangar),
        On(GameAction.HangarSearch, PadButton.LeftStick, place: PadPlace.Hangar), On(GameAction.HangarOpen, PadButton.Back, place: PadPlace.Hangar),
        On(GameAction.HangarSave, PadButton.Start, PadLayer.Left, PadPlace.Hangar), On(GameAction.HangarNew, PadButton.Back, PadLayer.Left, PadPlace.Hangar),
        On(GameAction.HangarTurnLeft, PadButton.Left, PadLayer.Left, PadPlace.Hangar), On(GameAction.HangarTurnRight, PadButton.Right, PadLayer.Left, PadPlace.Hangar),
        On(GameAction.HangarRaise, PadButton.Up, PadLayer.Left, PadPlace.Hangar), On(GameAction.HangarLower, PadButton.Down, PadLayer.Left, PadPlace.Hangar),

        Stick(GameAction.PitchDown, PadGlyphs.Main(StickWay.Up)), Stick(GameAction.PitchUp, PadGlyphs.Main(StickWay.Down)), Stick(GameAction.YawLeft, PadGlyphs.Main(StickWay.Left)),
        Stick(GameAction.YawRight, PadGlyphs.Main(StickWay.Right)), Stick(GameAction.RollLeft, Shoulder(PadLayer.Left) + PadGlyphs.Main(StickWay.Left)),
        Stick(GameAction.RollRight, Shoulder(PadLayer.Left) + PadGlyphs.Main(StickWay.Right)), Stick(GameAction.ThrottleUp, PadGlyphs.Of(PadButton.RightTrigger)),
        Stick(GameAction.ThrottleDown, PadGlyphs.Of(PadButton.LeftTrigger)), Stick(GameAction.TranslateForward, Shoulder(PadLayer.Right) + PadGlyphs.Of(PadButton.RightTrigger)),
        Stick(GameAction.TranslateBack, Shoulder(PadLayer.Right) + PadGlyphs.Of(PadButton.LeftTrigger)), Stick(GameAction.TranslateUp, Shoulder(PadLayer.Right) + PadGlyphs.Main(StickWay.Up)),
        Stick(GameAction.TranslateDown, Shoulder(PadLayer.Right) + PadGlyphs.Main(StickWay.Down)), Stick(GameAction.TranslateLeft, Shoulder(PadLayer.Right) + PadGlyphs.Main(StickWay.Left)),
        Stick(GameAction.TranslateRight, Shoulder(PadLayer.Right) + PadGlyphs.Main(StickWay.Right)),
        Stick(GameAction.WarpStop, PadGlyphs.Of(PadButton.East)),
        // Whoever walks through the instruments finds them all there.
        Stick(GameAction.ShowEverything, PadGlyphs.Of(PadButton.Back)),
        // The page next to the parts and craft.
        Stick(GameAction.Computer, Shoulder(PadLayer.Left) + PadGlyphs.Of(PadButton.Up) + ", " + PadGlyphs.Of(PadButton.RightBumper)),
        // These two are entries in menus, which one button opens.
        Stick(GameAction.QuickLoad, PadGlyphs.Of(PadButton.Start)), Stick(GameAction.Fullscreen, PadGlyphs.Of(PadButton.Start)),
    ];
    private static readonly Dictionary<GameAction, PadActionInfo> ByAction = Actions.ToDictionary(a => a.Action);
    internal static PadActionInfo? Info(GameAction action) => ByAction.GetValueOrDefault(action);

    /// <summary>Whether a button may be given away. Yes, back, menu and the way into the instruments mean the same everywhere.
    /// The map keeps three for itself, so what is put there works in the cockpit only.</summary>
    internal static bool Free(PadChord chord, PadPlace place) => chord.Button is not (PadButton.Guide or PadButton.LeftBumper or PadButton.RightBumper)
        && (chord.Layer != PadLayer.None || chord.Button is not (PadButton.Start or PadButton.East or PadButton.LeftTrigger or PadButton.RightTrigger))
        && (place == PadPlace.Hangar
            ? chord.Layer != PadLayer.Right && chord.Button != PadButton.South && (chord.Layer != PadLayer.None || chord.Button is not (PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right))
            : chord != new PadChord(PadButton.Back)
                && (chord.Layer != PadLayer.Right || chord.Button is PadButton.LeftStick or PadButton.RightStick or PadButton.Start or PadButton.Back)
                && (place != PadPlace.Map || chord != new PadChord(PadButton.South) && chord != new PadChord(PadButton.Up) && chord != new PadChord(PadButton.Down)));

    private readonly GameSettings _settings; private readonly Dictionary<GameAction, PadChord> _chords = [];
    internal PadMap(GameSettings settings)
    {
        _settings = settings; var own = new List<(GameAction Action, PadChord Chord)>();
        foreach (var a in Actions)
            if (a.Default is { } usual)
            {
                _chords[a.Action] = usual;
                if (settings.PadBindings.TryGetValue(a.Action.ToString(), out string? text) && PadChord.Parse(text) is { } chord && Free(chord, a.Place)) own.Add((a.Action, chord));
            }
        foreach (var (action, chord) in own) _chords[action] = chord;
        // Written by hand, or by a version with other buttons: two actions on one. Given out one by one they make room for each other.
        if (!Actions.Any(a => a.Default is not null && OnTheSame(a, _chords[a.Action]).Any())) return;
        foreach (var a in Actions) if (a.Default is { } usual) _chords[a.Action] = usual;
        foreach (var (action, chord) in own) Bind(action, chord);
    }
    /// <summary>Other actions that a button also means, in a place where this one is wanted.</summary>
    private IEnumerable<PadActionInfo> OnTheSame(PadActionInfo info, PadChord chord) => Actions.Where(a => a != info && (a.Place & info.Place) != 0 && _chords.TryGetValue(a.Action, out var own) && own == chord);

    internal PadChord? this[GameAction action] => _chords.TryGetValue(action, out var chord) ? chord : null;
    /// <summary>What a button means in one place, or null.</summary>
    internal PadActionInfo? ActionFor(PadChord chord, PadPlace place)
    { foreach (var a in Actions) if ((a.Place & place) != 0 && _chords.TryGetValue(a.Action, out var own) && own == chord) return a; return null; }
    /// <summary>The way to do something, ready to stand in a sentence.</summary>
    internal string NameOf(GameAction action) => Info(action) is not { } info ? "" : info.Shown ?? _chords[action].Sign(info.Hold);

    /// <summary>Gives an action another button. Whoever had it takes the old one, so that nothing is ever out of reach. That can push out a third,
    /// because some actions are only for the cockpit or only for the map; it then takes the button that has just come free there.</summary>
    internal bool Bind(GameAction action, PadChord chord)
    {
        if (Info(action) is not { Default: not null } info || !Free(chord, info.Place)) return false;
        var old = _chords[action]; if (old == chord) return true;
        var moves = new List<(PadActionInfo Info, PadChord To)> { (info, chord) };
        for (int i = 0; i < moves.Count; i++)
            foreach (var other in OnTheSame(moves[i].Info, moves[i].To))
            {
                if (moves.Exists(m => m.Info == other)) continue;
                var to = moves[i].To == chord ? old : chord; if (!Free(to, other.Place)) return false; moves.Add((other, to));
            }
        foreach (var (moved, to) in moves) Set(moved.Action, to);
        return true;
    }
    private void Set(GameAction action, PadChord chord)
    {
        _chords[action] = chord;
        if (chord == Info(action)!.Default) _settings.PadBindings.Remove(action.ToString()); else _settings.PadBindings[action.ToString()] = chord.ToString();
    }
    internal void Reset() { _settings.PadBindings.Clear(); foreach (var a in Actions) if (a.Default is { } usual) _chords[a.Action] = usual; }

    /// <summary>In words, for the page that shows the layout and for anybody who cannot tell the signs apart.</summary>
    internal static string Words(PadButton button) => button switch
    {
        PadButton.South => "Lower button", PadButton.East => "Right button", PadButton.West => "Left button", PadButton.North => "Upper button",
        PadButton.LeftBumper => "Left shoulder", PadButton.RightBumper => "Right shoulder", PadButton.LeftTrigger => "Left trigger", PadButton.RightTrigger => "Right trigger",
        PadButton.LeftStick => "Press the left stick", PadButton.RightStick => "Press the right stick", PadButton.Up => "Cross, up", PadButton.Down => "Cross, down",
        PadButton.Left => "Cross, left", PadButton.Right => "Cross, right", PadButton.Start => "Menu button", PadButton.Back => "View button", _ => "Guide button",
    };
    internal static string Words(PadChord chord) => chord.Layer == PadLayer.None ? Words(chord.Button)
        : $"{Words(PadChord.ShoulderOf(chord.Layer))} and {char.ToLowerInvariant(Words(chord.Button)[0])}{Words(chord.Button)[1..]}";
}
