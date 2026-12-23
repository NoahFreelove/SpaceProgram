using System;
using System.Numerics;
using Engine.Platform;
using Game.Client.Flight;
using Game.Client.Pads;
using Game.Client.Screens;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>What the buttons do in one place, with or without a shoulder held.</summary>
internal enum PadPage { Cockpit, CockpitLeft, CockpitRight, Map, Hangar, HangarLeft, Menus }

/// <summary>A drawing of a pad with every button named. It follows the bindings, so it is also the page to print out in one's head.</summary>
internal static class PadPicture
{
    internal const float Height = 300;
    private const float Row = 28;
    private static readonly (PadButton? Button, Vector2 At)[] LeftSide =
        [(PadButton.LeftTrigger, new(-104, -98)), (PadButton.LeftBumper, new(-104, -74)), (null, new(-94, -20)), (PadButton.LeftStick, new(-94, -20)), (PadButton.Up, new(-46, 12)), (PadButton.Left, new(-60, 24)), (PadButton.Right, new(-32, 24)), (PadButton.Down, new(-46, 38))];
    private static readonly (PadButton? Button, Vector2 At)[] RightSide =
        [(PadButton.RightTrigger, new(104, -98)), (PadButton.RightBumper, new(104, -74)), (PadButton.North, new(94, -40)), (PadButton.West, new(75, -20)), (PadButton.East, new(113, -20)), (PadButton.South, new(94, 0)), (null, new(46, 24)), (PadButton.RightStick, new(46, 24))];
    // The right half, from the middle of the upper edge to the middle of the lower one.
    private static readonly Vector2[] Half = [new(0, -58), new(60, -60), new(112, -62), new(146, -44), new(166, 6), new(182, 66), new(172, 100), new(146, 96), new(118, 62), new(86, 54), new(40, 58), new(0, 58)];
    private static Vector2[]? _rim;

    internal static string Name(PadPage page) => page switch
    {
        PadPage.Cockpit => "Cockpit", PadPage.CockpitLeft => PadGlyphs.Of(PadButton.LeftBumper) + " held", PadPage.CockpitRight => PadGlyphs.Of(PadButton.RightBumper) + " held", PadPage.Map => "Map",
        PadPage.Hangar => "Hangar", PadPage.HangarLeft => PadGlyphs.Of(PadButton.LeftBumper) + " there", _ => "Menus",
    };

