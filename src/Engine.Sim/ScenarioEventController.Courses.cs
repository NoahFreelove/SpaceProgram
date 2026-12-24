using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Engine.Core;

namespace Engine.Sim;

// Sending one world into another takes a few rounds of integrating both, which may last seconds. It is a pure function of the system, the
// tick and what the event asks for, so it can be worked out on another thread while the date is still ahead. Whoever asks gets the same
// answer to the last bit, whether it was ready, half done or not begun: it is always worked out from a copy, and only taken if nothing differs.
public sealed partial class ScenarioEventController
{
    /// <summary>In how many steps an aimed event may be put off, up to twice the time it asked for.</summary>
    private const int Delays = 16;
    /// <param name="System">Every body and its orbit, as text.</param>
    private sealed record Question(string System, long Tick, string Opener);
    private readonly record struct Way(string Body, OrbitalState Sent);
    /// <summary>By event id. A preview of an event shares them with the world it is a preview of.</summary>
    private Dictionary<string, (Question Asked, Task<Way> Answer)> _courses = new(StringComparer.Ordinal);
    private bool _lookedAhead;

    /// <summary>Starts on the courses whose dates are known. Costs next to nothing if there are none.</summary>
    private void LookAhead()
    {
        if (_lookedAhead) return; _lookedAhead = true; string? system = null;
        for (int i = 0; i < _states.Length; i++)
        {
            if (_states[i].Phase != ScenarioEventPhase.Armed || Needs(i).Triggers is not { Length: > 0 } triggers || triggers.Any(t => t.Type != "atTime")) continue;
            var opener = Scenario.Definitions[i].Effects.FirstOrDefault(IsOpener); long due = triggers.Max(t => ToTick(t.Seconds));
            if (due <= _clock.TickCount || opener.ValueKind == JsonValueKind.Undefined || !opener.TryGetProperty("aim", out _) || EventScenario.Text(opener, "type") != "promoteNBody") continue;
            var asked = new Question(system ??= _bodies.HierarchyJsonInternal(), due, opener.GetRawText()); if (_courses.TryGetValue(_states[i].Id, out var known) && known.Asked == asked) continue;
            double step = _clock.FixedDeltaTime, epoch = _clock.EpochSeconds; _courses[_states[i].Id] = (asked, Task.Run(() => WorkOut(asked, step, epoch)));
        }
    }

    private (CelestialBody, OrbitalState)? Course(int index, JsonElement opener, CelestialBody[] bodies)
    {
        if (!opener.TryGetProperty("aim", out _)) return null; string id = _states[index].Id; var asked = new Question(_bodies.HierarchyJsonInternal(), _clock.TickCount, opener.GetRawText());
        if (!_courses.TryGetValue(id, out var known) || known.Asked != asked)
        {
            var answer = new TaskCompletionSource<Way>(); _courses[id] = known = (asked, answer.Task);
            try { answer.SetResult(WorkOut(asked, _clock.FixedDeltaTime, _clock.EpochSeconds)); } catch (Exception ex) { answer.SetException(ex); }
        }
        var way = known.Answer.GetAwaiter().GetResult(); return (_system[way.Body], way.Sent);
    }

    private static Way WorkOut(Question asked, double step, double epoch)
    {
        var system = StarSystem.LoadFromJson(asked.System); var clock = new SimClock(step, epoch); clock.Advance(asked.Tick); using var json = JsonDocument.Parse(asked.Opener); var opener = json.RootElement; var a = opener.GetProperty("aim");
        CelestialBody body = system[EventScenario.Text(a, "body")], at = system[EventScenario.Text(a, "at")]; var names = opener.GetProperty("bodies").EnumerateArray().Select(n => n.GetString()).ToHashSet(StringComparer.Ordinal); if (EventScenario.Text(opener, "type") == "spawnIntruder") names.Add(EventScenario.Text(opener, "name"));
        CelestialBody[] all = [.. system.Bodies.Where(b => names.Contains(b.Name))]; var options = Options(opener); double after = EventScenario.Number(a, "afterSeconds"), sine = EventScenario.Number(a, "impactParameter", 0);
        // Where two moons stand is a matter of the date, and from some places the way in that time would lead through their planet. Then it takes a little longer.
        for (int later = 0; ; later++)
            try { return new(body.Name, new CollisionCourse(after * (1 + later / (double)Delays), sine).Aim(body, at, clock.CurrentSeconds, Rehearse)); }
            catch (InvalidOperationException) when (later < Delays) { }

        // A window that is only thought of: place and motion of the one as seen from the other later on.
        OrbitalState Rehearse(OrbitalState sent, double time)
        {
            var window = new NBodyWindow(-1, system, clock, all, options, _ => { }, sent: (body, sent)); OrbitalState one = window.RootState(body, time), two = window.RootState(at, time); return new(one.Position - two.Position, one.Velocity - two.Velocity);
        }
    }
}
