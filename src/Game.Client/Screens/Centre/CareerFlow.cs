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
        var career = Career.Begin(services.Content, store, title, SeedOf(seed)); if (career.SaveProblem is { } problem) throw new IOException(problem);
        store.Take(career.Folder);
        // The folder may have belonged to a career that is gone; its half-built rocket goes with it.
        CraftLibrary.For(services).DropDraft(WorkspaceOf(career.Folder));
        services.App.Show(new SpaceCentreScreen(services, career));
    }
    /// <returns>Why it is still there, or null.</returns>
    internal static string? Delete(GameServices services, CareerStore store, CareerEntry entry)
    {
        if (store.Delete(entry) is { } problem) return problem; CraftLibrary.For(services).DropDraft(WorkspaceOf(entry.Folder)); return null;
    }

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
        if (!store.Take(folder)) return CareerStore.Busy;
        try
        {
            var career = store.Read(services.Content, folder, file);
            // Going back is a step as well, and one that can be taken back.
            if (file != CareerStore.Current) store.KeepForLong(folder);
            services.App.Show(ScreenFor(services, career)); return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{folder}/{file}: {ex.Message}"); return ex.Message;
        }
    }

    /// <summary>Saves of a career to go on from when the game has failed in it: the last ones, and the moment before the launch.</summary>
    internal static IEnumerable<WayOn> WaysOn(GameServices services, Career career)
    {
        var store = career.Store; string folder = career.Folder; var last = store.Find(folder); var older = store.Earlier(folder);
        WayOn To(CareerEntry e, string label) => new(label, $"{SaveStore.When(e.Written, DateTime.Now)} · {e.Situation}",
            () => Open(services, store, folder, e.File), e.Key);
        if (last is { Problem: null }) yield return To(last, "Go on from the last save");
        // Two saves of the same minute most likely fail alike.
        if (older.FirstOrDefault(e => e.File != CareerStore.Launch
            && (last is null || last.Written - e.Written > TimeSpan.FromMinutes(1))) is { } before) yield return To(before, "Go on from an earlier save");
        if (older.FirstOrDefault(e => e.File == CareerStore.Launch) is { } launch) yield return To(launch, "Back to the space centre, before the launch");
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
            WaysOn = () => WaysOn(services, career),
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
    private static double PriceOf(Campaign campaign, CraftStats craft)
    {
        double fuel = craft.MassKg - craft.DryMassKg - craft.MonopropellantKg;
        return Math.Round(Math.Round(craft.Cost + campaign.Content.Parts.FuelCost(fuel)) * campaign.CraftPriceFactor);
    }

    internal static void Home(GameServices services, Career career, FlightReport? report = null) =>
        services.App.Show(new SpaceCentreScreen(services, career, report));
}
