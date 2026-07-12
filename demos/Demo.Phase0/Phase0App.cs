using System;
using System.Globalization;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase0;

/// <summary>
/// Phase 0 demo: empty window, double-precision fly camera, ImGui overlay
/// showing the camera's world position at full precision. Starts at
/// x = 1e9 m so the full-precision readout demonstrates that sub-meter
/// motion survives at planetary distances.
/// </summary>
public sealed class Phase0App : IEngineApp
{
    private readonly WindowLoop _loop;
    private readonly SimClock _clock = new(fixedDeltaTime: 0.02);
    private readonly DebugFlyCamera _camera = new(new Vec3d(1e9, 0.0, 0.0), initialMoveSpeed: 100.0);

    private IPlatformContext? _context;
    private ImGuiOverlay? _imgui;
    private double _lastFrameDelta;

    public Phase0App(WindowLoop loop) => _loop = loop;

    public double FixedDeltaTime => _clock.FixedDeltaTime;

    public void Initialize(IPlatformContext context)
    {
        _context = context;
        if (context.IsHeadless)
            return;

        GL gl = context.Gl!;
        gl.ClearColor(0.02f, 0.02f, 0.05f, 1.0f);
        context.Window!.FramebufferResize += size => gl.Viewport(0, 0, (uint)size.X, (uint)size.Y);

        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += (_, key, _) =>
            {
                if (key == Key.Escape)
                    _loop.RequestExit();
            };
    }

    public void FixedTick() => _clock.Advance();

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        GL gl = _context!.Gl!;
        gl.Clear((uint)ClearBufferMask.ColorBufferBit);

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(alpha);
        _imgui.Render();
    }

    private void DrawOverlay(double alpha)
    {
        ImGui.Begin("Phase 0 — camera & clock");

        ImGui.SeparatorText("Camera world position (full precision)");
        ImGui.Text($"X = {R(_camera.Position.X)} m");
        ImGui.Text($"Y = {R(_camera.Position.Y)} m");
        ImGui.Text($"Z = {R(_camera.Position.Z)} m");
        ImGui.Text($"yaw = {_camera.YawRadians:0.0000} rad   pitch = {_camera.PitchRadians:0.0000} rad");
        ImGui.Text($"speed = {_camera.MoveSpeed:0.###} m/s");

        ImGui.SeparatorText("Sim clock (tick-based, Invariant 5)");
        ImGui.Text($"tick = {_clock.TickCount}");
        ImGui.Text($"t = {R(_clock.CurrentSeconds)} s");
        ImGui.Text($"alpha = {alpha:0.000}");

        ImGui.SeparatorText("Controls");
        ImGui.Text("RMB drag: look    WASD: move    E/Q: up/down");
        ImGui.Text("scroll: speed x2    Shift: x10    Esc: quit");

        ImGui.End();
    }

    private static string R(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public void Shutdown() => _imgui?.Dispose();
}