    internal static void Draw(Canvas canvas, Vector2 min, float width, PadInput pad, PadPage page)
    {
        var middle = Canvas.Snap(min + new Vector2(width / 2, 152)); Span<Vector2> rim = stackalloc Vector2[Rim.Length]; for (int i = 0; i < rim.Length; i++) rim[i] = middle + Rim[i];
        uint line = Theme.Color(new Vector4(.4f, .5f, .62f, 1)), faint = Theme.Color(Theme.Line);
        foreach (float side in stackalloc float[] { -1, 1 })
        {
            Lump(canvas, middle + new Vector2(side * 104, -96), new(56, 26), page is PadPage.Cockpit or PadPage.Map or PadPage.Hangar, line); bool held = page is PadPage.CockpitLeft or PadPage.HangarLeft && side < 0 || page == PadPage.CockpitRight && side > 0;
            Lump(canvas, middle + new Vector2(side * 104, -72), new(76, 18), held, line);
        }
        canvas.FillShape(rim, Theme.Color(new Vector4(.085f, .122f, .18f, 1))); canvas.Path(rim, line, 1.6f, true);
        Well(canvas, middle + new Vector2(-94, -20), 23, line); Well(canvas, middle + new Vector2(46, 24), 23, line);
        canvas.Text(Fonts.Big, middle + new Vector2(-46, 24), PadGlyphs.Pad(), line, new(.5f, .5f));
        foreach (var at in stackalloc Vector2[] { new(94, -40), new(94, 0), new(75, -20), new(113, -20) }) { canvas.Disc(middle + at, 8.5f, Theme.Color(new Vector4(.13f, .18f, .25f, 1))); canvas.Ring(middle + at, 8.5f, line, 1.4f); }
        foreach (float x in stackalloc float[] { -20, 20 }) { var at = middle + new Vector2(x, -34); canvas.Fill(at - new Vector2(8, 4.5f), at + new Vector2(8, 4.5f), Theme.Color(new Vector4(.13f, .18f, .25f, 1)), 4.5f); canvas.Outline(at - new Vector2(8, 4.5f), at + new Vector2(8, 4.5f), line, 4.5f, 1.2f); }
        Column(LeftSide, -1); Column(RightSide, 1);
        var low = new[] { (PadButton.Back, Does(pad, page, PadButton.Back)), (PadButton.Start, Does(pad, page, PadButton.Start)) }; var named = Array.FindAll(low, l => l.Item2.Length > 0);
        PadBar.Draw(canvas, new(middle.X, min.Y + Height - 12), Array.ConvertAll(named, l => (PadGlyphs.Of(l.Item1), l.Item2)), glass: false);

        void Column((PadButton? Button, Vector2 At)[] side, float sign)
        {
            float y = min.Y + 24;
            foreach (var (button, at) in side)
            {
                string does = button is { } b ? Does(pad, page, b) : Moves(pad, page, sign < 0); float x = middle.X + sign * 226; var spot = middle + at;
                if (does.Length > 0)
                {
                    string mark = button is { } own ? PadGlyphs.Of(own) : sign < 0 != PadGlyphs.Swapped ? PadGlyphs.Main() : PadGlyphs.View(); var elbow = new Vector2(middle.X + sign * 198, y);
                    canvas.Line(new(x - sign * 8, y), elbow, faint, 1); canvas.Line(elbow, spot, faint, 1); canvas.Disc(spot, 2.4f, Theme.Color(Theme.Accent, .9f));
                    float wide = Fonts.Body.Width(mark); canvas.Text(Fonts.Body, new(x + sign * wide / 2, y), mark, Theme.Color(Theme.Text), new(.5f, .5f));
                    canvas.Text(Fonts.Small, new(x + sign * (Math.Max(wide, 28) + 8), y), does, Theme.Color(Theme.Text), new(sign < 0 ? 1 : 0, .5f));
                }
                y += Row;
            }
        }
    }

