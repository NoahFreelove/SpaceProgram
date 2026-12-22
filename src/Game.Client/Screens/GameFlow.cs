using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Game.Core.Flight;

namespace Game.Client.Screens;

/// <summary>Every way into and out of play. Menus call these and know nothing about what they start.</summary>
internal static class GameFlow
{
    internal static SaveStore Saves { get; } = new(UserPaths.Saves);

    internal static void Sandbox(GameServices services, LaunchKind launch) => services.App.Show(new FlightScreen(services, FlightScreen.StockFlight(services, launch)));
    /// <summary>Opens the vehicle assembly building; without a request, to build and fly freely.</summary>
    internal static Hangar.HangarScreen Hangar(GameServices services, Hangar.HangarRequest? request = null)
    {
        var screen = new Hangar.HangarScreen(services, request); services.App.Show(screen); return screen;
    }
    /// <summary>Opens a save. Returns a readable reason when it cannot be opened.</summary>
    internal static string? Load(GameServices services, SaveStore store, SaveEntry entry)
    {
        if (TryRead(services, store, entry, out var session) is { } problem) return problem;
        services.App.Show(new FlightScreen(services, session!)); return null;
    }
    internal static string? TryRead(GameServices services, SaveStore store, SaveEntry entry, out FlightSession? session)
    {
        session = null; if (entry.Problem is not null) return entry.Problem;
        try { session = store.Read(services.Content, entry); return null; }
        catch (InvalidDataException ex) { return ex.Message; }
    }
    /// <summary>The last flights that can be opened, to go on from when one has failed.</summary>
    internal static IEnumerable<WayOn> WaysOn(this SaveStore store, GameServices services) => store.List().Where(e => e.Problem is null).Take(2)
        .Select(e => new WayOn($"Open \"{e.Title}\"", $"{SaveStore.When(e.Written, DateTime.Now)} · {e.Situation}", () => Load(services, store, e), $"{e.Path}/{e.Written.Ticks}"));
    internal static void QuitToMenu(GameServices services) => services.App.Show(new MainMenuScreen(services));
}
