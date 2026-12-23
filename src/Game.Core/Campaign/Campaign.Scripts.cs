using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Flight;
using Game.Core.Scripts;

namespace Game.Core.Campaigns;

// What scripts of mods get to see of a career, and the two things they can do to it: write notes under the name of their mod, and have somebody speak.
// Money and science only ever come from a mission of the mod's data that waits for such a note, where the player reads the reward before.
public sealed partial class Campaign : IScriptCareer
{
    /// <summary>Notes that one mod may have in a career. Those it has can still be changed.</summary>
    private const int MostNotes = 500;

    double IScriptCareer.Days => State.TimeSeconds / Units.DaySeconds;
    double IScriptCareer.Funds => State.Funds;
    double IScriptCareer.Science => State.Science;
    double IScriptCareer.Reputation => State.Reputation;
    ulong IScriptCareer.Seed => State.Seed;
    string? IScriptCareer.Flag(string name) => State.Flags.GetValueOrDefault(name);
    string? IScriptCareer.PilotOf(string craft) => State.Crew.Values.Where(m => m.Vessel == craft).OrderBy(m => m.Role != CrewRole.Pilot).ThenByDescending(m => m.Level).FirstOrDefault()?.Name;
    bool IScriptCareer.Note(string mod, string name, string value)
    {
        string own = mod + "."; if (!State.Flags.ContainsKey(own + name) && State.Flags.Keys.Count(k => k.StartsWith(own, StringComparison.Ordinal)) >= MostNotes) return false;
        if (State.Flags.GetValueOrDefault(own + name) != value) { State.Flags[own + name] = value; Changed(); } return true;
    }
    /// <summary>In its turn behind whoever is speaking, as with the lines of the data.</summary>
    void IScriptCareer.Say(string who, string text)
    {
        bool radio = State.Flight is not null; double delay = radio ? Math.Max(0, State.BusyUntil - State.PlayedSeconds) : 0; var known = Content.Characters.GetValueOrDefault(who) ?? Content.Characters.Values.FirstOrDefault(c => c.Name == who);
        _lines.Add(new("", known?.Id ?? who, known?.Name ?? who, known?.Color ?? "#C8D0D8", text, delay, 2, radio)); if (radio) State.BusyUntil = Math.Max(State.BusyUntil, State.PlayedSeconds) + ReadingSeconds(text); State.LastSpoke = State.PlayedSeconds;
    }

    private static readonly Dictionary<NoticeKind, string> Heard = new() { [NoticeKind.MissionAccepted] = "missionAccepted", [NoticeKind.MissionCompleted] = "missionCompleted", [NoticeKind.MissionFailed] = "missionFailed", [NoticeKind.ObjectiveMet] = "objectiveMet" };
    private void TellScripts(CampaignNotice n) { if (_session is { } session && Heard.TryGetValue(n.Kind, out string? name)) session.Computer.Hear(name, n.Subject, n.Text, n.Amount); }
}
