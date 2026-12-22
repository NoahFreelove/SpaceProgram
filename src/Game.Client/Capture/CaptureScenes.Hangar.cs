using System;
using System.Collections.Generic;
using System.Linq;
using Game.Client.Screens.Hangar;
using Game.Craft;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> HangarScenes()
    {
        yield return new("hangar-stock", s => new HangarScreen(s, s.Content.Get<CraftDesign>("crafts", "lunar-ferry")));
        yield return new("hangar-small", s => new HangarScreen(s, s.Content.Get<CraftDesign>("crafts", "firefly")));
    }
}
