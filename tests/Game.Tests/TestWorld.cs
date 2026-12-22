using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Tests;

/// <summary>Shared shipped content and a known-good two-stage launcher.</summary>
internal static class TestWorld
{
    internal static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    internal static WorldDefinition World => Content.Get<WorldDefinition>("systems", "sol");
    internal static CraftLoadout Launcher() => new PartCatalog(Content).Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2);
    internal static FlightSession Flight(LaunchKind launch = LaunchKind.Pad) => new(Content, World, Launcher(), launch);
}
