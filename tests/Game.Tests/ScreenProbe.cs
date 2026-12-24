using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Game.Client;
using Game.Client.Audio;
using Game.Client.Pads;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Craft;
using Game.Core.Vehicles;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Xunit;

namespace Game.Tests;

/// <summary>Runs real screens without a window: draws them, presses their controls and reads what they say.
/// Nothing is rendered, so a screen's own <see cref="IScreen.Render"/> must not be called.</summary>
internal sealed class ScreenProbe : IDisposable
{
    private readonly nint _context = Alone(new StackTrace()) ? UiHost.CreateContext() : 0; private readonly List<GCHandle> _pinned = []; private readonly float _scale;
    private Vector2? _press;
    internal GameServices Services { get; }
    internal GameApp App { get; }
    /// <summary>A pad that nobody touches until the test does.</summary>
    internal ScriptedPad Hands { get; } = new();
    /// <summary>Everything written on the screen in the last frame, in the order it was drawn.</summary>
    internal IReadOnlyList<string> Said { get; private set; } = [];
    internal IReadOnlyList<string> Toasts => Kit.Laid!.Where(l => l.Name.StartsWith("toast: ", StringComparison.Ordinal)).Select(l => l.Name[7..]).ToArray();

    /// <summary>The interface keeps its state in one place for the whole process. Two tests that use it at the same moment bring everything down, but
    /// only now and then, so a test class that does not take turns is told about it every time.</summary>
    internal static bool Alone(StackTrace way)
    {
        foreach (var frame in way.GetFrames())
        {
            var type = frame.GetMethod()?.DeclaringType; while (type?.DeclaringType is { } outer) type = outer;
            if (type is null || !type.GetMethods().Any(m => m.IsDefined(typeof(FactAttribute), true))) continue;
            if (type.GetCustomAttributesData().Any(a => a.AttributeType == typeof(CollectionAttribute) && a.ConstructorArguments[0].Value as string == nameof(HudLayoutTests))) return true;
            throw new InvalidOperationException($"{type.Name} uses the interface, so it has to take turns: [Collection(nameof(HudLayoutTests))].");
        }
        return true;
    }

    internal ScreenProbe(ContentDatabase? content = null, GameSettings? settings = null, GameAudio? audio = null, bool capture = false, int width = 1600, int height = 900, float preference = 1, ModCare? mods = null)
    {
        content ??= TestWorld.Content; settings ??= new(); App = new(null!, content, settings, null); var pad = new PadInput(Hands, settings);
        // Screens ask it for its size and tell it where the pad points. Everything else about it, and about the ball it keeps, needs a window.
        var ui = (UiHost)RuntimeHelpers.GetUninitializedObject(typeof(UiHost)); void Give(string field, object value) => typeof(UiHost).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(ui, value);
        Give("_navball", RuntimeHelpers.GetUninitializedObject(typeof(Navball))); var nothing = new Nothing(); Give("_input", nothing); Give("_gl", GL.GetApi(_ => Marshal.GetFunctionPointerForDelegate(Undrawn)));
        Services = new()
        {
            App = App, Content = content, Settings = settings, Parts = new PartCatalog(content), Renderer = null!, Ui = ui, Keys = new(settings) { Pad = pad }, Pad = pad, Audio = audio ?? new(content, settings, silent: true),
            Input = nothing, IsCapture = capture, Mods = mods ?? new(content.Found),
        };
        ImGui.SetCurrentContext(_context); var window = new Vector2(width, height); _scale = UiHost.FittedScale(window, preference); var io = ImGui.GetIO();
        Fonts.Load(content); io.Fonts.Clear(); Fonts.AddTo(io.Fonts, _scale, _pinned); io.Fonts.Build(); io.Fonts.GetTexDataAsRGBA32(out nint _, out _, out _); io.Fonts.SetTexID(1); Fonts.Measure(_scale);
        io.DisplaySize = window / _scale; Give("<Size>k__BackingField", io.DisplaySize); io.DeltaTime = 1 / 60f; Theme.Apply(); Focus.Clear(); Kit.Seen = []; Kit.Laid = [];
    }
    public void Dispose()
    {
        Focus.Shown = false; Focus.Clear(); Typing.Close(false); Kit.Seen = null; Kit.Laid = null; Canvas.Said = null; Services.Audio.Dispose(); ImGui.DestroyContext(_context); foreach (var pin in _pinned) pin.Free();
    }

    internal void Frame(Action draw)
    {
        var io = ImGui.GetIO(); if (_press is { } at) { io.AddMousePosEvent(at.X, at.Y); }
        Kit.Laid = []; Kit.Seen = []; var said = new List<string>(); Canvas.Said = said; ImGui.NewFrame(); Canvas.FrameStarted(_scale); Focus.Begin(io.DeltaTime); draw(); Typing.Draw(io.DeltaTime); Focus.End(io.DeltaTime); ImGui.EndFrame(); Said = said;
    }
    internal void Frame(IScreen screen, int times = 1) { for (int i = 0; i < times; i++) Frame(() => screen.DrawUi(1.0 / 60)); }

    /// <summary>A graphics driver that does nothing it is asked to: pictures can be handed to it and are never seen.</summary>
    private static readonly Action Undrawn = () => { };

