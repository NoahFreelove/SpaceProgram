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
        services.App.Show(new Start.StartScreen(services, new(services.Parts.Build(design), design.Name, () => QuitToMenu(services), "Back to the title", (session, note) => Fly(services, session, note, null, Again, "Start elsewhere"),
            screen => screen.Overlays.Push(new Hangar.CraftBrowser(library, screen.Pictures, services.Parts, new(), chosen => screen.Take(services.Parts.Build((craft = chosen).Design!), chosen.Name))))));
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
