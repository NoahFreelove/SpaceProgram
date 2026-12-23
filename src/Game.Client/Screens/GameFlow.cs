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

    /// <summary>A flight of the sandbox with a ready-made craft: which world, which way, and off.</summary>
    internal static void Sandbox(GameServices services, Hangar.CraftEntry? craft = null)
    {
        var library = Screens.Hangar.CraftLibrary.For(services); craft ??= library.Stock().FirstOrDefault(c => c.Design!.Id == Ready) ?? library.Stock()[0]; var design = craft.Design!;
        void Again() => Sandbox(services, craft);
        void Shelf(Start.StartScreen screen) => screen.Overlays.Push(new Hangar.CraftBrowser(library, screen.Pictures, services.Parts, new(), d => SavedMods.Since(d.Mods?.Where(m => m is not null), services.Content, services.Mods), chosen =>
        {
            try { screen.Take(services.Parts.Build(chosen.Design!), chosen.Name); craft = chosen; }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { screen.Complain(ex.Message); }
        }, toFly: true));
        services.App.Show(new Start.StartScreen(services, new(services.Parts.Build(design), design.Name, () => QuitToMenu(services), "Back to the title", (session, note) => Fly(services, session, note, null, Again, "Start elsewhere"), Shelf)));
    }
    /// <summary>What flies when nobody has said anything: it gets down to most worlds and up again.</summary>
    private const string Ready = "lunar-ferry";
    /// <param name="after">Where one goes when the flight is over, and what that is called.</param>
    internal static void Fly(GameServices services, FlightSession session, string? note, Action? hangar, Action after, string afterLabel)
    {
        var screen = new FlightScreen(services, session) { ReturnToHangar = hangar, ReturnToCentre = _ => after(), ReturnLabel = afterLabel }; if (note is not null) screen.Hud.Notify(note, seconds: 9); services.App.Show(screen);
    }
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
