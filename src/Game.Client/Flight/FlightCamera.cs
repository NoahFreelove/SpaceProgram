using System;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.Input;

namespace Game.Client.Flight;

/// <summary>Orbits a focus point in the local horizon frame. Yaw 0 looks north, so east is to the right.</summary>
internal sealed class FlightCamera
{
    private System.Numerics.Vector2 _last; private bool _dragging;
    internal double Yaw { get; set; }
    /// <summary>Elevation of the camera above the horizon through the focus, radians.</summary>
    internal double Pitch { get; set; } = .12;
    internal double Distance { get; set; } = 30;
    internal double MinDistance { get; set; } = 3;
    internal double MaxDistance { get; set; } = 1e13;
    internal double FieldOfView { get; set; } = Math.PI / 3;
    internal Vec3d Focus { get; set; }
    internal Vec3d Up { get; set; } = Vec3d.UnitY;
    /// <summary>Reference spin axis; defines north.</summary>
    internal Vec3d Axis { get; set; } = Vec3d.UnitY;
    internal QuatD Orientation => Game.Core.Flight.FlightCameraFrame.Upright(Up, Axis) * QuatD.FromYawPitchRoll(Yaw, -Pitch, 0);
    internal Vec3d Position => Focus + Orientation.Rotate(Vec3d.UnitZ) * Distance;
    /// <summary>Small extra turn (yaw, pitch, roll) that shakes the picture without moving the camera.</summary>
    internal Vec3d Shake { get; set; }
    internal CameraState State => new(Position, Orientation * QuatD.FromYawPitchRoll(Shake.X, Shake.Y, Shake.Z), FieldOfView, .05);

    internal void Scroll(float amount) => Distance = Math.Clamp(Distance * Math.Pow(1.2, -amount), MinDistance, MaxDistance);
    /// <summary>Radians to the right and up, as pushed on a stick.</summary>
    internal void Turn(double right, double up) { Yaw -= right; Pitch = Math.Clamp(Pitch - up, -1.55, 1.55); }
    internal void Update(IMouse mouse, bool allowed, GameSettings settings)
    {
        bool drag = mouse.IsButtonPressed(MouseButton.Right) && (allowed || _dragging); var p = mouse.Position;
        if (drag && _dragging)
        {
            Yaw -= (p.X - _last.X) * .005 * settings.CameraSensitivity;
            Pitch = Math.Clamp(Pitch + (p.Y - _last.Y) * .005 * settings.CameraSensitivity * (settings.InvertCameraY ? -1 : 1), -1.55, 1.55);
        }
        _dragging = drag; _last = p;
    }
}
