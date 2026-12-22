using System;
using System.Numerics;
using Engine.Core;

namespace Game.Client.Screens.Hangar;

/// <summary>A line of sight in hall axes. The direction has unit length.</summary>
internal readonly record struct Ray(Vec3d Origin, Vec3d Direction)
{
    internal Vec3d At(double distance) => Origin + Direction * distance;
}

/// <summary>One frame's view as pure maths: hall metres to design units and back, matching what the renderer draws.</summary>
internal readonly record struct HangarLens(Vec3d Position, QuatD Orientation, double FieldOfView, Vector2 Screen)
{
    private double Focal => Screen.Y / 2 / Math.Tan(FieldOfView / 2);

    internal bool TryProject(in Vec3d point, out Vector2 at)
    {
        Vec3d local = Orientation.Conjugate().Rotate(point - Position); at = default; if (local.Z > -.05) return false;
        at = new((float)(Screen.X / 2 - local.X / local.Z * Focal), (float)(Screen.Y / 2 + local.Y / local.Z * Focal)); return true;
    }
    internal Ray Through(Vector2 at) => new(Position,
        Orientation.Rotate(new Vec3d((at.X - Screen.X / 2) / Focal, (Screen.Y / 2 - at.Y) / Focal, -1)).Normalized());
    /// <summary>Design units covered by a metre at some point's depth.</summary>
    internal double UnitsPerMetre(in Vec3d point) => Focal / Math.Max(.05, -Orientation.Conjugate().Rotate(point - Position).Z);
    internal Vec3d Forward => Orientation.Rotate(-Vec3d.UnitZ);
    internal Vec3d Right => Orientation.Rotate(Vec3d.UnitX);
    internal Vec3d Up => Orientation.Rotate(Vec3d.UnitY);
}

/// <summary>Circles the build stand. Dragging turns, the wheel zooms towards whatever the pointer is on, and the view
/// glides to where it is asked to be. Hall axes: origin on the floor under the craft, +Y up.</summary>
internal sealed class HangarCamera
{
    internal const double FieldOfView = 42 * Math.PI / 180, Nearest = 2.2, Farthest = 150, Clearance = .35;
    private double _yaw = StartYaw, _pitch = StartPitch, _distance = 14, _height = 3, _shift;

    internal const double StartYaw = .95, StartPitch = .07;
    /// <summary>Where the view is heading. Yaw 0 looks from +Z; pitch is how far the camera looks down.</summary>
    internal double Yaw { get; set; } = StartYaw;
    internal double Pitch { get; set; } = StartPitch;
    internal double Distance { get; set; } = 14;
    /// <summary>Height above the floor of the point the camera circles.</summary>
    internal double Height { get; set; } = 3;
    /// <summary>Free part of the window between the panels, design units; the craft is centred in it.</summary>
    internal (float Left, float Right, float Top, float Bottom) Margins { get; set; }

    internal HangarLens Lens(Vector2 screen)
    {
        var turn = QuatD.FromYawPitchRoll(_yaw, -_pitch, 0);
        Vec3d focus = Vec3d.UnitY * _height + turn.Rotate(Vec3d.UnitX) * _shift, eye = focus + turn.Rotate(Vec3d.UnitZ) * _distance;
        // Near the floor the camera slides along it instead of going through.
        if (eye.Y < Clearance) eye = eye with { Y = Clearance };
        return new(eye, turn, FieldOfView, screen);
    }

    internal void Turn(Vector2 drag, float sensitivity = 1, bool invert = false)
    {
        Yaw -= drag.X * .0062 * sensitivity;
        Pitch = Math.Clamp(Pitch + drag.Y * .0062 * sensitivity * (invert ? -1 : 1), -.6, 1.45);
    }
    internal void Slide(double metres, double ceiling) => Height = Math.Clamp(Height + metres, 0, Math.Max(1, ceiling));

    /// <summary>Zooms about a height on the craft's axis, so the part under the pointer stays under it.</summary>
    internal void Zoom(float steps, double? about, double ceiling)
    {
        double next = Math.Clamp(Distance * Math.Pow(1.17, -steps), Nearest, Farthest);
        if (about is { } y) Height = Math.Clamp(y + (Height - y) * (next / Distance), 0, Math.Max(1, ceiling));
        Distance = next;
    }

    /// <summary>Turns the short way round, to within 40 degrees of a direction.</summary>
    internal void FaceTowards(double yaw)
    {
        double off = Math.IEEERemainder(yaw - Yaw, Math.Tau), slack = .7; if (Math.Abs(off) > slack) Yaw += off - Math.Sign(off) * slack;
    }

    internal void Frame(double bottom, double top, double radius, Vector2 screen) => (Distance, Height) = Fit(bottom, top, radius, screen);

    /// <summary>Fits a span of heights and a width into the free part of the window.</summary>
    internal (double Distance, double Height) Fit(double bottom, double top, double radius, Vector2 screen)
    {
        double tan = Math.Tan(FieldOfView / 2), free = Math.Max(.2, 1 - (Margins.Top + Margins.Bottom) / screen.Y);
        double wide = Math.Max(.15, (screen.X - Margins.Left - Margins.Right) / screen.Y);
        double tall = Math.Max(top - bottom, 1.2);
        double distance = Math.Clamp(Math.Max(tall * .5 / (tan * free * .88), radius / (tan * wide * .8)) + radius, Nearest + 1.5, Farthest);
        // The free area is not centred when the bars above and below differ in height.
        return (distance, (top + bottom) / 2 + distance * tan * (Margins.Top - Margins.Bottom) / screen.Y);
    }

    internal void Update(double seconds, Vector2 screen)
    {
        double k = 1 - Math.Exp(-seconds * 13); _yaw += (Yaw - _yaw) * k; _pitch += (Pitch - _pitch) * k; _height += (Height - _height) * k;
        _distance *= Math.Pow(Distance / _distance, k);
        _shift = -_distance * Math.Tan(FieldOfView / 2) * (Margins.Left - Margins.Right) / screen.Y;
    }
    internal void Settle(Vector2 screen) { (_yaw, _pitch, _distance, _height) = (Yaw, Pitch, Distance, Height); Update(0, screen); }
}
