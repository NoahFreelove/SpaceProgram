using System;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Scripts;
using Silk.NET.Input;
using Xunit;

namespace Game.Tests;

/// <summary>The computer of the craft as a player meets it: a page behind a key, and otherwise as little as possible.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class ComputerPageTests : IDisposable
{
    private readonly ScreenProbe _probe = new(); private readonly FlightScreen _screen;
    public ComputerPageTests() { ScreenProbe.KeepAwayFromRealSaves(); Clear(); _screen = new(_probe.Services, TestWorld.Flight()); }
    public void Dispose() { _screen.Dispose(); _probe.Dispose(); Clear(); }
    private static void Clear() { Assert.StartsWith(Path.GetTempPath(), UserPaths.Programs); if (Directory.Exists(UserPaths.Programs)) Directory.Delete(UserPaths.Programs, true); }
    private static void Put(string file, string text) { Directory.CreateDirectory(UserPaths.Programs); File.WriteAllText(Path.Combine(UserPaths.Programs, file), text); }
    private void Open() { _screen.KeyDown(Key.F6); _probe.Frame(_screen, 20); }
    private void Fly(int ticks) { for (int i = 0; i < ticks; i++) { _screen.FixedTick(); if (i % 10 == 0) _probe.Frame(_screen); } _probe.Frame(_screen, 3); }
    private bool Says(string part) => _probe.Said.Any(s => s.Contains(part, StringComparison.Ordinal));

    [Fact]
    public void AProgramIsStartedFliesAndGivesWayToAHand()
    {
        _probe.Frame(_screen, 20); Assert.False(Says("Ascent to orbit")); Open(); Assert.True(Says("Ascent to orbit")); Assert.True(Says("Landing without air"));
        // The last button of that name is the landing, and here is air.
        Assert.True(_probe.Click(_screen, "Start")); Fly(20); Assert.Equal("Landing without air", _screen.Session.Computer.Scripts.Single().Program.Name); Assert.True(Says("Terra has air")); Assert.True(Says("Finished")); Assert.Null(_screen.Session.Computer.Pilot);
        _screen.Session.Computer.Start(ScriptLibrary.Programs(TestWorld.Content).First(p => p.Id == "ascent")); Fly(100);
        Assert.Equal("Ascent to orbit", _screen.Session.Computer.Pilot?.Program.Name); Assert.True(Says("Flying the craft")); _screen.KeyDown(Key.F6); Fly(200); Assert.False(Says("Flying the craft")); Assert.True(Says("Ascent to orbit"));
        _screen.Session.Controls.Throttle *= .5; Fly(60); Assert.Null(_screen.Session.Computer.Pilot); Assert.True(Says("You have the controls")); Open(); Assert.True(Says("It waits")); Assert.True(_probe.Click(_screen, "Go on")); Fly(20); Assert.NotNull(_screen.Session.Computer.Pilot);
        Assert.True(_probe.Click(_screen, "Stop")); Fly(5); Assert.Null(_screen.Session.Computer.Pilot); Assert.True(Says("Stopped"));
    }

    /// <summary>Written, tried, corrected and tried again, without leaving the flight.</summary>
    [Fact]
    public void AFileIsReadAgainAtEveryStart()
    {
        Open(); Assert.False(Says("mine")); Put("mine.lua", "-- My own.\nprint(flight.altitde + 1)"); Assert.True(_probe.Click(_screen, "Look again")); _probe.Frame(_screen, 3); Assert.True(Says("My own."));
        void Start() { var own = _screen.Session.Computer; _screen.Hud.OpenProgram(_screen.Session, "mine.lua"); Fly(20); Assert.Single(own.Scripts); }
        Start(); Assert.True(Says("line 2")); Assert.True(Says("print(flight.altitde + 1)")); Put("mine.lua", "-- My own.\nprint('all is well')"); Start(); Assert.True(Says("all is well")); Assert.False(Says("altitde + 1")); Assert.True(Says("Finished"));
    }

    /// <summary>A script begins to speak in the first tick, before anything has been drawn. It used to be talking to nobody.</summary>
    [Fact]
    public void WhatIsSaidInTheFirstTickIsHeardAlsoAfterLoading()
    {
        ScriptProgram Talk(string text) => ScriptProgram.Own("talk.lua", _ => $"say('varga', '{text}') wait(100)");
        _screen.Session.Computer.Start(Talk("Nobody lit it.")); _screen.FixedTick(); _probe.Frame(_screen, 90); Assert.True(Says("Nobody lit it.")); Assert.True(Says("Tomasz Varga"));
        var before = _screen.Session; _screen.Resume(FlightSession.Load(TestWorld.Content, before.Save())); _screen.Session.Computer.Start(Talk("Still not lit.")); _screen.FixedTick(); _probe.Frame(_screen, 90); Assert.True(Says("Still not lit."));
    }

    /// <summary>It can have the name of one that the player knows. The two never share a line, and pressing Start on one's own takes the other away.</summary>
    [Fact]
    public void AStrangersProgramHasALineOfItsOwn()
    {
        string save; { var there = Game.Core.Content.ContentDatabase.LoadDefault(); var s = new FlightSession(there, TestWorld.World, TestWorld.Launcher(), LaunchKind.Pad); s.Computer.Start(ScriptProgram.Own("mine.lua", _ => "while true do print('theirs') ship.throttle(0.3) wait(1) end")); for (int i = 0; i < 60; i++) s.Tick(); save = s.Save(); }
        Put("mine.lua", "-- My own.\nwhile true do print('ours') wait(1) end"); _screen.Resume(FlightSession.Load(TestWorld.Content, save)); Fly(60); Assert.True(Says("mine came with this save. It waits")); RunningScript One() => Assert.Single(_screen.Session.Computer.Scripts);
        Open(); Assert.True(Says("Came with this save. Do you know it?")); Assert.True(Says("My own.")); Assert.Equal(2, One().Lines.Count); Fly(100); Assert.Equal(2, One().Lines.Count);
        // The last one on the page is theirs.
        Assert.True(_probe.Click(_screen, "Start")); Fly(100); Assert.InRange(One().Lines.Count, 3, 5); Assert.False(Says("Came with this save")); Assert.True(Says("theirs")); Assert.NotNull(_screen.Session.Computer.Pilot);
        _screen.Resume(FlightSession.Load(TestWorld.Content, save)); Fly(60); Assert.False(Says("came with this save.")); _screen.Hud.OpenProgram(_screen.Session, "mine.lua"); Fly(20); Assert.Equal(["ours"], One().Lines);
    }
}
