using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>Pads without a pad: what the window library would report is put in by hand.</summary>
public class PadTests
{
    private sealed class Table : IPadSource
    {
        internal readonly Dictionary<int, PadReading> Pads = []; internal readonly List<string> Odd = [];
        public void Read(List<PadReading> pads, List<string> strangers) { pads.AddRange(Pads.Values); strangers.AddRange(Odd); }
        internal void Plug(int slot, string name = "Pad") => Pads[slot] = new(slot, name, 0, default, default, 0, 0);
        internal void Press(int slot, params PadButton[] buttons)
        { uint bits = 0; foreach (var b in buttons) bits |= PadReading.Bit(b); Pads[slot] = Pads[slot] with { Buttons = bits }; }
    }
    private static (Table Table, PadDeck Deck) Desk(params int[] slots)
    { var table = new Table(); foreach (int s in slots) table.Plug(s); var deck = new PadDeck(table); deck.Poll(); return (table, deck); }
    private static List<PadEvent> Events(PadDeck deck) { deck.Poll(); var all = new List<PadEvent>(); while (deck.Next(out var e)) all.Add(e); return all; }

    [Fact]
    public void AButtonGoesDownOnceAndUpOnce()
    {
        var (table, deck) = Desk(0); table.Press(0, PadButton.South);
        Assert.Equal([new PadEvent(PadButton.South, true)], Events(deck)); Assert.Empty(Events(deck)); Assert.True(deck.Held(PadButton.South));
        table.Press(0); Assert.Equal([new PadEvent(PadButton.South, false)], Events(deck)); Assert.False(deck.Held(PadButton.South));
    }

    [Fact]
    public void WhatWasHeldWhilePluggingInDoesNotCountUntilItIsPressedAgain()
    {
        var table = new Table(); var deck = new PadDeck(table); table.Plug(0); table.Press(0, PadButton.South);
        table.Pads[0] = table.Pads[0] with { Left = new(1, 0) };
        Assert.Empty(Events(deck)); Assert.Empty(Events(deck)); Assert.False(deck.Held(PadButton.South)); Assert.Equal(default, deck.LeftStick);
        table.Press(0); Events(deck); table.Press(0, PadButton.South); Assert.Single(Events(deck));
    }

    [Theory] [InlineData(.5f)] [InlineData(1f)]
    public void ATriggerThatStartsHalfWayDoesNotOpenTheThrottle(float start)
    {
        var table = new Table(); var deck = new PadDeck(table); table.Pads[0] = new(0, "Pad", 0, default, default, 0, start);
        deck.Poll(); table.Press(0, PadButton.West); Events(deck); Assert.Equal(0, deck.RightTrigger); Assert.False(deck.Held(PadButton.RightTrigger));
        table.Pads[0] = table.Pads[0] with { RightTrigger = 0 }; Events(deck); table.Pads[0] = table.Pads[0] with { RightTrigger = .8f };
        Assert.Contains(new PadEvent(PadButton.RightTrigger, true), Events(deck)); Assert.Equal(.8f, deck.RightTrigger);
    }

    [Fact]
    public void ATriggerThatTremblesIsPulledOnce()
    {
        var (table, deck) = Desk(0); int pulls = 0;
        foreach (float at in new[] { .3f, .52f, .48f, .53f, .45f, .6f, .36f, .55f, .1f })
        { table.Pads[0] = table.Pads[0] with { LeftTrigger = at }; foreach (var e in Events(deck)) if (e.Down) pulls++; }
        Assert.Equal(1, pulls);
    }

    [Fact]
    public void PullingThePlugLetsGoOfEverything()
    {
        var (table, deck) = Desk(0); var said = new List<(string, bool)>(); deck.Changed += (name, here) => said.Add((name, here));
        table.Press(0, PadButton.South, PadButton.LeftBumper); table.Pads[0] = table.Pads[0] with { Left = new(0, 1) }; Events(deck);
        Assert.Equal(1, deck.LeftStick.Y); table.Pads.Clear();
        Assert.Equal([new PadEvent(PadButton.South, false), new PadEvent(PadButton.LeftBumper, false)], Events(deck));
        Assert.True(deck.Lost); Assert.False(deck.Connected); Assert.False(deck.Held(PadButton.South)); Assert.Equal(default, deck.LeftStick); Assert.Equal([("Pad", false)], said);
        table.Plug(0); Events(deck); table.Press(0, PadButton.East); Assert.Single(Events(deck)); Assert.False(deck.Lost);
    }

