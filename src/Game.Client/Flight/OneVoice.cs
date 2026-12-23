using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Game.Client.Flight;

/// <summary>How much a line wants to be heard, the most urgent first.</summary>
/// <remarks>An alarm is said at once. A warning and news wait for the line before them. A notice is an answer to something the pilot did and soon
/// goes stale. An echo only confirms what can be seen anyway, and is said when nobody else has anything to say.</remarks>
internal enum Urgency { Alarm, Warning, News, Notice, Echo }

/// <summary>One short line at the top of the screen.</summary>
/// <param name="Topic">What it is about. Two lines about the same thing never both get a turn: the later one takes the place of the earlier.</param>
/// <param name="Title">Two or three words in colour before the text.</param>
internal sealed record Line(string Text, Vector4 Color, Urgency Urgency, double Seconds, string Topic, string? Title = null)
{
    /// <summary>What a click on it does, and the key for that.</summary>
    internal Action? Act { get; init; }
    internal string? Key { get; init; }
    /// <summary>For a condition that lasts: goes on being said until it is over, whenever nothing else is.</summary>
    internal bool Stays { get; init; }
    internal double Age, Waited, Owed, Ending = double.PositiveInfinity;
    /// <summary>How long it takes to read without hurry.</summary>
    internal double Reading => Math.Min(Seconds, Math.Clamp(1.4 + (Text.Length + (Title?.Length ?? 0)) * .045, 2, 7));
    /// <summary>How long it is worth waiting for a turn.</summary>
    internal double Patience => Urgency switch { Urgency.Alarm or Urgency.Warning => double.PositiveInfinity, Urgency.News => 60, Urgency.Notice => 12, _ => 2 };
    internal float Opacity => (float)Math.Min(Math.Clamp(Age / .18, 0, 1), Math.Clamp((Ending - Age) / Fade, 0, 1));
    internal const double Fade = .3;
}

/// <summary>Decides who may speak. However much happens at once, there is one short line on the screen, and nothing is said twice.</summary>
/// <remarks>What never gets a turn is in the flight log, which <see cref="FlightHud"/> keeps. Longer texts, somebody talking or a lesson, have a
/// place of their own; <see cref="MaySpeak"/> and <see cref="MayTeach"/> tell them when.</remarks>
internal sealed class OneVoice
{
    private const double Again = 20, Glance = 1.5, Startled = 4;
    private sealed class Known { internal Urgency Worst; internal double Gone; internal bool Said; }
    private readonly List<Line> _waiting = []; private readonly Dictionary<string, Known> _known = []; private string _last = ""; private double _since = 99;

    internal Line? Showing { get; private set; }
    internal int Waiting => _waiting.Count;
    /// <summary>Somebody may begin to talk: not in the first moments of an alarm.</summary>
    internal bool MaySpeak => Showing is not { Urgency: Urgency.Alarm } alarm || alarm.Age > Startled;
    /// <summary>A lesson may be given, if nobody talks and nothing is wrong. Not about what is being said already.</summary>
    internal bool MayTeach(string topic) => Showing?.Urgency != Urgency.Alarm && Showing?.Topic != topic;
    internal void Clear() { Showing = null; _waiting.Clear(); _known.Clear(); _last = ""; }

    internal void Say(Line line)
    {
        if (Showing is { } on && on.Topic == line.Topic && double.IsPositiveInfinity(on.Ending)) { line.Age = Math.Min(on.Age, .3); Showing = line; return; }
        if (line.Text == _last && _since < 3) return;
        int same = _waiting.FindIndex(w => w.Topic == line.Topic); if (same >= 0) { line.Waited = _waiting[same].Waited; _waiting[same] = line; return; }
        if (line.Urgency == Urgency.Echo)
        {
            if (_waiting.Any(w => w.Urgency < Urgency.Echo) || Showing is { Urgency: < Urgency.Echo }) return;
            _waiting.Clear(); if (Showing is not null) { Show(line); return; }
        }
        _waiting.Add(line);
    }
    /// <summary>What was waiting to be said about this no longer matters.</summary>
    internal void Forget(string topic) { _waiting.RemoveAll(w => w.Topic == topic); if (Showing?.Topic == topic) End(); }

    /// <param name="standing">Conditions that hold just now, most urgent first.</param>
    /// <param name="still">Nothing new begins, because the pilot is aiming at something or cannot see the line. Only an alarm does.</param>
    internal void Update(double seconds, IReadOnlyList<Line> standing, bool still = false)
    {
        foreach (var (topic, known) in _known.ToArray()) if (standing.Any(s => s.Topic == topic)) known.Gone = 0; else if ((known.Gone += seconds) > Again) _known.Remove(topic);
        // A condition that has got worse is news again.
        foreach (var s in standing) if (!_known.TryGetValue(s.Topic, out var known)) _known[s.Topic] = new() { Worst = s.Urgency }; else if (s.Urgency < known.Worst) (known.Worst, known.Said) = (s.Urgency, false);
        if (Showing is { } now && _known.ContainsKey(now.Topic) && standing.FirstOrDefault(s => s.Topic == now.Topic) is { } fresh)
        { fresh.Age = now.Age; fresh.Owed = now.Owed; fresh.Ending = now.Ending; Showing = fresh; }

        if (standing.FirstOrDefault(s => s.Urgency == Urgency.Alarm) is { } alarm && Showing?.Topic != alarm.Topic && (Showing is not { Urgency: Urgency.Alarm } || Showing.Age > Glance))
        {
            // What was cut short is said again afterwards.
            if (Showing is { Urgency: < Urgency.Echo } cut && !_known.ContainsKey(cut.Topic) && cut.Age < cut.Reading) { cut.Age = 0; _waiting.Insert(0, cut); }
            Show(alarm);
        }
        if (still && Showing?.Urgency != Urgency.Alarm) return;
        _since += seconds; foreach (var w in _waiting) w.Waited += seconds; _waiting.RemoveAll(w => w.Waited > w.Patience);
        if (Showing is { } line)
        {
            line.Age += seconds; bool lasting = _known.ContainsKey(line.Topic), over = lasting && !standing.Any(s => s.Topic == line.Topic), others = Next(standing) is { } next && next.Urgency < Urgency.Echo;
            double due = over ? Math.Min(line.Owed, .8) : lasting && (line.Urgency == Urgency.Alarm || line.Stays) ? others && line.Urgency != Urgency.Alarm ? line.Owed : double.PositiveInfinity : others ? line.Owed : line.Seconds;
            if (line.Age >= due) End(); if (line.Age < line.Ending) return; Showing = null;
        }
        if (Next(standing) is { } first) { _waiting.Remove(first); Show(first); }
        else if (standing.FirstOrDefault(s => s.Stays) is { } again) { Show(again); again.Owed = 0; }
    }

    private void End() { if (Showing is { } line) line.Ending = Math.Min(line.Ending, line.Age + Line.Fade); }
    private void Show(Line line)
    {
        Showing = line; line.Age = 0; line.Owed = line.Reading; line.Ending = double.PositiveInfinity; (_last, _since) = (line.Text, 0);
        if (_known.TryGetValue(line.Topic, out var known)) known.Said = true;
    }
    private Line? Next(IReadOnlyList<Line> standing) =>
        _waiting.Concat(standing.Where(s => _known.TryGetValue(s.Topic, out var k) && !k.Said && s.Topic != Showing?.Topic)).OrderBy(l => l.Urgency).FirstOrDefault();
}
