using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Platform;
using Game.Client.Ui;

namespace Game.Client.Pads;

/// <param name="Repeat">The cross or the left stick is being held, and this is one more step.</param>
/// <param name="Stick">The left stick was pushed this way. Screens without a list to walk through ignore it.</param>
/// <param name="Tap">A shoulder was pressed and let go of without anything else in between.</param>
internal readonly record struct PadPress(PadButton Button, PadLayer Layer = PadLayer.None, bool Repeat = false, bool Stick = false, bool Tap = false)
{
    internal PadChord Chord => new(Button, Layer);
}

/// <summary>No pads at all.</summary>
internal sealed class NoPads : IPadSource { public void Read(List<PadReading> pads, List<string> strangers) { } }

/// <summary>A pad held by a script. Captures and tests play with it.</summary>
internal sealed class ScriptedPad : IPadSource
{
    internal bool Plugged { get; set; } = true;
    internal HashSet<PadButton> Down { get; } = []; internal Vector2 Left { get; set; } internal Vector2 Right { get; set; }
    public void Read(List<PadReading> pads, List<string> strangers)
    {
        if (!Plugged) return;
        uint buttons = 0; foreach (var b in Down) if (b < PadButton.LeftTrigger) buttons |= PadReading.Bit(b);
        pads.Add(new(0, "Scripted pad", buttons, Left, Right, Down.Contains(PadButton.LeftTrigger) ? 1 : 0, Down.Contains(PadButton.RightTrigger) ? 1 : 0));
    }
}

/// <summary>The pad as the game sees it: what is held, what was just pressed, and whether the player is using it at all.</summary>
internal sealed class PadInput
{
    private const double RepeatAfter = .38, RepeatEvery = .105, TapWithin = .45; private const float StepAt = .55f, StepEnds = .35f, TriggerCurve = 1.3f;
    private readonly GameSettings _settings; private readonly Queue<PadPress> _presses = new(); private readonly Dictionary<PadButton, double> _shoulders = [];
    private double _clock, _held; private PadButton? _way, _stick; private bool _inUse;

    internal PadInput(IPadSource source, GameSettings settings) { _settings = settings; Deck = new(source); Map = new(settings); Deck.Changed += (_, here) => _lost |= !here && Deck.Lost && _inUse; }
    internal PadDeck Deck { get; }
    internal PadMap Map { get; }
    /// <summary>True while the pad was touched more recently than keyboard and mouse. Everything on screen that names a key or a button follows this.</summary>
    internal bool InUse { get => _inUse && Deck.Connected; set => _inUse = value; }
    private bool _lost;
    /// <summary>True once when the pad that the player was using has gone.</summary>
    internal bool TakeLost() { bool lost = _lost; _lost = false; return lost; }
    /// <summary>The shoulder that is held. The one that went down first wins.</summary>
    internal PadLayer Layer { get; private set; }
    internal bool Held(PadButton button) => Deck.Held(button);

    private Vector2 Feel(Vector2 raw) => PadFeel.Stick(raw, Dead, Math.Clamp(_settings.PadCurve, 1, 3));
    private float Dead => Math.Clamp(_settings.PadDeadZone, .02f, .5f);
    /// <summary>The stick that flies, and the one that looks around. Players may swap them.</summary>
    internal Vector2 Main => Feel(_settings.PadSwapSticks ? Deck.RightStick : Deck.LeftStick);
    internal Vector2 View => Feel(_settings.PadSwapSticks ? Deck.LeftStick : Deck.RightStick);
    /// <summary>Whether the stick rolls and a shoulder turns, instead of the other way round.</summary>
    internal bool RollFirst => _settings.PadRollFirst;
    /// <summary>-1 to 1: how far the right trigger is pulled, less the left one.</summary>
    internal float Triggers => PadFeel.Trigger(Deck.RightTrigger, TriggerCurve) - PadFeel.Trigger(Deck.LeftTrigger, TriggerCurve);

    internal bool Next(out PadPress press) => _presses.TryDequeue(out press);
    internal void Forget() => _presses.Clear();

    /// <summary>Takes in what has happened on the pads. Cheap, so it may be called before every step.</summary>
    internal void Poll()
    {
        Deck.DeadZone = Dead; Deck.Poll();
        while (Deck.Next(out var e))
        {
            bool shoulder = e.Button is PadButton.LeftBumper or PadButton.RightBumper; var side = e.Button == PadButton.RightBumper ? PadLayer.Right : PadLayer.Left;
            if (e.Down)
            {
                _inUse = true; if (!shoulder) _shoulders.Clear(); else _shoulders[e.Button] = _clock;
                _presses.Enqueue(new(e.Button, shoulder ? PadLayer.None : Layer)); if (shoulder && Layer == PadLayer.None) Layer = side;
                if (Way(e.Button)) { _way = e.Button; _held = 0; }
                continue;
            }
            if (e.Button == _way && _stick is null) _way = null;
            if (!shoulder) continue;
            if (_shoulders.Remove(e.Button, out double since) && _clock - since < TapWithin) _presses.Enqueue(new(e.Button, Tap: true));
            if (Layer == side) Layer = Held(side == PadLayer.Left ? PadButton.RightBumper : PadButton.LeftBumper) ? side == PadLayer.Left ? PadLayer.Right : PadLayer.Left : PadLayer.None;
        }
    }
    private static bool Way(PadButton b) => b is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right;

    /// <summary>Lets time pass: a direction that is held steps again and again.</summary>
    internal void Advance(double seconds)
    {
        _clock += seconds; PadGlyphs.Swapped = _settings.PadSwapSticks; var push = _settings.PadSwapSticks ? Deck.RightStick : Deck.LeftStick;
        if (Deck.Busy) _inUse = true;
        // Pushing a stick must not walk through a list and fly at once, so a shoulder turns the walking off.
        PadButton? toward = Layer != PadLayer.None || push.Length() < (_stick is null ? StepAt : StepEnds) ? null
            : Math.Abs(push.X) > Math.Abs(push.Y) ? push.X > 0 ? PadButton.Right : PadButton.Left : push.Y > 0 ? PadButton.Up : PadButton.Down;
        if (toward != _stick)
        {
            _stick = toward; if (toward is { } way) { _way = way; _held = 0; _presses.Enqueue(new(way, Stick: true)); } else _way = null;
        }
        if (_way is not { } on) return;
        double before = _held; _held += seconds; if (_held < RepeatAfter) return;
        if (Math.Floor((_held - RepeatAfter) / RepeatEvery) > Math.Floor((before - RepeatAfter) / RepeatEvery)) _presses.Enqueue(new(on, Layer, Repeat: true, Stick: _stick is not null));
    }
}
