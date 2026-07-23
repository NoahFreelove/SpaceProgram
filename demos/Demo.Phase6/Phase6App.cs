using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase6;

/// <summary>
/// Phase 6 round 4 demo: a glTF model loaded through the ONE public path
/// (<see cref="GltfMeshLoader.Load"/>), drawn part-by-part with the engine's
/// flat materials, riding the architecture test — the vessel sits at 1e8 m
/// (key 1) or 1e11 m (key 2) from the origin with the camera orbiting at
/// meters. Zero jitter expected, exactly like every prior phase. R toggles
/// a slow tumble so lighting sweeps every face. The -X fin is a MIRRORED
/// node instance of a closed prism, so the loader's negative-determinant
/// winding path runs live in this scene: the fin must look identical to
/// its three rotated twins. Honesty note (review wf_74e407e9 class): a
/// broken flip's visual signature here is a localized shading change on
/// that fin only — measured subtle at these lighting angles — so the
/// ENFORCEABLE guarantee is the unit suite's mirror pins (mutant killed),
/// not this eyeball check.
/// </summary>
public sealed class Phase6App : IEngineApp
{
    private static readonly Vec3d NearPosition = new(1e8, 0.0, 0.0);
    private static readonly Vec3d FarPosition = new(1e11, 0.0, 0.0);
    private static readonly Vec3d TumbleAxis = new Vec3d(0.25, 1.0, 0.15).Normalized();

    private readonly WindowLoop _loop;
    private readonly LoadedModel _model;
    private readonly string _sourcePath;
    private readonly MapCamera _camera = new(initialDistance: 10.0) { MinDistance = 2.0 };
    private readonly List<(Mesh Gpu, Material Material)> _gpuParts = [];
    private readonly List<Texture2D> _textures = [];

    private IPlatformContext? _context;
    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private double _lastFrameDelta;
    private bool _farScene;
    private bool _autoOrbit;
    private bool _tumble = true;
    private double _orbitAngle;
    // Render-side demo clock (Phase 1/9 precedent: display spin only, no
    // sim state in a rendering demo).
    private double _tumbleAngle;

    public Phase6App(WindowLoop loop, LoadedModel model, string sourcePath)
    {
        _loop = loop;
        _model = model;
        _sourcePath = sourcePath;
    }

    public double FixedDeltaTime => 0.02;

