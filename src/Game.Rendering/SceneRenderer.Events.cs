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
    private double _skyGlare;   // brightness of the sky overhead, which hides anything faint beyond it

    /// <summary>Adds a black hole that bends the light of everything behind it.</summary>
    public void DrawDarkMass(in DarkMass mass) => _darkMasses.Add(mass);

    private void ClearEvents() { _darkMasses.Clear(); _depthCopied = false; _rockCount = _fineCount = 0; }

    /// <summary>Compiles what events need, so that the first one does not stutter. Safe to call every frame.</summary>
    public void PrepareEvents() { CreateLens(); CreateRubble(); CreateRocks(); }

    private void RenderEventsSolid() => RenderRocks();
    private void RenderEventsOnGround() { }
    private void RenderEventsInAir() { }

    /// <summary>Everything between the camera's own surroundings and the body about to be drawn; null once all bodies are done.</summary>
    private void RenderEventsBehind(BodyFrame? next) => RenderDarkMasses(next?.Distance ?? 0);

    /// <summary>Single-sample copy of the depth drawn so far. Nothing after the surfaces writes depth, so one copy serves the frame.</summary>
    private void CopyDepthOnce()
    {
        if (_depthCopied) return;
        _scene.Bind(); CopySceneDepth(); _depthCopied = true;
    }

    /// <summary>Resolved copy of the picture so far.</summary>
    private RenderTarget CopyColor()
    {
        if (_behind is null || _behind.Width != _scene.Width || _behind.Height != _scene.Height) { _behind?.Dispose(); _behind = new(_gl, _scene.Width, _scene.Height, SizedInternalFormat.Rgba16f); }
        _gl.BlitNamedFramebuffer(_scene.Handle, _behind.Handle, 0, 0, _scene.Width, _scene.Height, 0, 0, _scene.Width, _scene.Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        return _behind;
    }

    private void DisposeEvents() { _behind?.Dispose(); DisposeLens(); DisposeRubble(); DisposeRocks(); }
    private void FinishEvents() => RetireRubble();
}
