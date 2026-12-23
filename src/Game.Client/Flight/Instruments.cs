using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>How much of the cockpit is on the screen by itself. Everything can be had at any time; this is about what comes unasked.</summary>
internal enum HowMuch { Full, Calm, Bare }

internal enum Instrument { Time, Ball, Speed, Altitude, Systems, Goals, Stages, Orbit, Burn }

/// <summary>Away leaves a small mark at the place; brief is the figures that matter now; full is all of it.</summary>
internal enum Extent { Away, Brief, Full }

/// <summary>What decides how much of an instrument is wanted, besides the part of the flight.</summary>
/// <param name="Flying">On the map: the craft is under way in a manner that needs watching.</param>
/// <param name="StageDue">The next press is what the craft is waiting for.</param>
/// <param name="CanStage">There is a stage burning or one left to drop.</param>
/// <param name="Stores">Something aboard is running out, or in use.</param>
/// <param name="GoalsNew">A goal has been met or a new one set.</param>
/// <param name="Readings">Something here can be measured.</param>
/// <param name="BurnSoon">A planned burn is a few minutes off, or running.</param>
/// <param name="Hurried">Time runs faster than usual, or stands still.</param>
/// <param name="Lesson">What the coach is teaching. Whatever a lesson speaks of is on the screen.</param>
internal readonly record struct Moment(FlightPhase Phase, bool Map = false, bool Planning = false, bool Flying = false, bool StageDue = false, bool CanStage = true, bool Stores = false,
    bool GoalsNew = false, bool Readings = false, bool BurnSoon = false, bool Hurried = false, string? Lesson = null);

/// <summary>Decides how much of each instrument shows. In flight the picture belongs to the craft and the world: what this part of the flight does not
/// need steps back to a small mark in its place, and comes back for the pointer, for a pin, for one key, or by itself when it matters.</summary>
internal sealed class Instruments(GameSettings settings)
{
    private const double Look = .15, Leave = .45;
    private static readonly Instrument[] All = Enum.GetValues<Instrument>();
    private readonly record struct Place(Vector2 Min, Vector2 Max);
    private readonly Place[] _place = new Place[All.Length]; private readonly double[] _over = new double[All.Length], _away = new double[All.Length]; private readonly bool[] _open = new bool[All.Length], _drawn = new bool[All.Length], _any = new bool[All.Length], _stepped = new bool[All.Length];
    private readonly float[] _tall = new float[All.Length], _shown = new float[All.Length]; private float _ease = 1; private Moment _moment; private bool _first = true;
    private readonly Place[] _sign = new Place[All.Length]; private readonly bool[] _under = new bool[All.Length];

    /// <summary>Everything at once, until the key is pressed again.</summary>
    internal bool Everything { get; set; }
    /// <summary>A pad walks through the instruments, so they are all there to walk to.</summary>
    internal bool Hands { get; set; }
    internal Moment Now => _moment;
    /// <summary>Another flight: nothing glides into place from where it was in the last one.</summary>
    internal void Reset() { _first = true; Array.Clear(_open); Array.Clear(_over); Array.Clear(_drawn); }

    // ---- what the moment wants ------------------------------------------

    /// <summary>What a lesson speaks of, and how much of it has to be there to follow it.</summary>
    internal static (Instrument What, Extent Least)? Taught(string? lesson) => lesson switch
    {
        "throttle" or "turn-east" => (Instrument.Ball, Extent.Full), "ignition" or "wake-engine" => (Instrument.Stages, Extent.Full), "stage" or "drop-stages" => (Instrument.Stages, Extent.Brief),
        "coast" or "circularize" => (Instrument.Orbit, Extent.Brief), "warp" => (Instrument.Time, Extent.Brief), "shield-first" => (Instrument.Ball, Extent.Full), "parachute" or "parachute-wait" or "land" => (Instrument.Altitude, Extent.Brief),
        "measure" => (Instrument.Goals, Extent.Brief), _ => null,
    };

    /// <summary>How much of an instrument this moment wants by itself, before anybody asks for more.</summary>
    internal static Extent Wanted(HowMuch much, Instrument what, in Moment m)
    {
        // The burn editor says what the orbit will be, which is what matters while planning.
        if (what == Instrument.Orbit && m.Map && m.Planning) return Extent.Away; if (much == HowMuch.Full) return Extent.Full;
        var level = much == HowMuch.Calm ? Calm(what, m) : Bare(what, m); return Taught(m.Lesson) is { } lesson && lesson.What == what && lesson.Least > level ? lesson.Least : level;
    }

    private static Extent Calm(Instrument what, in Moment m) => what switch
    {
        Instrument.Time => Extent.Brief,
        Instrument.Ball => !m.Map || m.Flying ? Extent.Full : Extent.Away,
        Instrument.Speed => m.Phase is FlightPhase.Pad or FlightPhase.Landed ? Extent.Away : Extent.Brief,
        Instrument.Altitude => m.Phase is FlightPhase.Pad or FlightPhase.Landed or FlightPhase.Docking ? Extent.Away : Extent.Brief,
        Instrument.Systems => m.Stores ? Extent.Brief : Extent.Away,
        Instrument.Goals => m.Phase == FlightPhase.Pad || m.GoalsNew ? Extent.Full : Extent.Brief,
        Instrument.Stages => m.Map ? m.Flying && m.CanStage || m.StageDue ? Extent.Brief : Extent.Away : m.Phase == FlightPhase.Pad ? Extent.Full
            : m.StageDue || m.CanStage && m.Phase is FlightPhase.Ascent or FlightPhase.Burn or FlightPhase.Landing or FlightPhase.Descent ? Extent.Brief : Extent.Away,
        Instrument.Orbit => m.Map || m.Phase is FlightPhase.Ascent or FlightPhase.Coast or FlightPhase.Orbit or FlightPhase.Burn ? Extent.Brief : Extent.Away,
        Instrument.Burn => m.BurnSoon ? Extent.Full : Extent.Brief,
        _ => Extent.Full,
    };

