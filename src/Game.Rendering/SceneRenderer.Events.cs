using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A black hole. See <see cref="Lensing"/> for how large it looks.</summary>
/// <param name="HorizonRadius">Metres; <see cref="Lensing.HorizonRadius"/> of its mass.</param>
/// <param name="GasAxis">Unit normal of the thin disc of gas around it.</param>
/// <param name="Gas">Brightness of that gas; 0 for a hole with nothing to eat.</param>
/// <param name="Warmth">0 for cold starved gas, 1 while it is swallowing something.</param>
/// <param name="Phase">Turns made by the pattern in the gas; any growing number.</param>
public readonly record struct DarkMass(Vec3d Position, double HorizonRadius, Vec3d GasAxis, float Gas = .05f, float Warmth = 0, double Phase = 0);

// What universe events add to a frame. Everything here costs nothing until something is submitted.
public sealed partial class SceneRenderer
{
    private readonly List<DarkMass> _darkMasses = [];
    private RenderTarget? _behind;
    private bool _depthCopied;
    private (Vec3d Position, float Strength, float Color, float Radius) _glare;
    private double _skyGlare;   // brightness of the sky overhead, which hides anything faint beyond it

    /// <summary>Adds a black hole that bends the light of everything behind it.</summary>
    public void DrawDarkMass(in DarkMass mass) => _darkMasses.Add(mass);

    /// <summary>A point light so strong that craft and buildings throw shadows by it once the sun is down, such as a fireball.</summary>
    public void DrawGlare(in Vec3d position, Vector3 color, float radius)
    {
        if (color.X * radius > _glare.Strength) _glare = (position, color.X * radius, color.X, radius); AddLight(position, color, radius);
    }

    /// <summary>What the one shadow map is drawn from: the sun, or at night the brightest glare. Runs once the lights are in place.</summary>
    private Vec3d ShadowCaster(in Vec3d eye, in Vec3d toSun)
    {
        _frame.Pad0 = 0; if (_glare.Strength <= 0 || _host is null && _planets.Count == 0) return toSun;
        double least = double.MaxValue; Vec3d up = Vec3d.UnitY;
        foreach (var p in _planets) { double h = (eye - p.Position).Length / p.Radius; if (h < least) { least = h; up = (eye - p.Position).Normalized(); } }
        if (Vec3d.Dot(up, toSun) > -.05) return toSun;
        for (int i = 0; i < _frame.LightCount; i++) if (_lights[i].Position == _glare.Position) { _frame.Pad0 = i + 1; return (_glare.Position - eye).Normalized(); }
        return toSun;
    }

    private EventBudget _budget; private RenderQuality? _budgetFor; private string[] _limits = [];
    private readonly RenderTarget?[] _reduced = new RenderTarget?[5];
    private (int Left, int Low, int Width, int Height)? _box;   // where the next pass may draw, in pixels of its target

    /// <summary>Takes up another quality: the shaders carry their limits inside, so they are built again.</summary>
    private void FollowQuality()
    {
        if (_budgetFor == _quality) return;
        if (_budgetFor is not null) { DisposeLens(); DisposeRubblePrograms(); DisposeRocks(); DisposeImpacts(); DisposeTrails(); DisposeCollisions(); }
        _budgetFor = _quality; _budget = EventBudget.For(_quality); _limits = _budget.Defines;
    }

