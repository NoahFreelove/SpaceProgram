using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Flight;
using Game.Client.Screens.Hangar;
using Game.Core.Campaigns;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Centre;

/// <summary>Ways into a career and between its two screens, the centre and a flight.</summary>
internal static class CareerFlow
{
    internal static CareerStore Store { get; } = new(UserPaths.Careers);

    internal static void Begin(GameServices services, CareerStore store, string title, string seed)
    {
        var career = Career.Begin(services.Content, store, title, SeedOf(seed));
        // The folder may have belonged to a career that is gone; its half-built rocket goes with it.
        CraftLibrary.For(services).DropDraft(WorkspaceOf(career.Folder));
        services.App.Show(new SpaceCentreScreen(services, career));
    }
    internal static void Delete(GameServices services, CareerStore store, CareerEntry entry)
    { store.Delete(entry); CraftLibrary.For(services).DropDraft(WorkspaceOf(entry.Folder)); }

    /// <summary>Where a career keeps the rocket it is building, apart from the sandbox's and every other career's.</summary>
    internal static string WorkspaceOf(string folder) => "career-" + folder;

    /// <summary>A number is used as it is; any other word makes one of its own. Without either, the day decides.</summary>
    internal static ulong SeedOf(string text)
    {
        text = text.Trim(); if (text.Length == 0) return (ulong)DateTime.UtcNow.Ticks; if (ulong.TryParse(text, out ulong number)) return number;
        ulong hash = 14695981039346656037; foreach (char c in text) hash = unchecked((hash ^ c) * 1099511628211); return hash;
    }

    /// <summary>Opens a career where it was left: at the centre, or in the cockpit. Returns why it could not be, or null.</summary>
    internal static string? Open(GameServices services, CareerStore store, string folder, string file = CareerStore.Current)
    {
        try { services.App.Show(ScreenFor(services, store.Read(services.Content, folder, file))); return null; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{folder}/{file}: {ex.Message}"); return ex.Message;
        }
    }
    internal static IScreen ScreenFor(GameServices services, Career career) =>
        career.Flight is null ? new SpaceCentreScreen(services, career) : FlightScreenFor(services, career);

    internal static FlightScreen FlightScreenFor(GameServices services, Career career)
    {
        var screen = new FlightScreen(services, career.Flight ?? throw new InvalidOperationException("Nothing is flying."));
        _ = new CareerFlight(services, career, screen); return screen;
    }

    /// <summary>Opens the assembly hall with the career's parts and money.</summary>
    /// <param name="design">What to put on the floor; null carries on with what was left there.</param>
    internal static void Hangar(GameServices services, Career career, CraftDesign? design = null)
    {
        HangarScreen? hall = null;
        hall = GameFlow.Hangar(services, RequestFor(career) with
        {
            Design = design, Leave = () => Home(services, career), LeaveLabel = "Back to the space centre",
            Launch = (drawing, craft) => { hall!.Overlays.Clear(); hall.Overlays.Push(new LaunchOverlay(services, career, drawing, craft)); },
        });
    }

    /// <summary>The career's side of the hangar: what may be used, what it costs and where unfinished work is kept.</summary>
    internal static HangarRequest RequestFor(Career career) => new()
    {
        Title = career.Campaign.ActiveMissions.FirstOrDefault(m => m.Objectives.Count > 0)?.Title ?? career.Title,
        Workspace = WorkspaceOf(career.Folder), Funds = Math.Floor(career.State.Funds),
        Availability = part => Availability(career.Campaign, part), Price = craft => PriceOf(career.Campaign, craft),
    };
    private static (bool, string?) Availability(Campaign campaign, PartDefinition part)
    {
        if (campaign.IsPartAvailable(part.Id)) return (true, null);
        var from = campaign.Content.Parts.ProvidersOf(part.Id).Select(id => campaign.Content.Tech[id]).ToArray();
        if (from.Length == 0) return (false, "Nobody here knows how to make one.");
        string names = string.Join(" or ", from.Select(t => $"\"{t.Name}\"")); double least = from.Min(t => t.Cost);
        return (false, $"Comes with {names} in Research, for {Units.Count(least)} science.");
    }
    /// <summary>Parts, propellant and policy, before anybody is aboard to know what can be left off.</summary>
    /// <summary>What a mission is worth under the policies in force, which only change what contracts pay.</summary>
    internal static Reward PayOf(Campaign campaign, Mission mission, Reward reward) => mission.Kind != MissionKind.Contract ? reward
        : reward with { Funds =
        campaign.State.Strategies.Aggregate(reward.Funds, (f, id) => f * (campaign.Content.Strategies.GetValueOrDefault(id)?.Funds ?? 1)) };

    private static double PriceOf(Campaign campaign, CraftStats craft)
    {
        double fuel = craft.MassKg - craft.DryMassKg - craft.MonopropellantKg, policy = campaign.State.Strategies
            .Select(id => campaign.Content.Strategies.GetValueOrDefault(id)).Aggregate(1.0, (k, s) => k * (s?.CraftCost ?? 1));
        return Math.Round(Math.Round(craft.Cost + campaign.Content.Parts.FuelCost(fuel)) * policy);
    }

    internal static void Home(GameServices services, Career career, FlightReport? report = null) =>
        services.App.Show(new SpaceCentreScreen(services, career, report));
}
