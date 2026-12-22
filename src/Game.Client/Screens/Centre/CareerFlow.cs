using System;
using System.IO;
using System.Linq;
using Game.Client.Flight;
using Game.Core.Campaigns;

namespace Game.Client.Screens.Centre;

/// <summary>Ways into a career and between its two screens, the centre and a flight.</summary>
internal static class CareerFlow
{
    internal static CareerStore Store { get; } = new(UserPaths.Careers);

    internal static void Begin(GameServices services, CareerStore store, string title, string seed) =>
        services.App.Show(new SpaceCentreScreen(services, Career.Begin(services.Content, store, title, SeedOf(seed))));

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

    internal static void Home(GameServices services, Career career, FlightReport? report = null) =>
        services.App.Show(new SpaceCentreScreen(services, career, report));
}
