using System;
using System.Collections.Generic;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>How somebody wants the hangar opened. Everything is optional: the sandbox passes nothing at all.</summary>
internal sealed record HangarRequest
{
    /// <summary>Shown at the top left, for example the contract being built for.</summary>
    internal string Title { get; init; } = "Hangar";
    /// <summary>What stands on the floor to begin with. Null brings back whatever was last worked on in <see cref="Workspace"/>.</summary>
    internal CraftDesign? Design { get; init; }
    /// <summary>Name under which unfinished work is kept between visits. A campaign should use one of its own.</summary>
    internal string Workspace { get; init; } = "in-progress";
    /// <summary>Whether a part may be used and, if not, why, in words for the player. Null allows everything.</summary>
    internal Func<PartDefinition, (bool Available, string? Why)>? Availability { get; init; }
    /// <summary>Money to spend. Null hides prices from the top bar and never stops a launch.</summary>
    internal double? Funds { get; init; }
    /// <summary>What it costs to fly a craft, where that is not simply the price of its parts.</summary>
    internal Func<CraftStats, double>? Price { get; init; }
    /// <summary>Takes a finished craft away to fly. It is responsible for showing the next screen. Null flies it in the sandbox.</summary>
    internal Action<CraftDesign, CraftLoadout>? Launch { get; init; }
    /// <summary>Where the way out leads. Null goes to the title screen.</summary>
    internal Action? Leave { get; init; }
    /// <summary>Name of that place, for the menu.</summary>
    internal string LeaveLabel { get; init; } = "Quit to title";

    /// <summary>Ways to carry on when the hangar fails. Null offers the sandbox's own.</summary>
    internal Func<IEnumerable<WayOn>>? WaysOn { get; init; }

    internal double CostOf(CraftStats? craft) => craft is null ? 0 : Price?.Invoke(craft) ?? craft.Cost;
    internal (bool Available, string? Why) Allows(PartDefinition part) => Availability?.Invoke(part) ?? (true, null);
}
