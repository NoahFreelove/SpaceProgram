using System;
using System.Collections.Generic;

namespace Game.Core.Content;

/// <summary>What the folders of a pack are called when a player reads about them.</summary>
public static class ContentKinds
{
    private static readonly Dictionary<string, (string One, string Many)> Words = new(StringComparer.Ordinal)
    {
        ["parts"] = ("part", "parts"), ["crafts"] = ("craft", "ready-made craft"), ["missions"] = ("mission", "missions"), ["campaign"] = ("career rules", "career rules"),
        ["tech"] = ("research", "research"), ["science"] = ("experiment", "experiments"), ["strategies"] = ("policy", "policies"), ["facilities"] = ("facility", "facilities"),
        ["characters"] = ("person", "people"), ["crew"] = ("crew member", "crew members"), ["dialogue"] = ("conversation", "conversations"), ["texts"] = ("text", "texts"),
        ["events"] = ("event", "events"), ["systems"] = ("solar system", "solar systems"), ["galaxies"] = ("galaxy", "galaxies"), ["bodies"] = ("world", "facts about worlds"), ["planets"] = ("look of a world", "the look of worlds"),
        ["ground"] = ("ground", "ground"), ["places"] = ("place", "places"), ["strays"] = ("strays", "strays"), ["hints"] = ("hint", "hints"), ["sounds"] = ("sound", "sounds"),
        ["music"] = ("music", "music"), ["credits"] = ("credits", "credits"), ["scripts"] = ("script", "scripts"),
    };
    public static string One(string category) => Words.TryGetValue(category, out var word) ? word.One : category;
    public static string Many(string category) => Words.TryGetValue(category, out var word) ? word.Many : category;
}
