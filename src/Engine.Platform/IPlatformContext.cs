using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace Engine.Platform;

/// <summary>
/// What the platform hands an <see cref="IEngineApp"/> at
/// <see cref="IEngineApp.Initialize"/>. Deliberately thin: Silk.NET types are
/// exposed directly rather than wrapped — an input-abstraction layer is
/// exactly the kind of speculative feature Invariant 10 forbids (input
/// rebinding is a Phase 6 candidate, decided then, not prepared for now).
/// </summary>
/// <remarks>
/// Engine.Sim never sees this type (it lives in Engine.Platform, which Sim
/// may not reference), so Silk.NET leaking through here cannot contaminate
/// the headless simulation.
/// </remarks>
public interface IPlatformContext
{
    /// <summary>True under <see cref="HeadlessLoop"/>: no window, no GL, no
    /// input. Apps must tolerate this by skipping all render-side setup.</summary>
    bool IsHeadless { get; }

    /// <summary>The Silk.NET window, or null when headless.</summary>
    IWindow? Window { get; }

    /// <summary>The OpenGL 4.6 core-profile API object, or null when headless.</summary>
    GL? Gl { get; }

    /// <summary>Keyboards and mice, or null when headless.</summary>
    IInputContext? Input { get; }
}

/// <summary>The context handed to apps by <see cref="HeadlessLoop"/>:
/// no window, no GL, no input.</summary>
internal sealed class HeadlessContext : IPlatformContext
{
    public static readonly HeadlessContext Instance = new();

    private HeadlessContext() { }

    public bool IsHeadless => true;
    public IWindow? Window => null;
    public GL? Gl => null;
    public IInputContext? Input => null;
}

/// <summary>The context handed to apps by <see cref="WindowLoop"/> once the
/// window and GL context exist.</summary>
internal sealed class WindowContext : IPlatformContext
{
    private readonly IWindow _window;
    private readonly GL _gl;
    private readonly IInputContext _input;

    internal WindowContext(IWindow window, GL gl, IInputContext input)
    {
        _window = window;
        _gl = gl;
        _input = input;
    }

    public bool IsHeadless => false;
    public IWindow? Window => _window;
    public GL? Gl => _gl;
    public IInputContext? Input => _input;

    internal void DisposeResources()
    {
        _input.Dispose();
        _gl.Dispose();
    }
}
