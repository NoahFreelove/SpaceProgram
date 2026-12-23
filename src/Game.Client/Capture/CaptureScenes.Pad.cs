using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Capture;

/// <summary>Played with a pad and nothing else: every script here presses buttons and pushes sticks, the way a thumb does.</summary>
internal static partial class CaptureScenes
{
    /// <summary>Two thumbs and two index fingers.</summary>
    private sealed class Thumbs(Hand h)
    {
        private readonly ScriptedPad _pad = Plug(h.Services);
        private static ScriptedPad Plug(GameServices services) { services.Ui.ScriptedPointer = null; services.App.Thumbs.Plugged = true; return services.App.Thumbs; }
        internal Hand Hand => h;
        internal IScreen Screen => h.Screen; internal FlightScreen Flight => h.Flight;

        internal IEnumerable<object> Press(PadButton button, PadLayer layer = PadLayer.None, int frames = 2, int settle = 3)
        {
            if (layer != PadLayer.None) { _pad.Down.Add(PadChord.ShoulderOf(layer)); yield return 2; }
            _pad.Down.Add(button); yield return frames; _pad.Down.Remove(button); yield return 1; if (layer != PadLayer.None) _pad.Down.Remove(PadChord.ShoulderOf(layer)); yield return settle;
        }
        /// <summary>Whatever the layout says does this.</summary>
        internal IEnumerable<object> Do(GameAction action, int settle = 3)
        {
            var info = PadMap.Info(action)!; if (h.Services.Pad.Map[action] is not { } chord) throw new InvalidOperationException($"{action} is on a stick."); int hold = info.Hold ? 32 : 2;
            return info.Hold && h.Screen is FlightScreen ? Holding(chord, hold) : Press(chord.Button, chord.Layer, hold, settle);
        }
        /// <summary>The flight goes on while the button is held, as it would for a player.</summary>
        private IEnumerable<object> Holding(PadChord chord, int frames)
        { _pad.Down.Add(chord.Button); for (int i = 0; i < frames; i++) { if (!h.Flight.Overlays.Any) h.Flight.FixedTick(); yield return 1; } _pad.Down.Remove(chord.Button); yield return 3; }
        internal void Push(Vector2 left = default, Vector2 right = default) { _pad.Left = left; _pad.Right = right; }
        internal void Hold(PadButton button, bool down = true) { if (down) _pad.Down.Add(button); else _pad.Down.Remove(button); }

        private static Focus.Spot? Seen(string name) => Focus.Spots.Where(s => s.Name == name).Cast<Focus.Spot?>().FirstOrDefault() ?? Focus.Spots.Where(s => s.Name.StartsWith(name, StringComparison.Ordinal)).Cast<Focus.Spot?>().FirstOrDefault();
        /// <summary>Walks to a control with the cross, step by step, looking again after each.</summary>
        internal IEnumerable<object> Go(string name)
        {
            yield return 6;
            for (int steps = 0; steps < 60; steps++)
            {
                if (Seen(name) is not { } to) { Lost(name, "is not on the screen"); yield break; }
                if (Focus.Current == to.Id) yield break;
                if (Way(Focus.Spots, Focus.Current, to.Id) is not { } way) { Lost(name, $"cannot be reached from \"{Focus.CurrentName}\""); yield break; }
                yield return Press(way, settle: 5);
            }
            Lost(name, "was never reached");
        }
        private static void Lost(string name, string why) { Console.WriteLine($"  \"{name}\" {why}; there are: {string.Join(", ", Focus.Spots.Select(s => s.Name).Distinct())}"); Environment.ExitCode = 1; }
        internal IEnumerable<object> Choose(string name) { yield return Go(name); if (Seen(name) is { Enabled: false }) Lost(name, "cannot be pressed"); yield return Press(PadButton.South, settle: 6); }
        internal IEnumerable<object> Shot(string name, int settle = 30) { yield return settle; h.Snap(name); yield return 1; }
    }

    /// <summary>The first step of the shortest walk from one control to another, or null when there is none.</summary>
    internal static PadButton? Way(IReadOnlyList<Focus.Spot> spots, uint from, uint to)
    {
        PadButton[] ways = [PadButton.Up, PadButton.Right, PadButton.Down, PadButton.Left]; var first = new Dictionary<uint, PadButton?> { [from] = null }; var open = new Queue<uint>([from]);
        while (open.TryDequeue(out uint at))
        {
            if (at == to) return first[at];
            var here = spots.Where(s => s.Id == at).Cast<Focus.Spot?>().FirstOrDefault();
            foreach (var way in ways) if (Focus.Toward(spots, here, way) is { } next && first.TryAdd(next.Id, first[at] ?? way)) open.Enqueue(next.Id);
        }
        return null;
    }

    [CaptureGroup] private static IEnumerable<CaptureScene> PadScenes()
    {
        yield return Played("pad-flight", s => StageFlight(s, LaunchKind.Pad, 0), PadFlight);
    }

    private static IEnumerable<object> PadFlight(Hand h)
    {
        var t = new Thumbs(h); yield return 40; var flight = h.Flight.Session; yield return t.Do(GameAction.ThrottleFull); yield return h.Seconds(1); yield return t.Shot("throttle", 4);
        t.Hold(PadButton.South); for (int i = 0; i < 14; i++) { h.Flight.FixedTick(); yield return 1; } yield return t.Shot("stage-hold", 1); for (int i = 0; i < 20; i++) { h.Flight.FixedTick(); yield return 1; } t.Hold(PadButton.South, false);
        yield return h.Seconds(6); t.Hold(PadButton.LeftBumper); yield return h.Seconds(1); yield return t.Shot("left", 20); t.Hold(PadButton.LeftBumper, false); yield return 4;
        t.Hold(PadButton.RightBumper); yield return h.Seconds(1); yield return t.Shot("right", 20); t.Hold(PadButton.RightBumper, false); yield return 4;
        double before = flight.Telemetry.Orientation.W; t.Push(new(.7f, 0)); yield return h.Seconds(3); t.Push(right: new(.8f, .3f)); yield return h.Seconds(1); t.Push(); yield return t.Shot("leaning", 2); Console.WriteLine($"  turned {before:0.000} to {flight.Telemetry.Orientation.W:0.000}, throttle {flight.Controls.Throttle:0.00}");
        yield return t.Press(PadButton.Up, PadLayer.Right); Console.WriteLine($"  SAS {flight.Controls.Sas}"); yield return t.Press(PadButton.Back); yield return t.Shot("panel"); yield return t.Go("sas5"); yield return t.Shot("panel-sas"); yield return t.Press(PadButton.East);
        yield return t.Do(GameAction.PartList); yield return t.Shot("parts"); yield return t.Press(PadButton.East); yield return t.Do(GameAction.ToggleMap); yield return t.Shot("map", 60);
        t.Push(new(.5f, .5f)); yield return 25; t.Push(); yield return t.Shot("map-point", 20);
        yield return t.Do(GameAction.PlanTrip); yield return t.Shot("trip", 60); yield return t.Choose("to-Luna"); yield return t.Shot("trip-luna", 200);
    }
}
