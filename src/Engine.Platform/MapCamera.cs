using System;
using Engine.Core;
using Silk.NET.Input;

namespace Engine.Platform;

/// <summary>
/// The map-view camera (Phase 3), separate from the flight/fly camera by
/// contract: orbits a focus point at a zoomable distance. Double-precision
/// world position throughout (Invariant 1); zoom is multiplicative, spanning
/// vessel scale (10 m) to full-system scale (1e13 m).
/// </summary>
/// <remarks>
/// The app sets <see cref="FocusPoint"/> every frame (bodies move under
/// warp); the camera stays glued to it. RMB-drag orbits, scroll zooms
/// (×1.3 per notch). Like the fly camera this is render-side debug/UI
/// state — wall-clock driven, never part of the deterministic sim.
/// </remarks>
public sealed class MapCamera
{
    private const double PitchLimit = Math.PI / 2.0 - 0.01;
    private const double ZoomStep = 1.3;

    private IMouse? _mouse;
    private double _lastMouseX;
    private double _lastMouseY;
    private bool _dragging;

    public MapCamera(double initialDistance) =>
        Distance = initialDistance;

    /// <summary>The world point the camera looks at; set per frame.</summary>
    public Vec3d FocusPoint { get; set; }

    /// <summary>Camera-to-focus distance, meters; clamped to
    /// [<see cref="MinDistance"/>, <see cref="MaxDistance"/>].</summary>
    public double Distance { get; set; }

    /// <summary>Closest zoom, meters. Default 10 (vessel scale).</summary>
    public double MinDistance { get; set; } = 10.0;

    /// <summary>Farthest zoom, meters. Default 1e13 (system scale).</summary>
    public double MaxDistance { get; set; } = 1e13;

    /// <summary>Orbit yaw about the focus, radians.</summary>
    public double YawRadians { get; set; }

    /// <summary>Orbit pitch, radians, clamped shy of the poles. Negative
    /// looks down from above the ecliptic — the default map perspective.</summary>
    public double PitchRadians { get; set; } = -1.1;

    /// <summary>Look sensitivity, radians per window unit of mouse travel
    /// (window units, not framebuffer pixels — they differ on scaled
    /// displays; see ImGuiOverlay's coordinate-space remarks).</summary>
    public double LookSensitivity { get; set; } = 0.005;

    /// <summary>The frame's up direction the orbit is expressed in.
    /// Default world +Y (the Phase 3 behavior, bit-preserved — composing
    /// with the identity alignment is exact). Demos set this per frame to
    /// blend from LOCAL VERTICAL near a body's surface to universal up
    /// when orbiting (Phase 9 UAT round 2, Noah's request).</summary>
    public Vec3d UpVector { get; set; } = Vec3d.UnitY;

    /// <summary>Camera orientation: looking at the focus point, yaw/pitch
    /// expressed in the <see cref="UpVector"/>-aligned frame.</summary>
    public QuatD Orientation =>
        QuatD.FromToRotation(Vec3d.UnitY, UpVector)
        * QuatD.FromYawPitchRoll(YawRadians, PitchRadians, 0.0);

    /// <summary>Camera world position: focus + back-off along the view axis.</summary>
    public Vec3d Position => FocusPoint + Orientation.Rotate(Vec3d.UnitZ) * Distance;

    /// <summary>Binds the first mouse: scroll = zoom, RMB drag = orbit.</summary>
    public void Attach(IInputContext input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _mouse = input.Mice.Count > 0 ? input.Mice[0] : null;
        if (_mouse is not null)
            _mouse.Scroll += OnScroll;
    }

    private void OnScroll(IMouse mouse, ScrollWheel wheel) =>
        Distance = Math.Clamp(Distance * Math.Pow(ZoomStep, -wheel.Y), MinDistance, MaxDistance);

    /// <summary>Polls the drag state; call once per frame from FrameUpdate.</summary>
    public void Update(double frameDeltaSeconds)
    {
        if (_mouse is null)
            return;

        bool dragging = _mouse.IsButtonPressed(MouseButton.Right);
        double x = _mouse.Position.X;
        double y = _mouse.Position.Y;
        if (dragging && _dragging)
        {
            YawRadians -= (x - _lastMouseX) * LookSensitivity;
            PitchRadians = Math.Clamp(
                PitchRadians - (y - _lastMouseY) * LookSensitivity, -PitchLimit, PitchLimit);
        }
        if (dragging != _dragging)
            _mouse.Cursor.CursorMode = dragging ? CursorMode.Disabled : CursorMode.Normal;
        _dragging = dragging;
        _lastMouseX = x;
        _lastMouseY = y;

        Distance = Math.Clamp(Distance, MinDistance, MaxDistance);
    }
}