    /// <summary>Pages with one picture each, turned with the shoulders, and below it what a picture cannot say.</summary>
    internal static void DrawPages(PadInput pad, Canvas canvas, Vector2 min, Vector2 size, PadPage[] pages, ref int now)
    {
        ImGui.SetCursorScreenPos(min); now = Kit.Segmented("pad-page", Array.ConvertAll(pages, Name), Math.Min(now, pages.Length - 1), size.X, 34, true); Draw(canvas, min + new Vector2(0, 56), size.X, pad, pages[now]);
        float y = min.Y + 56 + Height + 22; canvas.Rule(new(min.X, y), size.X, Theme.Color(Theme.Line)); y += 24;
        foreach (string note in Notes(pad, pages[now]))
        {
            canvas.Disc(new(min.X + 6, y), 2.5f, Theme.Color(Theme.Accent)); foreach (string line in Fonts.Body.Wrap(note, size.X - 24)) { canvas.Text(Fonts.Body, new(min.X + 20, y), line, Theme.Color(Theme.Text), new(0, .5f)); y += 22; }
            y += 6;
        }
    }
    private static string[] Notes(PadInput pad, PadPage page)
    {
        string Of(GameAction a) => pad.Map.NameOf(a); string S(PadButton b) => PadGlyphs.Of(b);
        return page switch
        {
            PadPage.Cockpit => ["The throttle stays where the triggers leave it.", $"Hold {Of(GameAction.Stage)} until the ring closes. Letting go earlier does nothing, so that a slip of the thumb drops no rocket.",
                $"{S(PadButton.Back)} takes the thumbs off the craft and onto the switches; {S(PadButton.East)} goes back to flying.", $"{Of(GameAction.FineControl)} makes everything gentler, for docking and landing."],
            PadPage.CockpitLeft => ["Hold the shoulder and press the other button. After a moment the screen shows what each one does.", $"{Of(GameAction.ThrottleFull)} and {Of(GameAction.ThrottleCut)} open and close the throttle at once."],
            PadPage.CockpitRight => ["The nose goes to the heading and stays on it. The same button again just holds still.", $"With a port as the target {S(PadButton.East)} faces it. The stick then slides the craft sideways, and the triggers push it forward and back.",
                $"The thrusters have to be on for that: {Of(GameAction.ToggleRcs)}."],
            PadPage.Map => ["The stick pushes a pointer, which slides onto whatever is near when it is let go of.", $"Put it on the orbit and press {S(PadButton.South)} to place a burn. Hold {S(PadButton.South)} on a handle and push the stick to pull it, or change it by notches with {PadGlyphs.Pad(StickWay.Along)}.",
                $"{Of(GameAction.PlanTrip)} plans a whole trip and leads through it."],
            PadPage.Hangar => [$"{PadGlyphs.Pad()} walks over the shelf, the lists and the craft itself, part by part.", "With a part in the hand it goes from one place where the part fits to the next. The stick moves the hand freely, for everything in between.",
                $"{S(PadButton.RightBumper)}+{S(PadButton.South)} on a part opens its menu, and {S(PadButton.RightBumper)}+{S(PadButton.Start)} rolls the craft out.", $"In the list of stages {S(PadButton.South)} picks a part or a stage up, {PadGlyphs.Pad(StickWay.Along)} carries it and {S(PadButton.South)} puts it down."],
            PadPage.HangarLeft => ["Hold the shoulder and press the other button.", $"{Of(GameAction.HangarTurnLeft)} {Of(GameAction.HangarTurnRight)} move what is being attached around its tank, {Of(GameAction.HangarRaise)} {Of(GameAction.HangarLower)} along it."],
            _ => [$"{S(PadButton.East)} always goes one step back.", $"Where something has to be typed, {S(PadButton.South)} opens a keyboard on the screen."],
        };
    }

