using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;

namespace Game.Core.World;

/// <summary>What the planetarium says about a body, from the <c>bodies</c> category. The id is the body's
/// name in lower case; numbers come from the simulation so the two cannot disagree.</summary>
/// <param name="StartNote">What somebody ought to know who picks this world for a sandbox flight.</param>
public sealed record BodyInfo(string Id, string Name, string Kind, string Description, string Atmosphere = "", string[]? Hazards = null, string Remark = "", string StartNote = "")
{
    /// <summary>What the pages, looks and grounds of a body are filed under: its name in lower case, with hyphens for spaces.</summary>
    public static string IdOf(string body) => body.ToLowerInvariant().Replace(' ', '-');

    public static BodyInfo? For(ContentDatabase content, CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(body);
        string id = IdOf(body.Name);
        return content.Find("bodies", id) is null ? null : content.Get<BodyInfo>("bodies", id);
    }

    /// <summary>Where on a body its sun always stands overhead, in body axes: for worlds that turn once in every trip round their sun, the same
    /// way round. Null for all others.</summary>
    public static Vec3d? Noon(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body); if (body.IsCentre || !body.Parent!.IsCentre || body.Orbit is not { Eccentricity: < .1 } orbit || body.Rotation is not { SiderealPeriodSeconds: > 0 } turn) return null;
        if (Math.Abs(turn.SiderealPeriodSeconds / orbit.Period - 1) > 1e-6) return null;
        // With an orbit that is not quite round or not quite upright, noon sways about this point.
        Vec3d mean = Vec3d.Zero; for (int i = 0; i < 16; i++) { double t = orbit.Period * i / 16; mean += turn.ToBodyFixed(-body.ParentRelativeState(t).Position, t).Normalized(); }
        return mean.Length < 8 ? null : mean.Normalized();
    }

    /// <summary>Gravity at the datum, m/s^2.</summary>
    public static double SurfaceGravity(CelestialBody body) => body.GravitationalParameter / (body.Radius * body.Radius);

    /// <summary>Air at the datum on the scale of <c>FlightTelemetry.PressureAtm</c>: 1 is Terra at sea level.</summary>
    public static double SurfacePressureAtm(CelestialBody body) => (body.Atmosphere?.SeaLevelDensity ?? 0) / 1.225;
}
