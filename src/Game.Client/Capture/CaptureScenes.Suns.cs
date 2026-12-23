using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.Core.Flight;

namespace Game.Client.Capture;

/// <summary>Other suns, and the worlds round them.</summary>
internal static partial class CaptureScenes
{
    private static double[] Numbers(string name, string otherwise, int skip) => [.. (Environment.GetEnvironmentVariable(name) ?? otherwise).Split(',').Skip(skip).Select(w => double.Parse(w, CultureInfo.InvariantCulture))];

    [CaptureGroup]
    private static IEnumerable<CaptureScene> SunScenes()
    {
        // Anywhere: SPACE_GLOBE = body, latitude, longitude, height of the sun, distance in radii, yaw, pitch.
        yield return new("globe", s =>
        {
            string body = (Environment.GetEnvironmentVariable("SPACE_GLOBE") ?? "Elevenses").Split(',')[0]; var n = Numbers("SPACE_GLOBE", "Elevenses,10,60,38,1.6,0,89.9", 1);
            var screen = new SurveyScreen(s, body, n[0], n[1], 1, n[4], n[5], n[2]); screen.Camera.Distance = WorldWith(s, body).Build()[body].Radius * n[3]; return screen;
        });
    }
}
