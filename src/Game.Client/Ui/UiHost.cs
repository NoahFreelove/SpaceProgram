using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Rendering;
using Game.Core.Content;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace Game.Client.Ui;

/// <summary>Draws a rectangle with its own shader; used where a draw list cannot express the picture (the navball).</summary>
internal interface IUiMaterial
{
    /// <summary>Makes the program current and sets every uniform, including the projection.</summary>
    void Bind(GL gl, in Matrix4x4 projection);
}

/// <summary>Runs Dear ImGui for the game: input, real fonts and an OpenGL backend.</summary>
/// <remarks>
/// Everything above this class is laid out in design units: a 1600x900 window is 1600x900
/// units, a 4K one about 1900x1070 with larger graphics, and <see cref="GameSettings.UiScale"/>
/// multiplies on top. Fonts are rasterized for the exact pixel size they land on, so text is
/// sharp at every desktop scale; the atlas is rebuilt when that scale changes.
/// </remarks>
internal sealed class UiHost : IDisposable
{
    private const string VertexSource = """
        #version 460 core
        layout (location = 0) in vec2 aPos; layout (location = 1) in vec2 aUv; layout (location = 2) in vec4 aColor;
        uniform mat4 uProjection; out vec2 vUv; out vec4 vColor;
        void main() { vUv = aUv; vColor = aColor; gl_Position = uProjection * vec4(aPos, 0, 1); }
        """;
    private const string FragmentSource = """
        #version 460 core
        in vec2 vUv; in vec4 vColor; uniform sampler2D uTexture; out vec4 oColor;
        void main() { oColor = vColor * texture(uTexture, vUv); }
        """;
    private const nint MaterialBase = 0x4000_0000;

    private readonly GL _gl; private readonly IView _view; private readonly IInputContext _input;
    private readonly GameSettings _settings; private nint _context;
    private readonly uint _program, _vao, _vbo, _ebo; private readonly int _projectionLocation;
    private readonly List<IUiMaterial> _materials = []; private readonly List<GCHandle> _pinned = [];
    private readonly List<Action> _unsubscribe = [];
    private Navball? _navball; private uint _fontTexture; private float _fontScale; private bool _small, _smallPrint; private Vector2 _wheel; private ImGuiMouseCursor _cursor = ImGuiMouseCursor.Arrow;

    /// <summary>Framebuffer pixels per design unit.</summary>
    internal float Scale { get; private set; } = 1;
    /// <summary>Window size in design units.</summary>
    internal Vector2 Size { get; private set; } = new(1600, 900);
    /// <summary>Capture scenes use this to show hover states without a mouse. Design units.</summary>
    internal Vector2? ScriptedPointer { get; set; }
    /// <summary>Left button and wheel to go with <see cref="ScriptedPointer"/>, so a scene can rehearse a real drag.</summary>
    internal bool ScriptedPress { get; set; }
    internal float ScriptedWheel { get; set; }
    /// <summary>Where the pointer is this instant, in design units. ImGui's own copy is a frame old while a scene is drawn.</summary>
    internal Vector2 Pointer => ScriptedPointer ?? (Focus.Shown ? PadPointer ?? new(-1e6f, -1e6f) : _input.Mice.Count > 0 ? _input.Mice[0].Position * (Size.X / Math.Max(1, _view.Size.X)) : Vector2.Zero);
    /// <summary>A pointer pushed by a stick, where a screen has something that no list can offer. Null everywhere else.</summary>
    internal Vector2? PadPointer { get; set; }
    internal bool PadPress { get; set; }

