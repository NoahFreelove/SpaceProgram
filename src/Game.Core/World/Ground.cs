using System;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.World;

/// <summary>Shape of the surface around a point. Directions are body-fixed; water counts as level.</summary>
public static class Ground
{
    /// <summary>Unit normal of the plane fitted across <paramref name="footprintMeters"/>, body-fixed axes.</summary>
    public static Vec3d NormalAt(CelestialBody body, in Vec3d bodyFixedDirection, double footprintMeters = 8)
    {
        ArgumentNullException.ThrowIfNull(body);
        Vec3d up = bodyFixedDirection.Normalized(), east = Vec3d.Cross(Math.Abs(up.Y) < .999 ? Vec3d.UnitY : Vec3d.UnitX, up).Normalized(), north = Vec3d.Cross(up, east);
        double reach = footprintMeters / (2 * body.Radius);
        Vec3d At(in Vec3d offset) { Vec3d d = (up + offset * reach).Normalized(); return d * body.SurfaceRadiusAt(d); }
        Vec3d normal = Vec3d.Cross(At(east) - At(-east), At(north) - At(-north)).Normalized();
        return Vec3d.Dot(normal, up) < 0 ? -normal : normal;
    }

    /// <summary>Steepness in degrees. Landing legs cope with about 12; much beyond 20 a craft slides or topples.</summary>
    public static double SlopeDegrees(CelestialBody body, in Vec3d bodyFixedDirection, double footprintMeters = 8) =>
        Math.Acos(Math.Clamp(Vec3d.Dot(NormalAt(body, bodyFixedDirection, footprintMeters), bodyFixedDirection.Normalized()), -1, 1)) * 180 / Math.PI;
}
