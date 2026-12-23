using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Engine.Platform;
using Game.Client;
using Game.Client.Audio;
using Game.Client.Capture;
using Game.Client.Flight;
using Game.Client.Pads;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Screens.Hangar;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;
using ImGuiNET;
using Silk.NET.Input;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Nobody with a pad may ever be stuck: every screen can be left, everything on it can be reached, and no lesson asks for a key.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed partial class PadScreensTests(ITestOutputHelper output) : IDisposable
{
    private static readonly PadPress East = new(PadButton.East), Menu = new(PadButton.Start);
    private readonly nint _context = UiHost.CreateContext(); private readonly List<GCHandle> _pinned = []; private readonly GameAudio _audio = new(TestWorld.Content, new(), silent: true);
    private readonly ScriptedPad _hands = new(); private readonly string _folder = Directory.CreateTempSubdirectory("pad-screens-").FullName; private float _scale; private GameServices? _services;

    public void Dispose()
    {
        Focus.Shown = false; Focus.Clear(); Typing.Close(false); ImGui.DestroyContext(_context); foreach (var pin in _pinned) pin.Free(); _audio.Dispose(); Directory.Delete(_folder, true);
    }

    private GameServices Services
    {
        get
        {
            if (_services is not null) return _services;
            var settings = new GameSettings(); var pad = new PadInput(_hands, settings); pad.Poll(); pad.InUse = true;
            return _services = new() { App = null!, Content = TestWorld.Content, Settings = settings, Parts = null!, Renderer = null!, Ui = null!, Keys = new(settings) { Pad = pad }, Pad = pad, Audio = _audio, Input = null!, IsCapture = true };
        }
    }
    private void Open(int width = 1280, int height = 800)
    {
        ImGui.SetCurrentContext(_context); _scale = UiHost.FittedScale(new(width, height), 1); var io = ImGui.GetIO(); Fonts.Load(TestWorld.Content); io.Fonts.Clear(); Fonts.AddTo(io.Fonts, _scale, _pinned, UiHost.IsSmall(new(width, height)));
        io.Fonts.Build(); io.Fonts.GetTexDataAsRGBA32(out nint _, out _, out _); io.Fonts.SetTexID(1); Fonts.Measure(_scale); io.DisplaySize = new Vector2(width, height) / _scale; io.DeltaTime = 1 / 60f; Theme.Apply(); Focus.Clear(); Focus.Shown = true;
    }
    private void Frame(Action draw) { ImGui.NewFrame(); Canvas.FrameStarted(_scale); Focus.Begin(1 / 60f); draw(); Typing.Draw(1 / 60.0); Focus.End(1 / 60f); ImGui.EndFrame(); }

    private static IEnumerable<Type> Kinds<T>() => typeof(T).Assembly.GetTypes().Where(t => typeof(T).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false }).OrderBy(t => t.Name, StringComparer.Ordinal);

    // ---- the way out -----------------------------------------------------

    /// <summary>Finds new panels by itself. A panel that keeps the back button for something else has to give it back in the end.</summary>
    [Fact]
    public void EveryPanelIsLeftWithTheSameButton()
    {
        var kinds = Kinds<Overlay>().ToArray(); Assert.True(kinds.Length > 20);
        foreach (var kind in kinds)
        {
            var stack = new OverlayStack(Services); stack.Push(kind == typeof(FlightSummaryOverlay) ? Report(() => { }) : (Overlay)RuntimeHelpers.GetUninitializedObject(kind));
            // It is gone before it is told so, and what it does then may need more than there is here.
            try { for (int i = 0; i < 4 && stack.Any; i++) stack.PadDown(East); } catch (NullReferenceException) when (!stack.Any) { }
            Assert.False(stack.Any, $"{kind.Name} cannot be left with a pad");
        }
    }

    private static FlightSummaryOverlay Report(Action? goOn, Action? leave = null) => new(FlightSummary.Of(TestWorld.Flight()), new(null, leave ?? (() => { }), Continue: goOn), Calendar.For(TestWorld.World.Build(), TestWorld.World), []);

    /// <summary>After the end there is no flight to go back to, and what comes next is a button away.</summary>
    [Fact]
    public void TheLastReportIsLeftByWhatItOffers()
    {
        Open(); bool left = false; var stack = new OverlayStack(Services); stack.Push(Report(null, () => left = true)); void Draw() => Frame(() => stack.Draw(1 / 60.0)); for (int i = 0; i < 4; i++) Draw();
        stack.PadDown(East); Draw(); Assert.True(stack.Any); Assert.False(left); Assert.Equal("Space centre", Focus.CurrentName); stack.PadDown(new(PadButton.South)); Draw(); Assert.True(left);
    }

    [Fact]
    public void EveryRoomIsLeftWithTheSameButton()
    {
        var kinds = Kinds<Room>().ToArray(); Assert.True(kinds.Length > 5);
        foreach (var kind in kinds) Assert.False(((Room)RuntimeHelpers.GetUninitializedObject(kind)).KeyDown(Key.Escape), $"{kind.Name} keeps the way out for itself");
    }

    /// <summary>Behind every place where one can be is a menu with the way out of it.</summary>
    [Fact]
    public void EveryScreenOpensItsMenu()
    {
        // The title has its way out on the page, and so has the notice after something went wrong.
        var without = new[] { typeof(MainMenuScreen), typeof(TroubleScreen) }; var kinds = Kinds<IScreen>().Where(k => k.Namespace != typeof(CaptureScenes).Namespace && k.Name != "Blank").Except(without).ToArray(); Assert.True(kinds.Length > 2);
        foreach (var kind in kinds)
        {
            var screen = (IScreen)RuntimeHelpers.GetUninitializedObject(kind); var stack = new OverlayStack(Services);
            foreach (var field in kind.GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.FieldType == typeof(OverlayStack)) field.SetValue(screen, stack); else if (field.FieldType == typeof(GameServices)) field.SetValue(screen, Services);
                else if (field.FieldType == typeof(Speech) || field.FieldType == typeof(CraftPanel)) field.SetValue(screen, RuntimeHelpers.GetUninitializedObject(field.FieldType));
            }
            screen.PadDown(Menu); Assert.True(stack.Any, $"{kind.Name} has no menu for a pad"); stack.PadDown(East); Assert.False(stack.Any);
        }
    }

    /// <summary>After a failure there is no menu and nothing to go back to, only the ways on.</summary>
    [Fact]
    public void AFailureIsLeftByAnyOfItsWaysOn()
    {
        Open(); WayOn[] ways = [new("Go on", "From the last save", () => null, "a"), new("Back to the pad", "Before the launch", () => null, "b"), new("To the menu", "", () => null, "c")]; string took = "";
        IScreen page = new TroubleScreen(Services, new("you were flying", null, new(true, null), false, true), ways, way => { took += way.Key; return null; }); typeof(TroubleScreen).GetField("_frames", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, 10);
        void Draw() => Frame(() => page.DrawUi(1 / 60.0)); for (int i = 0; i < 4; i++) Draw();
        foreach (var _ in ways) { page.PadDown(new(PadButton.South)); Draw(); Draw(); page.PadDown(new(PadButton.Down)); Draw(); Draw(); } Assert.Equal("abc", took);
    }

    // ---- everything within reach -------------------------------------------

    private IEnumerable<(string Name, Func<Overlay> Make)> Panels()
    {
        var saves = new SaveStore(Path.Combine(_folder, "flights")); var careers = new CareerStore(Path.Combine(_folder, "careers"));
        foreach (var page in Enum.GetValues<SettingsOverlay.Page>()) yield return ("settings, " + page, () => new SettingsOverlay(Services) { Current = page });
        yield return ("saves", () => new SavesOverlay(saves)); yield return ("load", () => new LoadOverlay(careers, saves)); yield return ("new career", () => new NewCareerOverlay(careers)); yield return ("help", () => new HelpOverlay());
        yield return ("hangar help", () => new HangarHelpOverlay()); yield return ("mods", () => new ModsOverlay(Services)); yield return ("credits", () => new CreditsOverlay(TestWorld.Content)); yield return ("sandbox", () => new Game.Client.Screens.Start.SandboxOverlay()); yield return ("start events", () => new Game.Client.Screens.Start.StartEventsOverlay(new(TestWorld.Content, null, null)));
        yield return ("confirm", () => new ConfirmOverlay("Sure?", "It cannot be undone.", "Do it", () => { })); yield return ("unsaved", () => new UnsavedOverlay("Kestrel", () => { }, () => { }));
        yield return ("name", () => new CraftNameOverlay(CraftDesign.Empty(), "Save", (_, _) => { })); yield return ("report", () => Report(() => { })); yield return ("cut short", () => new CutShortOverlay("you were flying"));
    }

    [Theory, InlineData(1280, 800), InlineData(1600, 900)]
    public void EverythingOnAPanelCanBeWalkedTo(int width, int height)
    {
        Open(width, height); var lost = new List<string>(); int controls = 0;
        foreach (var (name, make) in Panels())
        {
            Focus.Clear(); var stack = new OverlayStack(Services); stack.Push(make()); for (int i = 0; i < 4; i++) Frame(() => stack.Draw(1 / 60.0));
            var spots = Focus.Spots.ToArray(); if (spots.Length == 0) { if (name is not ("credits" or "mods" or "saves")) lost.Add($"{name}: nothing to choose"); continue; }
            Assert.NotEqual(0u, Focus.Current); controls += spots.Length;
            foreach (var spot in spots) if (spot.Id != Focus.Current && CaptureScenes.Way(spots, Focus.Current, spot.Id) is null) lost.Add($"{name}: {spot.Name} cannot be reached from {Focus.CurrentName}");
        }
        foreach (string l in lost) output.WriteLine(l); output.WriteLine($"{controls} controls"); Assert.Empty(lost); Assert.True(controls > 100);
    }

    [Fact]
    public void ANameIsTypedWithoutAKeyboard()
    {
        Open(); string? given = null; var stack = new OverlayStack(Services); stack.Push(new CraftNameOverlay(CraftDesign.Empty(), "Save", (name, _) => given = name)); void Draw() => Frame(() => stack.Draw(1 / 60.0));
        void Press(PadButton button) { var press = new PadPress(button); if (Typing.On) Typing.PadDown(press); else stack.PadDown(press); Draw(); Draw(); }
        void Walk(string to) { for (int i = 0; i < 30 && Focus.CurrentName != to; i++) Press(CaptureScenes.Way(Focus.Spots, Focus.Current, Focus.Spots.First(s => s.Name == to).Id)!.Value); Assert.Equal(to, Focus.CurrentName); }
        for (int i = 0; i < 4; i++) Draw(); Assert.Equal("##name", Focus.CurrentName); Press(PadButton.South); Assert.True(Typing.On); Draw();
        Walk("key12"); Press(PadButton.South); Walk("key26"); Press(PadButton.South); Press(PadButton.South); Press(PadButton.West); Assert.Equal("Ej", Typing.Now);   // E, then small letters
        Press(PadButton.Start); Assert.False(Typing.On); Walk("Save"); Press(PadButton.South); Assert.Equal("Ej", given); Assert.False(stack.Any);
        // Thinking better of it leaves what was there.
        stack.Push(new CraftNameOverlay(CraftDesign.Empty() with { Name = "Kestrel" }, "Save", (name, _) => given = name)); for (int i = 0; i < 4; i++) Draw(); Walk("##name"); Press(PadButton.South); Press(PadButton.South); Press(PadButton.East);
        Assert.False(Typing.On); Assert.True(stack.Any); Walk("Save"); Press(PadButton.South); Assert.Equal("Kestrel", given);
    }

    /// <summary>The page that hands out buttons, worked with the pad it is about.</summary>
    [Fact]
    public void AButtonIsGivenAwayWithThePadItself()
    {
        Open(); var stack = new OverlayStack(Services); var page = new SettingsOverlay(Services) { Current = SettingsOverlay.Page.Pad }; stack.Push(page); Frame(() => stack.Draw(1 / 60.0)); var map = Services.Pad.Map;
        page.Give(GameAction.ToggleGear); stack.PadDown(East); Assert.True(stack.Any); Assert.Equal(new(PadButton.Down), map[GameAction.ToggleGear]);
        page.Give(GameAction.ToggleGear); stack.PadDown(Menu); Assert.Equal(new(PadButton.Down), map[GameAction.ToggleGear]); stack.PadDown(new(PadButton.South, PadLayer.Left));
        Assert.Equal((new PadChord(PadButton.South, PadLayer.Left), new PadChord(PadButton.Down)), (map[GameAction.ToggleGear], map[GameAction.DeployParachutes])); Frame(() => stack.Draw(1 / 60.0)); stack.PadDown(East); Assert.False(stack.Any);
    }

    // ---- steps -------------------------------------------------------------

    [Fact]
    public void AStepGoesToWhatIsLevelBeforeWhatIsNear()
    {
        static Focus.Spot At(uint id, float x, float y, float w = 40, float h = 20, float clip = 800) => new(id, id.ToString(), new(x, y), new(w, h), Vector2.Zero, new(clip), true, false, false);
        Focus.Spot[] spots = [At(1, 0, 0), At(2, 120, 2), At(3, 50, 30), At(4, 0, 100), At(5, 0, 60, 300, 30), At(6, 250, 65, 30, 20)];
        uint? To(uint from, PadButton way) => Focus.Toward(spots, spots.First(s => s.Id == from), way)?.Id;
        Assert.Equal(2u, To(1, PadButton.Right)); Assert.Equal(1u, To(2, PadButton.Left)); Assert.Null(To(1, PadButton.Up)); Assert.Null(To(1, PadButton.Left));
        // A button on a row is entered sideways, and going down leaves the row.
        Assert.Equal(6u, To(5, PadButton.Right)); Assert.Equal(4u, To(5, PadButton.Down)); Assert.Equal(5u, To(4, PadButton.Up));
    }

    // ---- words -------------------------------------------------------------

    /// <summary>A key by its name in a text that was written by hand. Signs, words and lone letters that no sentence has.</summary>
    [GeneratedRegex(@"(?<![\w'’{.-])(?-i:[B-HJ-Z])(?![\w'’}-])(?! flat)(?=[\s,;:).])|(?<=[\s(""])[;\[\]](?=[\s),])|full stop key|\bpress (?:the full stop|Space|Tab)\b|(?-i:\b(?:Space|Shift|Ctrl|Tab|Esc|Escape|F\d+)\b)|\b(?:click|double-click|mouse|right button|scroll|keyboard)\b", RegexOptions.IgnoreCase)]
    private static partial Regex KeyName();
    private static IEnumerable<(string Where, string Text)> Lessons()
    {
        foreach (var hint in TestWorld.Content.All<CoachHint>("hints")) yield return ("hint " + hint.Id, hint.Text);
        string missions = Path.Combine(ContentDatabase.FindShippedContent(), "core", "missions");
        foreach (string file in Directory.EnumerateFiles(missions, "act*.json")) foreach (string said in Said(JsonDocument.Parse(File.ReadAllText(file), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }).RootElement)) yield return (Path.GetFileName(file), said);
    }
    private static IEnumerable<string> Said(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Said(p.Value)), JsonValueKind.Array => e.EnumerateArray().SelectMany(Said), JsonValueKind.String when e.GetString() is { } text && text.Contains(' ') => [text], _ => [],
    };

    [Fact]
    public void NoLessonNamesAKeyThatThePadDoesNotHave()
    {
        var keys = Services.Keys; var pad = Services.Pad; int tokens = 0;
        foreach (var (where, text) in Lessons())
        {
            foreach (Match token in Regex.Matches(text, @"\{(\w+)\}"))
            {
                string name = token.Groups[1].Value; tokens++; if (KeyMap.Gestures.Keys.Any(g => g.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                Assert.True(Enum.TryParse<GameAction>(name, out var action), $"{where}: nobody knows {token.Value}"); Assert.True(pad.Map.NameOf(action).Any(PadGlyphs.Is), $"{where}: {name} has no button");
            }
            pad.InUse = true; string with = keys.Expand(text); Assert.DoesNotContain('{', with); Assert.False(KeyName().IsMatch(with), $"{where} names a key, and should say {{ActionName}}: {text}"); pad.InUse = false; Assert.DoesNotContain(keys.Expand(text), PadGlyphs.Is);
        }
        Assert.True(tokens > 50); pad.InUse = true;
        foreach (string wrong in new[] { "Press Z for full throttle.", "open the map (M)", "The planner (; on the map) knows", "let it go with Space.", "Click your orbit", "with the full stop key" }) Assert.Matches(KeyName(), wrong);
    }

    [Fact]
    public void KeysReadWellInASentence()
    {
        var keys = Services.Keys; Services.Pad.InUse = false; Assert.Equal("You are in orbit. The full stop key speeds time up, the comma key slows it down.", keys.Expand("You are in orbit. {WarpUp} speeds time up, {WarpDown} slows it down."));
        Assert.Equal("Press Z, then click your path", keys.Expand("Press {ThrottleFull}, then {click} your path")); Assert.Equal("Drag with the right button to look, or {nobody}", keys.Expand("{Look} to look, or {nobody}"));
    }
}