    /// <summary>One turn of the game but for its picture: what the hands did, the screen's own step, and then its interface.</summary>
    internal void Step(IScreen screen, int times = 1)
    {
        const double seconds = 1 / 60.0; var (pad, ui) = (Services.Pad, Services.Ui);
        for (int i = 0; i < times; i++)
        {
            pad.Poll(); Focus.Shown = pad.InUse; while (pad.Next(out var press)) if (Typing.On) Typing.PadDown(press); else screen.PadDown(press);
            pad.Advance(seconds); screen.Update(seconds); if (Focus.Shown && screen.PadScrolls) Focus.Scroll(-pad.View.Y * (float)seconds * 1100);
            var io = ImGui.GetIO(); if (ui.ScriptedPointer is { } at) { io.AddMousePosEvent(at.X, at.Y); io.AddMouseButtonEvent(0, ui.ScriptedPress); }
            else if (Focus.Shown && ui.PadPointer is { } pushed) { io.AddMousePosEvent(pushed.X, pushed.Y); io.AddMouseButtonEvent(0, ui.PadPress); }
            Frame(screen);
        }
    }

    /// <summary>Whether anything in the last frame was drawn in this colour, fully opaque.</summary>
    internal bool Shows(Vector4 color)
    {
        uint wanted = Theme.Color(color); ImGui.Render(); var data = ImGui.GetDrawData();
        for (int i = 0; i < data.CmdListsCount; i++) { var vertices = data.CmdLists[i].VtxBuffer; for (int v = 0; v < vertices.Size; v++) if (vertices[v].col == wanted) return true; }
        return false;
    }

    /// <summary>The colours of everything drawn over a point in the last frame, from the top down, without what is invisible there.</summary>
    internal List<uint> Over(Vector2 p)
    {
        ImGui.Render(); var data = ImGui.GetDrawData(); var found = new List<uint>();
        for (int i = 0; i < data.CmdListsCount; i++)
        {
            var list = data.CmdLists[i]; var vertices = list.VtxBuffer; var indices = list.IdxBuffer;
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                var command = list.CmdBuffer[c]; var clip = command.ClipRect; if (p.X < clip.X || p.Y < clip.Y || p.X > clip.Z || p.Y > clip.W) continue;
                for (uint k = 0; k + 2 < command.ElemCount; k += 3)
                {
                    var a = vertices[(int)(indices[(int)(command.IdxOffset + k)] + command.VtxOffset)]; var b = vertices[(int)(indices[(int)(command.IdxOffset + k + 1)] + command.VtxOffset)]; var d = vertices[(int)(indices[(int)(command.IdxOffset + k + 2)] + command.VtxOffset)];
                    float Side(Vector2 u, Vector2 v) => (v.X - u.X) * (p.Y - u.Y) - (v.Y - u.Y) * (p.X - u.X); float x = Side(a.pos, b.pos), y = Side(b.pos, d.pos), z = Side(d.pos, a.pos);
                    if ((x < 0 || y < 0 || z < 0) && (x > 0 || y > 0 || z > 0) || x == 0 && y == 0 && z == 0) continue;
                    uint color = (a.col >> 24) >= (b.col >> 24) && (a.col >> 24) >= (d.col >> 24) ? a.col : (b.col >> 24) >= (d.col >> 24) ? b.col : d.col; if (color >> 24 > 8) found.Add(color);
                }
            }
        }
        found.Reverse(); return found;
    }

    /// <summary>Clicks a control by its label, as somebody with a mouse would. False when it is not there or does not answer.</summary>
    internal bool Click(IScreen screen, string label)
    {
        Frame(screen); if (!Kit.Seen!.TryGetValue(label, out var control)) return false;
        var io = ImGui.GetIO(); _press = control.Min + control.Size / 2; Frame(screen, 2); io.AddMouseButtonEvent(0, true); Frame(screen); io.AddMouseButtonEvent(0, false); Frame(screen); _press = null;
        io.AddMousePosEvent(-1, -1); return true;
    }

    /// <summary>The screen the game has been told to show next, taken from it.</summary>
    internal IScreen? Next()
    {
        var field = typeof(GameApp).GetField("_next", BindingFlags.NonPublic | BindingFlags.Instance)!; var next = (IScreen?)field.GetValue(App); field.SetValue(App, null); return next;
    }

    private sealed class Nothing : IInputContext
    {
        public nint Handle => 0;
        public IReadOnlyList<IGamepad> Gamepads => [];
        public IReadOnlyList<IJoystick> Joysticks => [];
        public IReadOnlyList<IKeyboard> Keyboards => [];
        public IReadOnlyList<IMouse> Mice => [];
        public IReadOnlyList<IInputDevice> OtherDevices => [];
        public event Action<IInputDevice, bool>? ConnectionChanged { add { } remove { } }
        public void Dispose() { }
    }

    /// <summary>No test may ever read or write the saves of whoever runs it.</summary>
    [ModuleInitializer]
    internal static void KeepAwayFromRealSaves()
    {
        string home = Path.Combine(Path.GetTempPath(), $"spaceprogram-tests-{Environment.ProcessId}");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(home, "data")); Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(home, "config"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { if (Directory.Exists(home)) Directory.Delete(home, true); } catch (IOException) { } };
    }
}
