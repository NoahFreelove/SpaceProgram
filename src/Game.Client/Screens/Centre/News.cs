using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;

namespace Game.Client.Screens.Centre;

/// <summary>One thing the observatory has written up.</summary>
internal sealed record NewsItem(string Id, string Kicker, string Text, bool Sky);

/// <summary>What the universe has been up to, as far as anybody here has seen. Event sets carry notes for their authors; those are never shown.</summary>
internal static class News
{
    internal static IReadOnlyList<NewsItem> Of(Career career)
    {
        var state = career.State; var content = career.Campaign.Content; var items = new List<NewsItem>();
        foreach (var called in Enumerable.Reverse(state.Events))
        {
            if (content.Database.Find("events", called.Id) is null) continue;
            var set = content.Database.Get<WorldEventSet>("events", called.Id);
            var seen = (set.Headlines ?? []).Where(h => state.Flags.GetValueOrDefault("seen." + h.Key) == "true").Reverse().ToArray();
            foreach (var (id, headline) in seen) items.Add(new(id, set.Name, headline.Text, true));
            if (seen.Length == 0)
                items.Add(new(called.Id, career.Calendar.Date(called.CalledAt),
                    "Something has turned up on the plates that was not there last month. Dr. Halloran is drawing a line through it with a ruler.",
                    true));
        }
        return items;
    }
}
