using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Pads;
using Game.Client.Ui;
using Silk.NET.Input;

namespace Game.Client.Screens.Centre;

// The centre with a pad: shoulders turn the pages of a room, triggers go from room to room, and the left button moves a conversation on.
internal sealed partial class SpaceCentreScreen
{
    public void PadDown(PadPress press)
    {
        if (Overlays.PadDown(press)) return; bool fresh = press is { Repeat: false, Stick: false, Tap: false }; var button = press.Button;
        if (_chapter is not null)
        {
            if (fresh && button is PadButton.South or PadButton.West or PadButton.Right) _chapter.Next(); else if (fresh && button is PadButton.East or PadButton.Start) _chapter.Skip();
            return;
        }
        if (fresh && Speech.Current is not null && (button == PadButton.West || _opening && button == PadButton.South)) { Speech.Next(); return; }
        if (_opening) { if (fresh && button is PadButton.East or PadButton.Start) Speech.SkipAll(); return; }
        if (_wait is not null) { if (fresh && button is PadButton.East or PadButton.South) Interrupt(null); return; }
        if (Focus.Take(press) || !fresh) return;
        switch (button)
        {
            case PadButton.LeftTrigger: Pass(-1); break;
            case PadButton.RightTrigger: Pass(1); break;
            case PadButton.Back: Overlays.Push(new LogOverlay(Career)); break;
            case PadButton.North when _room is null: WaitUntil(NextMorning); break;
            case PadButton.Start: Overlays.Push(new CentreMenu(this)); break;
            case PadButton.East: KeyDown(Key.Escape); break;
        }
    }
    /// <summary>To the next door along the corridor.</summary>
    private void Pass(int by)
    {
        int n = Doors.Count, at = _room is { } room ? (int)room.Place : by > 0 ? -1 : n; Open((Place)((at + by + n) % n)); Services.Audio.PlayUi(UiSound.Click);
    }

    /// <summary>The place whose door in the bar below is in focus, so that the building itself can be shown.</summary>
    private static Place? Pointed => Focus.On && Focus.CurrentName is { } name && name.StartsWith("door", StringComparison.Ordinal) ? (Place)(name[4] - '1') : null;

    /// <summary>What the buttons do, in the free part of the strip along the top.</summary>
    private void DrawButtons(Canvas canvas, float left, float right, float middle)
    {
        if (!Focus.On || Overlays.Any) return; var all = new List<(string, string)>();
        if (_room is not null) all.Add((PadGlyphs.Of(PadButton.East), "Outside")); all.Add((PadGlyphs.Of(PadButton.LeftTrigger) + PadGlyphs.Of(PadButton.RightTrigger), "Rooms"));
        if (Focus.CanScroll) all.Add((PadGlyphs.View(StickWay.Along), "Scroll")); if (_room is null) all.Add((PadGlyphs.Of(PadButton.North), "Until morning"));
        all.Add((PadGlyphs.Of(PadButton.Back), "What was said")); while (all.Count > 0 && PadBar.Width(all) > right - left - 30) all.RemoveAt(all.Count - 1);
        if (all.Count > 0) PadBar.Draw(canvas, new((left + right) / 2, middle), all, glass: false);
    }
}
