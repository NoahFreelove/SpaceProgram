using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;

namespace Game.Client.Screens.Centre;

/// <summary>Something worth doing next.</summary>
/// <param name="Text">What it is, in a few words.</param>
/// <param name="Detail">Why, or how.</param>
/// <param name="Place">Where to go for it; null when it is a matter of waiting.</param>
/// <param name="Speaker">Whose business it is; a character id.</param>
/// <param name="Mission">Mission to open there.</param>
internal sealed record Goal(string Text, string Detail, Place? Place, string Speaker, string? Mission = null, string Action = "Go");

/// <summary>Reads the state of a career the way a good assistant would: what matters first, then what else is lying about.</summary>
internal static class Goals
{
    internal static IReadOnlyList<Goal> Of(Campaign campaign)
    {
        var state = campaign.State; var goals = new List<Goal>();
        string Name(string id) => campaign.Content.Characters.GetValueOrDefault(id)?.Name.Split(' ')[^1] ?? "Somebody";
        var active = campaign.ActiveMissions; var offers = campaign.AvailableMissions;

        foreach (var m in active.Where(m => m.Choices.Count > 0))
            goals.Add(new(m.Title, "This one is decided at a desk, and it is waiting for you.", Place.Missions, m.Giver, m.Id, "Decide"));
        foreach (var m in offers.Where(m => m.Kind == MissionKind.Story))
            goals.Add(new(m.Title, $"{Name(m.Giver)} has something for you. {m.Summary}", Place.Missions, m.Giver, m.Id, "Read the briefing"));
        if (campaign.CanRequestRelief)
            goals.Add(new("The account is nearly empty", "Pemberton-Ash can find a little more, if somebody asks him in person.", Place.Office,
                "pemberton-ash", null, "Ask"));
        foreach (var m in active.Where(m => m.Choices.Count == 0 && m.Kind != MissionKind.Contract)) goals.Add(ForFlight(campaign, m));
        foreach (var m in active.Where(m => m.Choices.Count == 0 && m.Kind == MissionKind.Contract)) goals.Add(ForFlight(campaign, m));

        int work = offers.Count(m => m.Kind != MissionKind.Story);
        if (work > 0)
            goals.Add(new(work == 1 ? "There is paid work on the board" : $"{work} pieces of paid work on the board",
                string.Join(", ", offers.Where(m => m.Kind != MissionKind.Story).Take(3).Select(m => m.Title)), Place.Missions, "okafor",
                offers.First(m => m.Kind != MissionKind.Story).Id, "Look"));
        if (campaign.NextDrawing() is { } next)
        {
            string what = $"A step to the {next.Craft}, which is what {next.Mission.Title} needs."; double shortBy = next.Tech.Cost - campaign.State.Science;
            goals.Add(new(shortBy <= 0 ? $"Enough science for {next.Tech.Name}" : $"{Units.Count(Math.Ceiling(shortBy))} more science for {next.Tech.Name}", what,
                Place.Research, "varga", null, "Look"));
        }
        else if (campaign.Content.Tech.Values.Where(t => campaign.StatusOf(t) == TechStatus.Affordable).OrderByDescending(t => t.Cost)
            .FirstOrDefault() is { } tech)
            goals.Add(new($"Enough science for {tech.Name}", tech.Description, Place.Research, "varga", null, "Look"));
        if (goals.Count == 0)
            goals.Add(new("Nothing on the board today",
                "New work comes in every few days. Let some time pass, or fly something for the joy of it.", null, "okafor", null, "Wait"));
        return goals;
    }

    private static Goal ForFlight(Campaign campaign, Mission mission)
    {
        var list = campaign.Checklist(mission.Id);
        var next = list.FirstOrDefault(o => !o.Bonus && o.State is not ObjectiveState.Done) ?? list.FirstOrDefault();
        int crew = mission.Estimate.Crew;
        if (mission.ComesByItself)
        {
            // What happens on the way to somebody else's date does not wait for that date.
            string what = next?.Text ?? mission.Summary;
            if (!mission.IsDated && campaign.Agenda.FirstOrDefault(e => e.Kind == AgendaKind.Story) is { } day)
            {
                double days = Math.Ceiling((day.AtSeconds - campaign.State.TimeSeconds) / Units.DaySeconds); what = $"{day.Text} in {Units.Count(days)} {(days == 1 ? "day" : "days")}";
            }
            return new(mission.Title, $"{what.TrimEnd('.')}. Go up and watch, or wait for it here.", Place.Hangar, mission.Giver, mission.Id, "To the hangar");
        }
        if (crew > campaign.Roster.Count(c => c.Status == CrewStatus.Ready))
            return new(mission.Title, crew == 1 ? "Somebody has to be in it, and nobody is free."
                : $"It needs {crew} people, and there are not enough free.", Place.Crew, "rendell", mission.Id, "See who there is");
        string out_ = campaign.State.Vessels.Count > 0 && mission.AcrossFlights ? " Craft already up there may count." : "";
        return new(mission.Title, (next?.Text ?? mission.Summary) + "." + out_, Place.Hangar, mission.Giver, mission.Id, "To the hangar");
    }
}