    /// <summary>Uploads a picture for <see cref="Canvas.Image"/>. Colours are display-ready with straight alpha.</summary>
    internal unsafe nint CreateImage(int width, int height, ReadOnlySpan<byte> rgba)
    {
        uint image = _gl.GenTexture(); _gl.BindTexture(TextureTarget.Texture2D, image); _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        fixed (byte* pixels = rgba) _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        _gl.GenerateMipmap(TextureTarget.Texture2D);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.LinearMipmapLinear); _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge); _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.BindTexture(TextureTarget.Texture2D, 0); return (nint)image;
    }
    internal void DeleteImage(nint image) => _gl.DeleteTexture((uint)image);

    internal UiHost(GL gl, IView view, IInputContext input, ContentDatabase content, GameSettings settings)
    {
        _gl = gl; _view = view; _input = input; _settings = settings;
        _context = CreateContext(); Fonts.Load(content);
        _program = GlProgram.Create(gl, VertexSource, FragmentSource); _projectionLocation = gl.GetUniformLocation(_program, "uProjection");
        _vao = gl.GenVertexArray(); _vbo = gl.GenBuffer(); _ebo = gl.GenBuffer();
        Listen(); Measure(); Theme.Apply();
    }

    /// <summary>A context that leaves no settings file behind, made current.</summary>
    internal static unsafe nint CreateContext()
    {
        nint context = ImGui.CreateContext(); ImGui.SetCurrentContext(context); var io = ImGui.GetIO(); io.NativePtr->IniFilename = null;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset | ImGuiBackendFlags.HasMouseCursors; return context;
    }
    /// <summary>Starts over with a fresh ImGui. Nothing else gets it out of a frame that was left halfway.</summary>
    internal void Mend() { ImGui.DestroyContext(_context); _context = CreateContext(); _fontScale = 0; _wheel = Vector2.Zero; Measure(); Theme.Apply(); }

    /// <summary>The attitude ball, shared by every screen that shows one.</summary>
    internal Navball Navball => _navball ??= new(_gl, this);

    /// <summary>Registers a shader for <see cref="Canvas.Material"/>.</summary>
    internal nint Register(IUiMaterial material) { _materials.Add(material); return MaterialBase + _materials.Count - 1; }

    /// <summary>Interface size for a window: around 1600x900 it is drawn 1:1, and large unscaled desktops grow so that 4K is readable
    /// from the same chair. A small window mostly means a small screen, a handheld one above all, and does not get smaller print.</summary>
    internal static float AutomaticScale(Vector2 window)
    {
        double fit = Math.Min(window.X / 1600.0, window.Y / 900.0);
        return fit <= 0 ? 1 : fit < 1 ? (float)(1 + Math.Min(1 - fit, .2) / 4) : (float)(Math.Round(Math.Min(Math.Pow(fit, .8), 4) * 20) / 20);
    }
    /// <summary>True where the finest print is set a little larger.</summary>
    internal static bool IsSmall(Vector2 window) => window.X < 1500 && window.Y < 880;

    /// <summary>Smallest space, in design units, that every screen may count on.</summary>
    internal static readonly Vector2 MinimumSize = new(1230, 680);
    /// <summary>The player's interface size, held back when a large one would push panels into each other.</summary>
    internal static float FittedScale(Vector2 window, float preference) =>
        Math.Max(.4f, Math.Min(Math.Clamp(preference, .5f, 3) * AutomaticScale(window), Math.Min(window.X / MinimumSize.X, window.Y / MinimumSize.Y)));

    /// <summary>Converts a renderer pixel (see <see cref="Game.Rendering.SceneRenderer.TryProject"/>) to design units.</summary>
    internal Vector2 FramebufferToOverlay(Vector2 framebufferPixels) => framebufferPixels / Scale;

    private void Measure()
    {
        var window = new Vector2(Math.Max(1, _view.Size.X), Math.Max(1, _view.Size.Y));
        float density = ImGuiOverlay.ComputeDisplayFramebufferScale(_view.FramebufferSize, _view.Size).X;
        Scale = density * FittedScale(window, _settings.UiScaleForNow ?? _settings.UiScale); _small = IsSmall(window);
        Size = new Vector2(Math.Max(1, _view.FramebufferSize.X), Math.Max(1, _view.FramebufferSize.Y)) / Scale;
    }

    internal void BeginFrame(double frameSeconds)
    {
        ImGui.SetCurrentContext(_context); Measure();
        if (_fontTexture == 0 || _smallPrint != _small || Math.Abs(_fontScale - Scale) > 1e-3f) BuildFonts();
        var io = ImGui.GetIO();
        io.DisplaySize = Size; io.DisplayFramebufferScale = new(Scale); io.DeltaTime = Math.Max(1e-4f, (float)frameSeconds);
        if (ScriptedPointer is { } scripted) { io.AddMousePosEvent(scripted.X, scripted.Y); io.AddMouseButtonEvent(0, ScriptedPress); if (ScriptedWheel != 0) { io.AddMouseWheelEvent(0, ScriptedWheel); ScriptedWheel = 0; } }
        else if (Focus.Shown) { if (PadPointer is { } at) io.AddMousePosEvent(at.X, at.Y); else io.AddMousePosEvent(-float.MaxValue, -float.MaxValue); io.AddMouseButtonEvent(0, PadPointer is not null && PadPress); }
        else if (_input.Mice.Count > 0)
        {
            var p = _input.Mice[0].Position * (Size.X / Math.Max(1, _view.Size.X)); io.AddMousePosEvent(p.X, p.Y);
        }
        if (_wheel != Vector2.Zero) { io.AddMouseWheelEvent(_wheel.X, _wheel.Y); _wheel = Vector2.Zero; }
        ImGui.NewFrame(); Canvas.FrameStarted(Scale); Focus.Begin(io.DeltaTime);
    }

    private unsafe void BuildFonts()
    {
        var io = ImGui.GetIO(); io.Fonts.Clear(); foreach (var pin in _pinned) pin.Free(); _pinned.Clear();
        Fonts.AddTo(io.Fonts, Scale, _pinned, _small); io.Fonts.Build();
        io.Fonts.GetTexDataAsRGBA32(out byte* pixels, out int width, out int height);
        if (_fontTexture != 0) _gl.DeleteTexture(_fontTexture);
        _fontTexture = _gl.GenTexture(); _gl.BindTexture(TextureTarget.Texture2D, _fontTexture);
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        io.Fonts.SetTexID((nint)_fontTexture); io.Fonts.ClearTexData();
        Fonts.Measure(Scale); (_fontScale, _smallPrint) = (Scale, _small);
    }

    internal unsafe void Render()
    {
        Focus.End(ImGui.GetIO().DeltaTime); ImGui.Render(); ShowCursor();
        var data = ImGui.GetDrawData(); int width = _view.FramebufferSize.X, height = _view.FramebufferSize.Y;
        if (width <= 0 || height <= 0 || data.CmdListsCount == 0) return;

        // The scene renderer configures some state once at start-up, so put back what this pass touches.
        int program = _gl.GetInteger(GLEnum.CurrentProgram), vao = _gl.GetInteger(GLEnum.VertexArrayBinding), buffer = _gl.GetInteger(GLEnum.ArrayBufferBinding), active = _gl.GetInteger(GLEnum.ActiveTexture);
        bool blend = _gl.IsEnabled(EnableCap.Blend), depth = _gl.IsEnabled(EnableCap.DepthTest), cull = _gl.IsEnabled(EnableCap.CullFace), scissor = _gl.IsEnabled(EnableCap.ScissorTest), srgb = _gl.IsEnabled(EnableCap.FramebufferSrgb);
        int sourceRgb = _gl.GetInteger(GLEnum.BlendSrcRgb), targetRgb = _gl.GetInteger(GLEnum.BlendDstRgb), sourceAlpha = _gl.GetInteger(GLEnum.BlendSrcAlpha), targetAlpha = _gl.GetInteger(GLEnum.BlendDstAlpha), equationRgb = _gl.GetInteger(GLEnum.BlendEquationRgb), equationAlpha = _gl.GetInteger(GLEnum.BlendEquationAlpha);
        _gl.ActiveTexture(TextureUnit.Texture0); int texture = _gl.GetInteger(GLEnum.TextureBinding2D), sampler = _gl.GetInteger(GLEnum.SamplerBinding);

        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.Enable(EnableCap.Blend); _gl.BlendEquation(BlendEquationModeEXT.FuncAdd);
        _gl.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.CullFace); _gl.Disable(EnableCap.FramebufferSrgb); _gl.Enable(EnableCap.ScissorTest);
        _gl.BindSampler(0, 0); _gl.BindVertexArray(_vao); _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo); _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ebo);
        uint stride = (uint)sizeof(ImDrawVert);
        _gl.EnableVertexAttribArray(0); _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1); _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)8);
        _gl.EnableVertexAttribArray(2); _gl.VertexAttribPointer(2, 4, VertexAttribPointerType.UnsignedByte, true, stride, (void*)16);
        var projection = Matrix4x4.CreateOrthographicOffCenter(0, Size.X, Size.Y, 0, -1, 1);

        nint bound = -1;
        for (int n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(list.VtxBuffer.Size * sizeof(ImDrawVert)), (void*)list.VtxBuffer.Data, BufferUsageARB.StreamDraw);
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(list.IdxBuffer.Size * sizeof(ushort)), (void*)list.IdxBuffer.Data, BufferUsageARB.StreamDraw);
            for (int i = 0; i < list.CmdBuffer.Size; i++)
            {
                var command = list.CmdBuffer[i];
                if (command.UserCallback != nint.Zero || command.ElemCount == 0) continue;
                var clip = command.ClipRect * Scale;
                int x = (int)Math.Max(0, MathF.Floor(clip.X)), y = (int)Math.Max(0, MathF.Floor(clip.Y));
                int right = (int)Math.Min(width, MathF.Ceiling(clip.Z)), bottom = (int)Math.Min(height, MathF.Ceiling(clip.W));
                if (right <= x || bottom <= y) continue;
                _gl.Scissor(x, height - bottom, (uint)(right - x), (uint)(bottom - y));
                if (bound != command.TextureId)
                {
                    bound = command.TextureId;
                    if (bound >= MaterialBase) _materials[(int)(bound - MaterialBase)].Bind(_gl, projection);
                    else { _gl.UseProgram(_program); _gl.UniformMatrix4(_projectionLocation, 1, false, (float*)&projection); _gl.BindTexture(TextureTarget.Texture2D, (uint)bound); }
                }
                _gl.DrawElementsBaseVertex(PrimitiveType.Triangles, command.ElemCount, DrawElementsType.UnsignedShort, (void*)(command.IdxOffset * sizeof(ushort)), (int)command.VtxOffset);
            }
        }

        void Restore(EnableCap cap, bool on) { if (on) _gl.Enable(cap); else _gl.Disable(cap); }
        Restore(EnableCap.Blend, blend); Restore(EnableCap.DepthTest, depth); Restore(EnableCap.CullFace, cull); Restore(EnableCap.ScissorTest, scissor); Restore(EnableCap.FramebufferSrgb, srgb);
        _gl.BlendEquationSeparate((GLEnum)equationRgb, (GLEnum)equationAlpha); _gl.BlendFuncSeparate((GLEnum)sourceRgb, (GLEnum)targetRgb, (GLEnum)sourceAlpha, (GLEnum)targetAlpha);
        _gl.BindTexture(TextureTarget.Texture2D, (uint)texture); _gl.BindSampler(0, (uint)sampler); _gl.ActiveTexture((TextureUnit)active);
        _gl.BindVertexArray((uint)vao); _gl.BindBuffer(BufferTargetARB.ArrayBuffer, (uint)buffer); _gl.UseProgram((uint)program);
    }

    // ---- input ----------------------------------------------------------

    private void Listen()
    {
        foreach (var keyboard in _input.Keyboards)
        {
            void Down(IKeyboard k, Key key, int _) => Press(k, key, true);
            void Up(IKeyboard k, Key key, int _) => Press(k, key, false);
            void Character(IKeyboard _, char c) => ImGui.GetIO().AddInputCharacterUTF16(c);
            keyboard.KeyDown += Down; keyboard.KeyUp += Up; keyboard.KeyChar += Character;
            _unsubscribe.Add(() => { keyboard.KeyDown -= Down; keyboard.KeyUp -= Up; keyboard.KeyChar -= Character; });
        }
        foreach (var mouse in _input.Mice)
        {
            void Down(IMouse _, MouseButton b) { if ((int)b is >= 0 and < 5) ImGui.GetIO().AddMouseButtonEvent((int)b, true); }
            void Up(IMouse _, MouseButton b) { if ((int)b is >= 0 and < 5) ImGui.GetIO().AddMouseButtonEvent((int)b, false); }
            void Wheel(IMouse _, ScrollWheel w) => _wheel += new Vector2(w.X, w.Y);
            mouse.MouseDown += Down; mouse.MouseUp += Up; mouse.Scroll += Wheel;
            _unsubscribe.Add(() => { mouse.MouseDown -= Down; mouse.MouseUp -= Up; mouse.Scroll -= Wheel; });
        }
    }

    private static void Press(IKeyboard keyboard, Key key, bool down)
    {
        var io = ImGui.GetIO();
        io.AddKeyEvent(ImGuiKey.ModCtrl, keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight));
        io.AddKeyEvent(ImGuiKey.ModShift, keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight));
        io.AddKeyEvent(ImGuiKey.ModAlt, keyboard.IsKeyPressed(Key.AltLeft) || keyboard.IsKeyPressed(Key.AltRight));
        if (Translate(key) is var mapped and not ImGuiKey.None) io.AddKeyEvent(mapped, down);
    }

    private static ImGuiKey Translate(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ImGuiKey.A + (key - Key.A),
        >= Key.Number0 and <= Key.Number9 => ImGuiKey._0 + (key - Key.Number0),
        >= Key.Keypad0 and <= Key.Keypad9 => ImGuiKey.Keypad0 + (key - Key.Keypad0),
        Key.Tab => ImGuiKey.Tab, Key.Left => ImGuiKey.LeftArrow, Key.Right => ImGuiKey.RightArrow, Key.Up => ImGuiKey.UpArrow, Key.Down => ImGuiKey.DownArrow,
        Key.PageUp => ImGuiKey.PageUp, Key.PageDown => ImGuiKey.PageDown, Key.Home => ImGuiKey.Home, Key.End => ImGuiKey.End,
        Key.Insert => ImGuiKey.Insert, Key.Delete => ImGuiKey.Delete, Key.Backspace => ImGuiKey.Backspace, Key.Space => ImGuiKey.Space,
        Key.Enter => ImGuiKey.Enter, Key.KeypadEnter => ImGuiKey.KeypadEnter, Key.Escape => ImGuiKey.Escape,
        Key.KeypadDecimal => ImGuiKey.KeypadDecimal, Key.KeypadAdd => ImGuiKey.KeypadAdd, Key.KeypadSubtract => ImGuiKey.KeypadSubtract,
        Key.ControlLeft => ImGuiKey.LeftCtrl, Key.ShiftLeft => ImGuiKey.LeftShift, Key.AltLeft => ImGuiKey.LeftAlt,
        Key.ControlRight => ImGuiKey.RightCtrl, Key.ShiftRight => ImGuiKey.RightShift, Key.AltRight => ImGuiKey.RightAlt,
        _ => ImGuiKey.None,
    };

    private void ShowCursor()
    {
        var wanted = ImGui.GetMouseCursor(); if (wanted == _cursor || ScriptedPointer is not null || _input.Mice.Count == 0) return;
        _cursor = wanted; var cursor = _input.Mice[0].Cursor;
        var standard = wanted switch
        {
            ImGuiMouseCursor.Hand => StandardCursor.Hand, ImGuiMouseCursor.TextInput => StandardCursor.IBeam,
            ImGuiMouseCursor.ResizeEW => StandardCursor.HResize, ImGuiMouseCursor.ResizeNS => StandardCursor.VResize, _ => StandardCursor.Default,
        };
        if (cursor.IsSupported(standard)) cursor.StandardCursor = standard;
    }

    public void Dispose()
    {
        foreach (var undo in _unsubscribe) undo(); _navball?.Dispose();
        if (_fontTexture != 0) _gl.DeleteTexture(_fontTexture);
        _gl.DeleteBuffer(_vbo); _gl.DeleteBuffer(_ebo); _gl.DeleteVertexArray(_vao); _gl.DeleteProgram(_program);
        ImGui.DestroyContext(_context); foreach (var pin in _pinned) pin.Free(); _pinned.Clear();
    }
}

internal static class GlProgram
{
    internal static uint Create(GL gl, string vertex, string fragment)
    {
        uint Compile(ShaderType type, string source)
        {
            uint shader = gl.CreateShader(type); gl.ShaderSource(shader, source); gl.CompileShader(shader);
            if (gl.GetShader(shader, ShaderParameterName.CompileStatus) == 0) throw new InvalidOperationException($"UI {type}: {gl.GetShaderInfoLog(shader)}");
            return shader;
        }
        uint v = Compile(ShaderType.VertexShader, vertex), f = Compile(ShaderType.FragmentShader, fragment), program = gl.CreateProgram();
        gl.AttachShader(program, v); gl.AttachShader(program, f); gl.LinkProgram(program);
        if (gl.GetProgram(program, ProgramPropertyARB.LinkStatus) == 0) throw new InvalidOperationException($"UI program: {gl.GetProgramInfoLog(program)}");
        gl.DeleteShader(v); gl.DeleteShader(f); return program;
    }
}
