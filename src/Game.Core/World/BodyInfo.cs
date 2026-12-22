using System;
using System.Collections.Generic;
using Engine.Sim;
using Game.Core.Content;

namespace Game.Core.World;

/// <summary>What the planetarium says about a body, from the <c>bodies</c> category. The id is the body's
/// name in lower case; numbers come from the simulation so the two cannot disagree.</summary>
public sealed record BodyInfo(string Id, string Name, string Kind, string Description, string Atmosphere = "", string[]? Hazards = null, string Remark = "")
{
    public static BodyInfo? For(ContentDatabase content, CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(body);
        string id = body.Name.ToLowerInvariant();
        return content.Find("bodies", id) is null ? null : content.Get<BodyInfo>("bodies", id);
    }

    /// <summary>Gravity at the datum, m/s^2.</summary>
    public static double SurfaceGravity(CelestialBody body) => body.GravitationalParameter / (body.Radius * body.Radius);

    /// <summary>Air at the datum on the scale of <c>FlightTelemetry.PressureAtm</c>: 1 is Terra at sea level.</summary>
    public static double SurfacePressureAtm(CelestialBody body) => (body.Atmosphere?.SeaLevelDensity ?? 0) / 1.225;
}
