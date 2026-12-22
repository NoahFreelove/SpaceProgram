using Engine.Core;
namespace Game.Core.Flight;

/// <summary>Horizon-aligned frame shared by launch attitude and the chase camera: +Y up, +X east, +Z south.</summary>
public static class FlightCameraFrame
{
    public static QuatD Upright(in Vec3d up, in Vec3d spinAxis) => FlightSession.UprightAttitude(up, spinAxis);
}