    /// <summary>A target whose pixels are <paramref name="scale"/> screen pixels wide, bound and empty.</summary>
    private RenderTarget Reduced(int scale)
    {
        int w = (_scene.Width + scale - 1) / scale, h = (_scene.Height + scale - 1) / scale; ref var target = ref _reduced[scale];
        if (target is null || target.Width != w || target.Height != h) { target?.Dispose(); target = new(_gl, w, h, SizedInternalFormat.Rgba16f); }
        target.Bind(); _gl.Disable(EnableCap.ScissorTest); _gl.ColorMask(true, true, true, true); _gl.ClearColor(0, 0, 0, 0); _gl.Clear(ClearBufferMask.ColorBufferBit);
        _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.Blend); _gl.Disable(EnableCap.CullFace); return target;
    }

    /// <summary>Lays a reduced effect over the scene. Expects the box and body to be set.</summary>
    /// <param name="depth">Reversed depth of the effect if something solid may stand in front of it, or 0.</param>
    private void Enlarge(RenderTarget from, int scale, BodyFrame? veiledBy, double kilometres, float depth = 0)
    {
        _upsample ??= ShaderProgram.Fullscreen(_gl, "upsample.frag");
        _scene.Bind(); BlendState(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); if (depth > 0) _gl.Enable(EnableCap.DepthTest); else _gl.Disable(EnableCap.DepthTest);
        from.Color!.Bind(0); _gl.BindTextureUnit(1, _fxDepth); BindVeil(veiledBy, _upsample); _upsample.Set("uFar", (float)kilometres);
        _upsample.Set("uScale", scale); DrawInBox(_upsample, _scene, EventBudget.EnlargeReads, depth);
    }

    /// <summary>Draws over the box found last, in parts small enough for the GPU, and forgets the box.</summary>
    private void DrawInBox(ShaderProgram program, RenderTarget target, int readsEach, float depth = 0)
    {
        var (left, low, width, height) = Within(_box, target.Width, target.Height); _box = null; if (width <= 0 || height <= 0) return;
        program.Set("uQuadDepth", depth); program.Use(); _gl.BindVertexArray(_emptyVao); _gl.Enable(EnableCap.ScissorTest);
        var (columns, rows) = Cut(width, height, readsEach, Careful);
        for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
        {
            int x0 = width * x / columns, y0 = height * y / rows;
            _gl.Scissor(left + x0, low + y0, (uint)(width * (x + 1) / columns - x0), (uint)(height * (y + 1) / rows - y0));
            NextPiece(); _gl.DrawArrays(PrimitiveType.Triangles, 0, 3); _drawCalls++;
        }
        _gl.Disable(EnableCap.ScissorTest);
    }
    /// <summary>What a target has of a box; all of it when there is no box.</summary>
    internal static (int Left, int Low, int Width, int Height) Within((int Left, int Low, int Width, int Height)? box, int width, int height)
    {
        if (box is not var (left, low, across, up)) return (0, 0, width, height); int x = Math.Clamp(left, 0, width), y = Math.Clamp(low, 0, height);
        return (x, y, Math.Clamp(left + across, x, width) - x, Math.Clamp(low + up, y, height) - y);
    }

    private void ClearEvents() { FollowQuality(); _box = null; _glare = default; _darkMasses.Clear(); _depthCopied = false; _rockCount = _tinyCount = _fineCount = 0; ClearImpacts(); ClearTrails(); ClearCollisions(); }

    /// <summary>Compiles what events need, so that the first one does not stutter. Safe to call every frame.</summary>
    public void PrepareEvents() { FollowQuality(); CreateLens(); CreateRubble(); CreateRocks(); CreateImpacts(); CreateTrails(); CreateCollisions(); }

    private void RenderEventsSolid() => RenderRocks();
    private void RenderEventsOnGround() => RenderGroundMarks();
    private void RenderEventsInAir() { RenderFlashes(); RenderBursts(); RenderTrails(); RenderCurtains(); }

    /// <summary>Everything between the camera's own surroundings and the body about to be drawn; null once all bodies are done.</summary>
    private void RenderEventsBehind(BodyFrame? next) => RenderDarkMasses(next?.Distance ?? 0);

    /// <summary>Single-sample copy of the depth drawn so far. Nothing after the surfaces writes depth, so one copy serves the frame.</summary>
    private void CopyDepthOnce()
    {
        _gl.Disable(EnableCap.ScissorTest); if (_depthCopied) return;   // the box would clip the copy
        _scene.Bind(); CopySceneDepth(); _depthCopied = true;
    }

    /// <summary>Resolved copy of the picture so far.</summary>
    private RenderTarget CopyColor()
    {
        if (_behind is null || _behind.Width != _scene.Width || _behind.Height != _scene.Height) {
            _behind?.Dispose(); _behind = new(_gl, _scene.Width, _scene.Height, SizedInternalFormat.Rgba16f); }
        _gl.Disable(EnableCap.ScissorTest);
        _gl.BlitNamedFramebuffer(_scene.Handle, _behind.Handle, 0, 0, _scene.Width, _scene.Height, 0, 0, _scene.Width, _scene.Height,
            ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        return _behind;
    }

    private void DisposeEvents() { _behind?.Dispose(); foreach (var target in _reduced) target?.Dispose(); DisposeLens(); DisposePortrait(); DisposeRubble(); DisposeRocks(); DisposeImpacts(); DisposeTrails(); DisposeCollisions(); }
    private void FinishEvents() => RetireRubble();
}
