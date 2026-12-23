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
    /// <param name="ask">Where to ask what to do about mods that are missing. Without it the game goes on without them.</param>
    internal static string? Load(GameServices services, SaveStore store, SaveEntry entry, OverlayStack? ask = null) =>
        Load(services, store, entry, ask, session => services.App.Show(new FlightScreen(services, session)));
    internal static string? Load(GameServices services, SaveStore store, SaveEntry entry, OverlayStack? ask, Action<FlightSession> open)
    {
        string? problem = TryRead(services, store, entry, out var session, out string? why); var since = ask is null || entry.Problem is not null ? [] : SavedMods.Since(entry.Mods, services.Content, services.Mods);
        if (since.Count == 0) { if (problem is null) open(session!); return problem; }
        ask!.Push(new ModQuestionOverlay(services, "This flight", since, why ?? "Craft that are flying keep the parts they were built with.", session is null ? null : () => { open(session); return null; }, new(false, SaveStore.NameOf(entry), entry.Written))); return null;
    }
    internal static string? TryRead(GameServices services, SaveStore store, SaveEntry entry, out FlightSession? session) => TryRead(services, store, entry, out session, out _);
    /// <param name="why">The reason again, for whoever knows already which mods are missing.</param>
    private static string? TryRead(GameServices services, SaveStore store, SaveEntry entry, out FlightSession? session, out string? why)
    {
        session = null; why = null; if (entry.Problem is not null) return entry.Problem;
        try { session = store.Read(services.Content, entry); return null; }
        catch (InvalidDataException ex) { why = SavedMods.WhyNot(ex); return ex.Message; }
    }
    /// <summary>The last flights that can be opened, to go on from when one has failed.</summary>
    internal static IEnumerable<WayOn> WaysOn(this SaveStore store, GameServices services) => store.List().Where(e => e.Problem is null).Take(2)
        .Select(e => new WayOn($"Open \"{e.Title}\"", $"{SaveStore.When(e.Written, DateTime.Now)} · {e.Situation}", () => Load(services, store, e), $"{e.Path}/{e.Written.Ticks}"));
    internal static void QuitToMenu(GameServices services) => services.App.Show(new MainMenuScreen(services));
}