    [Fact]
    public void TheLastOfTwoPadsToBeTouchedCounts()
    {
        var (table, deck) = Desk(0, 1); table.Press(0, PadButton.South); Events(deck); table.Press(0); Events(deck);
        // A worn stick on the one that lies on the shelf does not fly along.
        table.Pads[1] = table.Pads[1] with { Left = new(.2f, 0) }; Events(deck); Assert.Equal(default, deck.LeftStick);
        table.Press(1, PadButton.West); Assert.Equal([new PadEvent(PadButton.West, true)], Events(deck)); Assert.Equal(.2f, deck.LeftStick.X);
        // While one is held the other has to wait.
        table.Press(0, PadButton.South); Assert.Empty(Events(deck)); Assert.True(deck.Held(PadButton.West));
        table.Press(0); table.Press(1); Events(deck); table.Press(0, PadButton.South); Assert.Equal([new PadEvent(PadButton.South, true)], Events(deck));
    }

    [Fact]
    public void AnotherPadInTheSameSocketIsAnotherPad()
    {
        var (table, deck) = Desk(0); var said = new List<(string, bool)>(); deck.Changed += (name, here) => said.Add((name, here));
        table.Press(0, PadButton.South); Events(deck); table.Pads[0] = new(0, "Other", PadReading.Bit(PadButton.South), default, default, 0, 0);
        Assert.Equal([new PadEvent(PadButton.South, false)], Events(deck)); Assert.Equal([("Pad", false), ("Other", true)], said); Assert.False(deck.Held(PadButton.South));
    }

    [Fact]
    public void NothingIsHeardInTheBackgroundAndNothingHeldOnTheWayBackCounts()
    {
        var (table, deck) = Desk(0); table.Press(0, PadButton.South); Events(deck); deck.Listening = false;
        Assert.Equal([new PadEvent(PadButton.South, false)], Events(deck)); table.Press(0, PadButton.East); Assert.Empty(Events(deck));
        deck.Listening = true; Assert.Empty(Events(deck)); table.Press(0); Events(deck); table.Press(0, PadButton.East); Assert.Single(Events(deck));
    }

    [Fact]
    public void ADeviceOfUnknownLayoutIsNamedAndOtherwiseLeftAlone()
    {
        var (table, deck) = Desk(); table.Odd.Add("Flight yoke 3000"); Assert.Empty(Events(deck));
        Assert.Equal(["Flight yoke 3000"], deck.Strangers); Assert.False(deck.Connected); Assert.False(deck.Lost);
    }

    [Fact]
    public void AStickIsQuietInTheMiddleAndFullAtTheRim()
    {
        Assert.Equal(default, PadFeel.Stick(new(.09f, .09f), .14f, 1.6f)); Assert.Equal(default, PadFeel.Stick(new(float.NaN, 1), .14f, 1.6f));
        Assert.Equal(1, PadFeel.Stick(new(0, .97f), .14f, 1.6f).Y, 5); Assert.Equal(1, PadFeel.Stick(Vector2.Normalize(new(1, 1)), .14f, 1.6f).Length(), 5);
        // No step where the dead zone ends, and never backwards on the way out.
        Assert.InRange(PadFeel.Stick(new(.145f, 0), .14f, 1.6f).X, 0, .01f); float last = 0;
        for (float x = 0; x <= 1.2f; x += .01f) { float now = PadFeel.Stick(new(x, 0), .14f, 1.6f).X; Assert.InRange(now, last, 1); last = now; }
        // The direction is the thumb's, also where the curve bends.
        var aim = PadFeel.Stick(new(.3f, .6f), .14f, 1.6f); Assert.Equal(2, aim.Y / aim.X, 4);
    }

    [Fact]
    public void ATriggerAtRestIsZeroAndPulledIsOne()
    { Assert.Equal(0, PadFeel.Trigger(.05f, 1)); Assert.Equal(1, PadFeel.Trigger(.97f, 1.4f)); Assert.InRange(PadFeel.Trigger(.5f, 1.4f), .2f, .5f); Assert.Equal(0, PadFeel.Trigger(float.NaN, 1)); }
}