    /// <summary>Only what flies the craft, and what cannot wait.</summary>
    private static Extent Bare(Instrument what, in Moment m) => what switch
    {
        Instrument.Time => m.Map || m.Hurried ? Extent.Brief : Extent.Away,
        Instrument.Speed or Instrument.Altitude => m.Phase is FlightPhase.Coast or FlightPhase.Orbit ? Extent.Away : Calm(what, m),
        Instrument.Goals => m.GoalsNew || m.Phase == FlightPhase.Pad ? Extent.Brief : Extent.Away,
        Instrument.Stages => m.StageDue || m.Phase == FlightPhase.Pad && !m.Map ? Extent.Brief : Extent.Away,
        Instrument.Orbit => m.Map || m.Phase is FlightPhase.Ascent or FlightPhase.Burn ? Extent.Brief : Extent.Away,
        _ => Calm(what, m),
    };

    // ---- what it gets ---------------------------------------------------

    /// <param name="free">The pointer is not busy with a menu, a burn or the camera.</param>
    internal void Begin(in Moment moment, double seconds, bool free)
    {
        _moment = moment; _ease = _first ? 1 : 1 - MathF.Exp(-(float)seconds * 13); var mouse = ImGui.GetIO().MousePos; free &= !ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.IsMouseDown(ImGuiMouseButton.Middle);
        Array.Clear(_stepped);
        foreach (var i in All)
        {
            int n = (int)i; if (!_drawn[n]) { _open[n] = _under[n] = false; _over[n] = 0; continue; } _drawn[n] = false; bool on = Kit.Inside(mouse, _place[n].Min, _place[n].Max);
            _over[n] = on && free && !ImGui.IsMouseDown(ImGuiMouseButton.Left) ? _over[n] + seconds : on ? _over[n] : 0; _away[n] = on ? 0 : _away[n] + seconds;
            // A click on a sign means it is wanted. Until the pointer has left the sign, what came up under it is not to be pressed: the button that drops a stage is one of those.
            bool sign = Gone(i), click = on && free && sign && ImGui.IsMouseClicked(ImGuiMouseButton.Left); if (click || sign && !_open[n] && _over[n] >= Look) { _sign[n] = _place[n]; _under[n] = true; }
            _under[n] &= Kit.Inside(mouse, _sign[n].Min, _sign[n].Max);
            if (click || _over[n] >= Look) _open[n] = true; else if (_away[n] >= Leave) _open[n] = false;
        }
    }
    internal void End() => _first = false;

    internal bool Pinned(Instrument what) => settings.PinnedInstruments.Contains(what.ToString());
    internal void Pin(Instrument what, bool on) { settings.PinnedInstruments.RemoveAll(p => p == what.ToString()); if (on) settings.PinnedInstruments.Add(what.ToString()); }

    internal Extent Of(Instrument what)
    {
        var level = Wanted(settings.Instruments, what, _moment); if (level == Extent.Full) return level;
        return Everything || Hands || Pinned(what) || _open[(int)what] ? Extent.Full : level;
    }
    /// <summary>Whether it is only here because somebody asked, so that a pin makes sense.</summary>
    internal bool Asked(Instrument what) => Pinned(what) || Of(what) == Extent.Full && Wanted(settings.Instruments, what, _moment) != Extent.Full;

    /// <summary>Where an instrument is just now. The pointer opens it from there.</summary>
    internal void At(Instrument what, Vector2 min, Vector2 size) { _place[(int)what] = new(min, min + size); _drawn[(int)what] = true; }

    /// <summary>A height that glides to where it should be instead of jumping.</summary>
    internal float Tall(Instrument what, float height)
    {
        ref float h = ref _tall[(int)what]; h = _first || h == 0 || _shown[(int)what] < .05f ? height : h + (height - h) * _ease; if (Math.Abs(h - height) < .6f) h = height; return MathF.Round(h);
    }
    /// <summary>How much of an instrument is there while it comes or goes, from 0 to 1.</summary>
    /// <param name="any">Whether it has anything to show at all.</param>
    internal float Shown(Instrument what, bool any = true)
    {
        int n = (int)what; _any[n] = any; float target = any && Of(what) != Extent.Away ? 1 : 0; ref float s = ref _shown[n]; if (_first) return s = target; if (_stepped[n]) return s;
        _stepped[n] = true; s += (target - s) * _ease; if (Math.Abs(s - target) < .02f) s = target; return s;
    }
    /// <summary>It has come up under a pointer that was only after its sign.</summary>
    internal bool Under(Instrument what) => _under[(int)what];
    /// <summary>Nothing to be seen of it but the mark.</summary>
    internal bool Gone(Instrument what) => !_any[(int)what] || Of(what) == Extent.Away;
}
