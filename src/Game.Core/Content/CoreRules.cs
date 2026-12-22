using Game.Craft;

namespace Game.Core.Content;

/// <summary>What the categories read by the simulation and the campaign must satisfy.</summary>
public static class CoreRules
{
    public static ContentRules Create() => new ContentRules()
        .Add<PartDefinition>("parts", PartRules.Validate);
}
