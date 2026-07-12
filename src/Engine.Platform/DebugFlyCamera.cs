using System;
using Engine.Core;
using Silk.NET.Input;

namespace Engine.Platform;

/// <summary>
/// Debug fly camera with a double-precision world position (Phase 0). This is
/// render-side debug state, not simulation state: it is updated from
/// <see cref="IEngineApp.FrameUpdate"/> with wall-clock frame deltas and never
/// participates in fixed ticks.
/// </summary>
/// <remarks>
/// Controls: hold right mouse button to look (yaw/pitch, roll locked to 0);
/// W/S along view forward (−Z), A/D strafe, E/Q along world +Y/−Y;
/// Shift ×10 speed boost; scroll wheel multiplies base speed ×2 per notch
/// (spans 0.1 m/s to 1e11 m/s — the scene spans 1e6–1e12 m, so speed must
/// too). Orientation is stored as yaw+pitch scalars, not a composed
/// quaternion, so look drift cannot accumulate.
/// </remarks>
public sealed class DebugFlyCamera
{
    private const double MinSpeed = 0.1;
    private const double MaxSpeed = 1e11;
    private const double PitchLimit = Math.PI / 2.0 - 0.01;

    private IKeyboard? _keyboard;
    private IMouse? _mouse;
    private double _lastMouseX;
    private double _lastMouseY;
    private bool _looking;

    public DebugFlyCamera(Vec3d initialPosition, double initialMoveSpeed = 10.0)
    {
        Position = initialPosition;
        MoveSpeed = Math.Clamp(initialMoveSpeed, MinSpeed, MaxSpeed);
    }

    /// <summary>World-space camera position, meters (doubles — Invariant 1).</summary>
    public Vec3d Position { get; set; }

    /// <summary>Yaw about world +Y, radians. Positive turns left.</summary>
    public double YawRadians { get; set; }

    /// <summary>Pitch about local X, radians, clamped to ±(π/2 − 0.01).
    /// Positive looks up.</summary>
    public double PitchRadians { get; set; }

    /// <summary>World-space orientation, derived from yaw and pitch (roll is
    /// always zero).</summary>
    public QuatD Orientation => QuatD.FromYawPitchRoll(YawRadians, PitchRadians, 0.0);

    /// <summary>Base movement speed, m/s.</summary>
    public double MoveSpeed { get; set; }

    /// <summary>Look sensitivity, radians per screen pixel.</summary>
    public double LookSensitivity { get; set; } = 0.0025;

    /// <summary>Binds the first keyboard and mouse. Call once from
    /// <see cref="IEngineApp.Initialize"/> (windowed only).</summary>
    public void Attach(IInputContext input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _keyboard = input.Keyboards.Count > 0 ? input.Keyboards[0] : null;
        _mouse = input.Mice.Count > 0 ? input.Mice[0] : null;
        if (_mouse is not null)
            _mouse.Scroll += OnScroll;
    }

    private void OnScroll(IMouse mouse, ScrollWheel wheel) =>
        MoveSpeed = Math.Clamp(MoveSpeed * Math.Pow(2.0, wheel.Y), MinSpeed, MaxSpeed);

    /// <summary>Polls input and integrates position. Call once per frame from
    /// <see cref="IEngineApp.FrameUpdate"/>.</summary>
    public void Update(double frameDeltaSeconds)
    {
        UpdateLook();
        UpdateMove(frameDeltaSeconds);
    }

    private void UpdateLook()
    {
        if (_mouse is null)
            return;

        bool looking = _mouse.IsButtonPressed(MouseButton.Right);
        double mouseX = _mouse.Position.X;
        double mouseY = _mouse.Position.Y;

        if (looking && _looking)
        {
            YawRadians -= (mouseX - _lastMouseX) * LookSensitivity;
            PitchRadians = Math.Clamp(
                PitchRadians - (mouseY - _lastMouseY) * LookSensitivity,
                -PitchLimit, PitchLimit);
        }

        if (looking != _looking)
            _mouse.Cursor.CursorMode = looking ? CursorMode.Disabled : CursorMode.Normal;

        _looking = looking;
        _lastMouseX = mouseX;
        _lastMouseY = mouseY;
    }

    private void UpdateMove(double frameDeltaSeconds)
    {
        if (_keyboard is null)
            return;

        QuatD orientation = Orientation;
        Vec3d move = Vec3d.Zero;
        if (_keyboard.IsKeyPressed(Key.W)) move += orientation.Rotate(-Vec3d.UnitZ);
        if (_keyboard.IsKeyPressed(Key.S)) move += orientation.Rotate(Vec3d.UnitZ);
        if (_keyboard.IsKeyPressed(Key.A)) move += orientation.Rotate(-Vec3d.UnitX);
        if (_keyboard.IsKeyPressed(Key.D)) move += orientation.Rotate(Vec3d.UnitX);
        if (_keyboard.IsKeyPressed(Key.E)) move += Vec3d.UnitY;
        if (_keyboard.IsKeyPressed(Key.Q)) move -= Vec3d.UnitY;

        if (move.LengthSquared == 0.0)
            return;

        double speed = MoveSpeed;
        if (_keyboard.IsKeyPressed(Key.ShiftLeft) || _keyboard.IsKeyPressed(Key.ShiftRight))
            speed *= 10.0;

        Position += move.Normalized() * (speed * frameDeltaSeconds);
    }
}