    /// <summary>What a stick does, the left one or the right one.</summary>
    private static string Moves(PadInput pad, PadPage page, bool left)
    {
        bool main = left != PadGlyphs.Swapped, roll = pad.RollFirst;
        return page switch
        {
            PadPage.Cockpit => main ? roll ? "Pitch and roll" : "Pitch and turn" : "Look around", PadPage.CockpitLeft => main ? roll ? "Pitch and turn" : "Pitch and roll" : "Zoom", PadPage.CockpitRight => main ? "Slide sideways" : "Look around",
            PadPage.Map => main ? "Pointer" : "Turn the map", PadPage.Hangar => main ? "Move the hand" : "Look around", PadPage.HangarLeft => main ? "" : "Move the view", _ => main ? "Move" : "Scroll",
        };
    }
    /// <summary>What a button does. Empty when it does nothing there.</summary>
    internal static string Does(PadInput pad, PadPage page, PadButton button)
    {
        var (place, layer) = page switch
        {
            PadPage.Cockpit => (PadPlace.Cockpit, PadLayer.None), PadPage.CockpitLeft => (PadPlace.Cockpit, PadLayer.Left), PadPage.CockpitRight => (PadPlace.Cockpit, PadLayer.Right),
            PadPage.Map => (PadPlace.Map, PadLayer.None), PadPage.HangarLeft => (PadPlace.Hangar, PadLayer.Left), _ => (PadPlace.Hangar, PadLayer.None),
        };
        if (page != PadPage.Menus && Array.Find(FlightScreen.Headings, h => h.Button == button) is { Mode: not Game.Core.Flight.SasMode.Off } heading && page == PadPage.CockpitRight) return FlightHud.Title(heading.Mode);
        if (page != PadPage.Menus && pad.Map.ActionFor(new(button, layer), place) is { } info) return info.Hold ? PadLegend.Short(info.Action) + " (hold)" : PadLegend.Short(info.Action);
        return (page, button) switch
        {
            (PadPage.Cockpit or PadPage.Map, PadButton.RightTrigger) => "Throttle up", (PadPage.Cockpit or PadPage.Map, PadButton.LeftTrigger) => "Throttle down",
            (PadPage.Cockpit or PadPage.Map, PadButton.LeftBumper) => "Hold for the craft", (PadPage.Cockpit or PadPage.Map, PadButton.RightBumper) => "Hold for headings",
            (PadPage.Cockpit, PadButton.East) => "Back, stop hurrying", (PadPage.Cockpit, PadButton.Back) => "Instruments", (PadPage.Cockpit or PadPage.Map or PadPage.Hangar, PadButton.Start) => "Menu",
            (PadPage.CockpitRight, PadButton.RightTrigger) => "Push forward", (PadPage.CockpitRight, PadButton.LeftTrigger) => "Push back",
            (PadPage.Map, PadButton.South) => "Choose, pull", (PadPage.Map, PadButton.East) => "Cockpit", (PadPage.Map, PadButton.Up) => "Closer", (PadPage.Map, PadButton.Down) => "Further", (PadPage.Map, PadButton.Back) => "Panels",
            (PadPage.Hangar, PadButton.RightTrigger) => "Closer", (PadPage.Hangar, PadButton.LeftTrigger) => "Further", (PadPage.Hangar, PadButton.LeftBumper) => "Shelf before", (PadPage.Hangar, PadButton.RightBumper) => "Next shelf",
            (PadPage.Hangar, PadButton.South) => "Take, attach", (PadPage.Hangar, PadButton.East) => "Let go, back", (PadPage.Hangar, PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right) => "Next place",
            (PadPage.HangarLeft, PadButton.South) => "Copy, keep one",
            (PadPage.Menus, PadButton.South) => "Choose", (PadPage.Menus, PadButton.East) => "Back", (PadPage.Menus, PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right) => "Move",
            (PadPage.Menus, PadButton.LeftBumper) => "Page before", (PadPage.Menus, PadButton.RightBumper) => "Next page", (PadPage.Menus, PadButton.LeftTrigger) => "Room before", (PadPage.Menus, PadButton.RightTrigger) => "Next room",
            (PadPage.Menus, PadButton.West) => "Go on listening", (PadPage.Menus, PadButton.North) => "Until morning", (PadPage.Menus, PadButton.Back) => "What was said", (PadPage.Menus, PadButton.Start) => "Menu",
            _ => "",
        };
    }

    private static void Lump(Canvas canvas, Vector2 at, Vector2 size, bool lit, uint line)
    { canvas.Fill(at - size / 2, at + size / 2, Theme.Color(lit ? new Vector4(.36f, .25f, .1f, 1) : new Vector4(.1f, .145f, .21f, 1)), 8); canvas.Outline(at - size / 2, at + size / 2, lit ? Theme.Color(Theme.Accent) : line, 8, 1.4f); }
    private static void Well(Canvas canvas, Vector2 at, float radius, uint line)
    { canvas.Disc(at, radius, Theme.Color(new Vector4(.045f, .068f, .105f, 1))); canvas.Ring(at, radius, line, 1.4f); canvas.Disc(at, radius * .66f, Theme.Color(new Vector4(.14f, .195f, .27f, 1))); canvas.Ring(at, radius * .66f, line, 1.2f); }

    /// <summary>The outline as a soft curve through its corners.</summary>
    private static Vector2[] Rim
    {
        get
        {
            if (_rim is not null) return _rim;
            var corners = new Vector2[Half.Length * 2 - 2]; for (int i = 0; i < Half.Length; i++) { corners[i] = Half[i]; if (i > 0 && i < Half.Length - 1) corners[^i] = new(-Half[i].X, Half[i].Y); }
            const int steps = 6; var rim = new Vector2[corners.Length * steps]; int n = corners.Length;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = corners[(i + n - 1) % n], b = corners[i], c = corners[(i + 1) % n], d = corners[(i + 2) % n];
                for (int k = 0; k < steps; k++) { float t = k / (float)steps; rim[i * steps + k] = .5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t); }
            }
            return _rim = rim;
        }
    }
}
