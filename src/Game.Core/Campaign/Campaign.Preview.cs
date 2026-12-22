using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Core.Campaigns;

public sealed partial class Campaign
{
    /// <summary>The universe as this career has left it, at the present time, with one craft on the pad.</summary>
    /// <remarks>It is for looking at: a copy, so nothing that happens in it reaches the career, and event sets
    /// that wait for the next launch go on waiting. Our other craft are not in it: nobody can see them from the ground,
    /// and an encounter between worlds that takes a second to work out without any takes minutes with one.</remarks>
    public FlightSession Preview(CraftLoadout craft, string name = "On display", string? site = null)
    {
        var pad = Launcher(new(Content.Database, Content.World, craft, name, site ?? Content.Rules.HomeSite));
        return Universe.Launch(pad, State.World is { } world ? Universe.Keep(world, []) : null, State.TimeSeconds - State.WorldAt, [], out _);
    }
}