    public void Initialize(IPlatformContext context)
    {
        _context = context;
        if (context.IsHeadless)
            return;

        GL gl = context.Gl!;
        var fb = context.Window!.FramebufferSize;
        _renderer = new ForwardRenderer(gl, fb.X, fb.Y);
        context.Window!.FramebufferResize += size => _renderer.Resize(size.X, size.Y);

        foreach (LoadedMeshPart part in _model.Parts)
        {
            // Round 5: decoded baseColor textures upload here (the loader
            // is CPU-only) and attach as the material's Albedo.
            Material material = part.Material;
            if (part.BaseColorTexture is not null)
            {
                Texture2D texture = _renderer.CreateTexture(part.BaseColorTexture);
                _textures.Add(texture);
                material = material with { Albedo = texture };
            }
            _gpuParts.Add((_renderer.CreateMesh(part.Mesh), material));
        }
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260720, StarCount: 6144));
        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        _camera.Attach(context.Input!);

        foreach (IKeyboard keyboard in context.Input!.Keyboards)
            keyboard.KeyDown += OnKeyDown;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape: _loop.RequestExit(); break;
            case Key.O: _autoOrbit = !_autoOrbit; break;
            case Key.R: _tumble = !_tumble; break;
            case Key.Number1: _farScene = false; break;
            case Key.Number2: _farScene = true; break;
            case Key.V: _camera.Distance = 10.0; break;
        }
    }

    public void FixedTick()
    {
        // Pure rendering demo: no simulation state.
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _lastFrameDelta = frameDeltaSeconds;
        if (_tumble)
            _tumbleAngle = (_tumbleAngle + frameDeltaSeconds * 0.25) % (2.0 * Math.PI);
        if (_autoOrbit)
            _orbitAngle += frameDeltaSeconds * 0.4;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        Vec3d vesselPosition = _farScene ? FarPosition : NearPosition;
        QuatD tumble = QuatD.FromAxisAngle(TumbleAxis, _tumbleAngle);
        _camera.FocusPoint = vesselPosition;

        CameraState camera = _autoOrbit
            ? AutoOrbitCamera(vesselPosition)
            : new CameraState(_camera.Position, _camera.Orientation,
                VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, SunWorldPosition: Vec3d.Zero));

        var transform = new WorldTransform(vesselPosition, tumble, 1.0);
        foreach ((Mesh gpu, Material material) in _gpuParts)
            _renderer.Draw(gpu, material, transform);

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawOverlay(camera.WorldPosition, vesselPosition);
        _imgui.Render();
    }

    /// <summary>The acceptance orbit: an 8 m circle around the vessel at a
    /// slight elevation, world-Y up (free space — no ground to align to).</summary>
    private CameraState AutoOrbitCamera(in Vec3d vesselPosition)
    {
        const double distance = 8.0, elevation = 0.25;
        Vec3d offset = new Vec3d(
            Math.Cos(_orbitAngle) * Math.Cos(elevation),
            Math.Sin(elevation),
            Math.Sin(_orbitAngle) * Math.Cos(elevation)) * distance;
        Vec3d position = vesselPosition + offset;
        Vec3d forward = (vesselPosition - position).Normalized();
        Vec3d right = Vec3d.Cross(forward, Vec3d.UnitY).Normalized();
        Vec3d up = Vec3d.Cross(right, forward);
        return new CameraState(position, LookRotation(right, up, forward),
            VerticalFovRadians: Math.PI / 3.0, NearPlaneMeters: 0.05);
    }

    /// <summary>Camera→world basis (camera looks down −Z) to a unit QuatD —
    /// the Phase 9 trace-branch conversion, doubles.</summary>
    private static QuatD LookRotation(in Vec3d right, in Vec3d up, in Vec3d forward)
    {
        double m00 = right.X, m01 = up.X, m02 = -forward.X;
        double m10 = right.Y, m11 = up.Y, m12 = -forward.Y;
        double m20 = right.Z, m21 = up.Z, m22 = -forward.Z;
        double trace = m00 + m11 + m22;
        double x, y, z, w;
        if (trace > 0.0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2.0;
            w = 0.25 * s; x = (m21 - m12) / s; y = (m02 - m20) / s; z = (m10 - m01) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
            w = (m21 - m12) / s; x = 0.25 * s; y = (m01 + m10) / s; z = (m02 + m20) / s;
        }
        else if (m11 > m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
            w = (m02 - m20) / s; x = (m01 + m10) / s; y = 0.25 * s; z = (m12 + m21) / s;
        }
        else
        {
            double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
            w = (m10 - m01) / s; x = (m02 + m20) / s; y = (m12 + m21) / s; z = 0.25 * s;
        }
        return new QuatD(x, y, z, w).Normalized();
    }

    private void DrawOverlay(in Vec3d cameraPosition, in Vec3d vesselPosition)
    {
        // Cap the pane's auto-fit width: a long model path in the unwrapped
        // source line otherwise grows the window across most of the screen
        // (found by the round-5 capture harness — the pane dimmed the
        // vessel it was documenting).
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(420, 0), new Vector2(720, float.MaxValue));
        ImGui.Begin("Phase 6 — glTF mesh loading");
        ImGui.Text($"model = '{_model.Name}'");
        ImGui.TextWrapped($"source = {_sourcePath}");
        ImGui.Text($"scene = vessel at {(_farScene ? "1e11" : "1e8")} m from origin   " +
                   $"camera at {FormatMeters((_camera.Position - vesselPosition).Length)}   " +
                   $"auto-orbit = {(_autoOrbit ? "ON (8 m)" : "off")}   " +
                   $"tumble = {(_tumble ? "on" : "off")}");
        ImGui.SeparatorText($"parts ({_model.Parts.Count})");
        foreach (LoadedMeshPart part in _model.Parts)
            ImGui.Text($"{part.Name}: {part.Mesh.TriangleCount} tris, " +
                       $"{part.Material.Kind}" +
                       (part.BaseColorTexture is null
                           ? ""
                           : $", textured {part.BaseColorTexture.Width}×{part.BaseColorTexture.Height}"));
        if (_model.Skipped.Count > 0)
        {
            ImGui.SeparatorText($"skipped ({_model.Skipped.Count})");
            foreach (string note in _model.Skipped)
                ImGui.TextWrapped(note);
        }
        ImGui.SeparatorText("NEXT");
        ImGui.TextWrapped(
            "Press O: the camera circles the vessel at 8 m — the authored " +
            "rocket should read clean (colors, four fins, green beacon " +
            "glowing unlit). Round 5: the hull is TEXTURED (panel grid, " +
            "roll-pattern checker, flag block, upright — the .glb embeds " +
            "the PNG and the loader decodes it). " +
            "All four fins must look IDENTICAL: the -X fin " +
            "is a mirrored node instance riding the loader's winding-flip " +
            "path (the rule itself is pinned by the test suite). R stops " +
            "the tumble for a close look. Press 2 and repeat at 1e11 m — " +
            "zero jitter. To load your own model: dotnet run --project " +
            "demos/Demo.Phase6 -- <path>.glb");
        ImGui.Text("O auto-orbit   1/2 near/far   R tumble   V reset zoom   " +
                   "RMB drag rotate   scroll zoom   Esc quit");
        ImGui.End();
    }

    private static string FormatMeters(double meters) =>
        Math.Abs(meters) >= 1e4
            ? (meters / 1000.0).ToString("N1", CultureInfo.InvariantCulture) + " km"
            : meters.ToString("N2", CultureInfo.InvariantCulture) + " m";

    public void Shutdown()
    {
        foreach ((Mesh gpu, _) in _gpuParts)
            gpu.Dispose();
        foreach (Texture2D texture in _textures)
            texture.Dispose();
        _imgui?.Dispose();
        _renderer?.Dispose();
    }
}
