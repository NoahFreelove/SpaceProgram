using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Game.Core.Campaigns;

/// <summary>One line to show or voice.</summary>
/// <param name="DelaySeconds">Real seconds after the lines before it in the same batch.</param>
/// <param name="Priority">3 is story; 0 can be missed without loss.</param>
/// <param name="Radio">True when spoken during a flight.</param>
public sealed record DialogueLine(string DialogueId, string Speaker, string SpeakerName, string Color, string Text, double DelaySeconds, int Priority, bool Radio)
{
    /// <summary>Said by a script. It comes after whatever the game's own people have to say.</summary>
    public bool IsFromScript => DialogueId.Length == 0;
}

/// <summary>Assembled prose, one entry per paragraph.</summary>
public sealed record StoryText(string Title, IReadOnlyList<(string? Speaker, string Text)> Paragraphs)
{
    /// <summary>What each paragraph is about: the group its passage was chosen from, <c>closing</c> for the last words, or null.</summary>
    public IReadOnlyList<string?> Groups { get; init; } = [];
}

public sealed partial class Campaign
{
    private readonly List<DialogueLine> _lines = [];

    /// <summary>Lines spoken since the last call, in order.</summary>
    public IReadOnlyList<DialogueLine> TakeLines()
    { if (_lines.Count == 0) return []; var taken = _lines.ToArray(); _lines.Clear(); return taken; }

    /// <summary>Seconds a person needs to take a line in.</summary>
    public static double ReadingSeconds(string text) => 1.2 + text.Length * .05;

    private void Trigger(string name, in TriggerContext context)
    {
        if (!Content.DialogueByTrigger.TryGetValue(name, out var entries)) return;
        DialogueDefinition? best = null; int fewest = int.MaxValue, ties = 0; bool radio = State.Flight is not null;
        foreach (var d in entries)
        {
            if (best is not null && d.Priority < best.Priority) break;
            // Nobody at home sees or hears what goes on in another system.
            if (d.When?.Place != State.Flight?.Place) continue;
            var memory = State.Dialogue.GetValueOrDefault(d.Id);
            if (d.Once && memory is not null) continue;
            if (radio && memory is not null && State.PlayedSeconds - memory.LastPlayed < d.Cooldown) continue;
            // Chatter never talks over anybody; remarks wait for a gap or are lost.
            if (radio && d.Priority < 2 && State.PlayedSeconds < State.BusyUntil + (d.Priority == 0 ? 12 : 0)) continue;
            if (d.When is { } when && !when.Holds(State, context)) continue;
            int count = memory?.Count ?? 0;
            if (count < fewest) { best = d; fewest = count; ties = 1; }
            else if (count == fewest && State.Draw(++ties) == 0) best = d;
        }
        if (best is null || best.Chance < 1 && State.Roll() >= best.Chance) return;
        Speak(best);
    }

    private void Speak(DialogueDefinition d)
    {
        int count = State.Dialogue.GetValueOrDefault(d.Id)?.Count ?? 0; bool radio = State.Flight is not null;
        IEnumerable<SpokenLine> spoken = d.Exchange ?? [new(d.Speaker!, d.Say![count % d.Say!.Length])];
        double delay = radio ? Math.Max(0, State.BusyUntil - State.PlayedSeconds) : 0;
        foreach (var line in spoken)
        {
            var who = Content.Characters.GetValueOrDefault(line.Speaker); string text = Insert(line.Text);
            _lines.Add(new(d.Id, line.Speaker, who?.Name ?? line.Speaker, who?.Color ?? "#C8D0D8", text, delay, d.Priority, radio));
            delay = ReadingSeconds(text); if (radio) State.BusyUntil = Math.Max(State.BusyUntil, State.PlayedSeconds) + delay;
        }
        State.Dialogue[d.Id] = new(count + 1, State.PlayedSeconds); State.LastSpoke = State.PlayedSeconds;
    }

    /// <summary>Fills <c>{statistic}</c>, <c>{flag.name}</c>, <c>{lost}</c>, <c>{vessel}</c>, <c>{days}</c>, <c>{until.date}</c> and, when one has just been
    /// found or passed, <c>{stray}</c>, <c>{strayAbout}</c>, <c>{straySize}</c> and <c>{strayCost}</c>.</summary>
    private string Insert(string text) => text.Contains('{') ? ContractTemplates.Replace(text, key => key switch
    {
        "lost" => string.Join(", ", Memorial.Select(c => c.Name)), "vessel" => State.Flight?.Vessel ?? State.Log.LastOrDefault()?.Vessel ?? "the craft",
        "days" => Units.Count(Math.Floor(State.TimeSeconds / Units.DaySeconds)), "years" => Units.Count(Math.Max(1, Math.Round(State.TimeSeconds / HomeYear))),
        "stray" => _strayName, "strayAbout" => _strayAbout, "straySize" => _straySize, "strayCost" => Units.Speed(Math.Ceiling(_strayCost)),
        "maxAltitude" => Units.Distance(State.Statistics.GetValueOrDefault(key)), "flightSeconds" => Units.Duration(State.Statistics.GetValueOrDefault(key)),
        _ when key.StartsWith("flag.", StringComparison.Ordinal) => State.Flag(key[5..]),
        _ when key.StartsWith(Condition.Until, StringComparison.Ordinal) => State.DaysUntil(key[Condition.Until.Length..]) is var left && double.IsFinite(left) ? Units.Count(Math.Max(0, Math.Floor(left))) : "?",
        _ => Units.Count(Math.Floor(State.Statistics.GetValueOrDefault(key))),
    }) : text;

    private double HomeYear => _homeYear ??= Content.World.Build()[Content.Home.Body].Orbit is { IsHyperbolic: false } orbit ? orbit.Period : 426 * Units.DaySeconds;
    private double? _homeYear;

    /// <summary>Assembles a text such as <c>epilogue</c> from the passages that apply to this career.</summary>
    public StoryText Compose(string textId)
    {
        var text = Content.Texts.GetValueOrDefault(textId) ?? throw new InvalidDataException($"No text called \"{textId}\".");
        var used = new HashSet<string>(StringComparer.Ordinal); var result = new List<(string?, string)>(); var groups = new List<string?>();
        foreach (var p in text.All)
            if ((p.Group is null || !used.Contains(p.Group)) && (p.When?.Holds(State, TriggerContext.About("")) ?? true))
            {
                if (p.Group is not null) used.Add(p.Group); result.Add((p.Speaker, Insert(p.Text)));
                groups.Add(p.Group ?? (text.Closing?.Contains(p) == true ? "closing" : null));
            }
        return new(text.Title, result) { Groups = groups };
    }
}
