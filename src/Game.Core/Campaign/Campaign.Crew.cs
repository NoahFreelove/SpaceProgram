using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.Campaigns;

public sealed partial class Campaign
{
    /// <summary>Everybody who still works here, by name.</summary>
    public IReadOnlyList<CrewMember> Roster => State.Crew.Values.Where(c => c.Status != CrewStatus.Lost).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
    /// <summary>The wall, in the order the names went up.</summary>
    public IReadOnlyList<CrewMember> Memorial => State.Crew.Values.Where(c => c.Status == CrewStatus.Lost).OrderBy(c => c.LostAt).ToArray();

    /// <summary>What a trade is good for, in one line.</summary>
    public static string PerkOf(CrewRole role, int level) => role switch
    {
        CrewRole.Pilot => $"Brings craft down closer to the trucks: recovery +{Units.Count(1.5 * (level + 1))}%",
        CrewRole.Engineer => $"Knows what can be left off: craft cost -{Units.Count(1.5 * (level + 1))}%",
        _ => $"Asks better questions: science from this flight +{5 * (level + 1)}%",
    };

    /// <summary>People who would take the job: named candidates, then as many strangers as it takes to always have three.</summary>
    public IReadOnlyList<CrewDefinition> Candidates
    {
        get
        {
            var named = Content.Crew.Values.Where(c => !c.OnStaff && !State.Crew.ContainsKey(c.Id) && (c.When?.Holds(State, TriggerContext.About("")) ?? true)).Take(4).ToList();
            for (int n = 0; named.Count < 3; n++) if (Stranger(n) is var s && !State.Crew.ContainsKey(s.Id)) named.Add(s);
            return named;
        }
    }

    private CrewDefinition Stranger(int number)
    {
        var random = new CampaignState { Random = State.Seed ^ (0xC4E7UL + (ulong)number * 7919) };
        string Pick(string text) => Content.Texts.TryGetValue(text, out var t) && t.Passages.Length > 0 ? t.Passages[random.Draw(t.Passages.Length)].Text : "";
        string first = Pick("recruit-first-names"), last = Pick("recruit-last-names");
        return new($"recruit-{number + 1}", $"{(first == "" ? "Recruit" : first)} {(last == "" ? $"{number + 1}" : last)}", (CrewRole)random.Draw(3), Pick("recruit-bios"), 6000);
    }

    public void Hire(string id)
    {
        var person = Candidates.FirstOrDefault(c => c.Id == id) ?? throw new InvalidOperationException($"\"{id}\" has not applied.");
        if (State.Funds < person.HireCost) throw new InvalidOperationException("Not enough funds.");
        Take(person.HireCost); Join(person);
        Trigger("crewHired", TriggerContext.About(person.Id)); Settle();
    }

    private void Join(CrewDefinition person)
    {
        State.Crew[person.Id] = new() { Id = person.Id, Name = person.Name, Role = person.Role, Bio = person.Bio, Essential = person.Essential, Character = person.Character, Experience = CrewMember.ExperienceFor(person.Level) };
        Notice(new(NoticeKind.Crew, person.Name, 0, person.Id)); Changed();
    }

    private CrewReport SettleCrew(CrewMember c, Game.Core.Campaigns.FlightRecord record, FlightOutcome outcome, string home)
    {
        double before = c.Experience; int level = c.Level;
        void Earn(string deed, double xp) => c.Experience += c.Bodies.Add(deed) ? xp : xp / 4;
        if (outcome == FlightOutcome.Destroyed)
        {
            bool lived = c.Essential || record.DestroyedAt is { } speed && speed <= Content.Rules.CrewSurvivalSpeed;
            c.Vessel = null;
            if (lived)
            {
                c.Status = CrewStatus.Injured; c.ReadyAt = State.TimeSeconds + Content.Rules.InjuryDays * Units.DaySeconds;
                Trigger("crewInjured", TriggerContext.About(c.Id, record.DestroyedAt ?? 0));
            }
            else
            {
                c.Status = CrewStatus.Lost; c.LostAt = State.TimeSeconds; c.Epitaph = EpitaphFor(c, record.Vessel);
                State.Count("crewLost"); Notice(new(NoticeKind.Crew, c.Name, -1, c.Id)); Trigger("crewLost", TriggerContext.About(c.Id));
            }
            return new(c.Id, c.Name, c.Status, 0, false);
        }
        c.Status = outcome is FlightOutcome.LeftInOrbit or FlightOutcome.LeftOnSurface ? CrewStatus.Away : CrewStatus.Ready;
        if (c.Status == CrewStatus.Ready) c.Vessel = null;
        // Experience is for coming back, so a parked crew earns it when they do.
        if (c.Status == CrewStatus.Ready && record.HasFlown)
        {
            c.Experience += 1; c.SecondsFlown += State.TimeSeconds - record.LaunchedAt;
            if (record.Given.Contains("space")) Earn("space", 4);
            foreach (string deed in record.Given.Where(g => g.StartsWith("orbit:", StringComparison.Ordinal))) Earn(deed, 8);
            foreach (string body in record.Bodies.Where(b => b != home)) Earn("reach:" + body, 12);
            foreach (string body in record.Landings.Where(b => b != home)) Earn("land:" + body, 25);
            if (c.Level > level) Trigger("crewPromoted", TriggerContext.About(c.Id, c.Level));
        }
        return new(c.Id, c.Name, c.Status, c.Experience - before, c.Level > level);
    }

    private string EpitaphFor(CrewMember c, string vessel)
    {
        if (Content.Crew.GetValueOrDefault(c.Id)?.Epitaph is { } written) return written;
        if (!Content.Texts.TryGetValue("epitaphs", out var text) || text.Passages.Length == 0) return "";
        return ContractTemplates.Replace(text.Passages[State.Draw(text.Passages.Length)].Text, key => key switch
        { "name" => c.Name, "first" => c.Name.Split(' ')[0], "vessel" => vessel, "flights" => c.Flights.ToString(), "role" => c.Role.ToString().ToLowerInvariant(), _ => "" });
    }
}
