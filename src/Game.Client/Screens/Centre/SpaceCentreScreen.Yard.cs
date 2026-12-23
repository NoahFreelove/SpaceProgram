using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

internal sealed partial class SpaceCentreScreen
{
    /// <summary>A figure that rolls to its new value and says by how much it moved.</summary>
    private sealed class Counter(double value)
    {
        private double _target = value, _from = value,
            _age = 10; internal double Shown { get; private set; } = value; internal double Moved { get; private set; }
        internal void Update(double now, double seconds)
        {
            if (Math.Abs(now - _target) > 1e-9)
            {
                Moved = _age < 2.5 ? Moved + now - _target : now - _target; _from = Shown; _target = now; _age = 0;
            }
            _age += seconds; double t = Math.Clamp(_age / .8, 0, 1); Shown = _from + (_target - _from) * (1 - Math.Pow(1 - t, 3));
        }
        internal float Glow => (float)Math.Clamp((3.2 - _age) / .8, 0, 1);
    }
    private readonly Counter _funds, _science, _reputation;

    /// <param name="Name">On the door.</param><param name="Tip">What one does there.</param>
    private sealed record Door(string Name, string Tip);
    private static readonly Dictionary<Place, Door> Doors = new()
    {
        [Place.Missions] = new("Mission Control", "Take on work, read briefings, make decisions"),
        [Place.Hangar] = new("Hangar", "Choose a craft and put it on the pad"),
        [Place.Research] = new("Research", "Turn measurements into new parts"),
        [Place.Crew] = new("Crew", "Meet, hire and remember people"),
        [Place.Observatory] = new("Observatory", "Craft in flight, the planets, and what the sky is doing"),
        [Place.Office] = new("Office", "Money, policy, letters and records"),
    };
    internal static string NameOf(Place place) => Doors[place].Name;

    public void DrawUi(double seconds)
    {
        var screen = ImGui.GetIO().DisplaySize; var back = Canvas.Background;
        Focus.Allowed = !Opening && _wait is null || Overlays.Any; Focus.Scope("yard"); Focus.Fallback = _room is null ? null : "door" + ((int)_room.Place + 1);
        if (_chapter is not null) { _chapter.Draw(screen, Clock); Overlays.Draw(seconds); return; }
        if (_shade > 0 && _room is not { HasScene: true })
            back.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.012f, .02f, .035f, .62f * Ease(_shade))));
        if (_cinema > 0) DrawCinema(back, screen);
        Focus.Aside = _room is not null; if (_cinema < 1) { DrawTop(screen); DrawBar(screen); } Focus.Aside = false;
        if (_opening)
        {
            float width = Math.Min(980, screen.X - 80); Speech.DrawCaption(new((screen.X - width) / 2, screen.Y - 36), width, Clock, true);
        }
        else
        if (_room is null)
        {
            if (_cinema <= 0 && _shade < .3f && !Overlays.Any) DrawDoors(back, screen);
            DrawGoals(screen);
            Speech.DrawCaption(new(Margin, screen.Y - BarHeight - Margin), Math.Min(620, screen.X * .46f), Clock);
        }
        else
        {
            // Rooms keep a readable width on very wide screens and sit in the middle.
            float width = Math.Min(screen.X - Margin * 2, WidestRoom), rise = (1 - Ease(_entered)) * 10;
            var min = Canvas.Snap(new Vector2((screen.X - width) / 2, TopHeight + Margin + rise));
            _room.Draw(min, new(width, screen.Y - TopHeight - BarHeight - Margin * 2), seconds);
        }
        if (_wait is { Sweep: false } w) DrawCalendar(screen, w);
        // Last, because a door may have been opened just now, and what the room wants in focus is meant for the room.
        if (_room is { } here) Focus.Scope("room " + here.Place);
        _toasts.Draw(Overlays.Any ? Canvas.Background : Canvas.Foreground, new(screen.X / 2, TopHeight + 14), seconds); Overlays.Draw(seconds);
    }
    private static float Ease(float t) => t * t * (3 - 2 * t);

    private void DrawCinema(Canvas back, Vector2 screen)
    {
        float bar = screen.Y * .1f * Ease(_cinema); uint black = Theme.Color(new Vector4(.008f, .012f, .02f, 1));
        back.Fill(Vector2.Zero, new(screen.X, bar), black); back.Fill(new(0, screen.Y - bar), screen, black);
    }

    // ---- the strip along the top ----------------------------------------

    private void DrawTop(Vector2 screen)
    {
        float slide = -TopHeight * Ease(_cinema); var min = new Vector2(0, slide);
        var canvas = Kit.BeginArea("centre-top", min, new(screen.X, TopHeight));
        canvas.Gradient(min, min + new Vector2(screen.X, TopHeight), new(.03f, .048f, .078f, .94f), new(.03f, .048f, .078f, .86f));
        canvas.Rule(new(0, min.Y + TopHeight - 1), screen.X, Theme.Color(Theme.Line));
        float middle = min.Y + TopHeight / 2, x = 18;
        if (Kit.Hit("menu", new(8, min.Y + 8), new(32, 32), out _, out float glow, $"Menu ({Services.Keys.Say("Esc", PadButton.Start)})", true)) Overlays.Push(new CentreMenu(this));
        Marks.Draw(canvas, Mark.Menu, new(24, middle), 8, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)), 1.8f);
        x = 54;
        x = canvas.Text(Fonts.Number, new(x, middle), Fonts.Number.Fit(Career.Title, 280), Theme.Color(Theme.Text), new(0, .5f)) + 22;
        double sun = _scene.SunAt(Career.State.TimeSeconds);
        Marks.Draw(canvas, sun > 0 ? Mark.Sun : Mark.Clock, new(x + 7, middle - 1), 8, Theme.Color(sun > 0 ? Marks.Funds : Theme.Dim), 1.3f);
        x = canvas.Text(Fonts.Body, new(x + 24, middle), $"{Career.Day(Career.State.TimeSeconds)} · {_scene.HourAt(Career.State.TimeSeconds)}",
            Theme.Color(Theme.Dim), new(0, .5f));

        float right = screen.X - 20;
        right = Figure(canvas, right, middle, Mark.Reputation, _reputation, v => Units.Count(Math.Floor(v)),
            "Reputation: how many people pick up the telephone. It raises the monthly grant and pays for policies.");
        right = Figure(canvas, right, middle, Mark.Science, _science, v => Units.Count(Math.Floor(v)),
            "Science: what we have found out. Spend it in Research.");
        right = Figure(canvas, right, middle, Mark.Funds, _funds, v => Units.Count(Math.Floor(v)),
            $"Funds, in {Career.Campaign.Content.Rules.Currency.Name}. The next grant of {Career.Money(Career.Campaign.MonthlyGrant)} comes in {Career.Calendar.Duration(Career.State.NextGrantAt - Career.State.TimeSeconds)}.");
        DrawButtons(canvas, x, right, middle);
        Kit.EndPanel();
    }

    private static float Figure(Canvas canvas, float right, float middle, Mark mark, Counter counter, Func<double, string> format, string tip)
    {
        string text = format(counter.Shown + 1e-6);
        float width = Math.Max(Fonts.Number.Width(text), 34) + 28, x = right - width;
        Kit.Hit(mark.ToString(), new(x - 8, middle - 18), new(width + 16, 36), out _, out _, tip, true);
        ImGui.SetMouseCursor(ImGuiMouseCursor.Arrow);
        Marks.Draw(canvas, mark, new(x + 9, middle), 8.5f, Theme.Color(Marks.ColorOf(mark)), 1.4f);
        canvas.Text(Fonts.Number, new(right, middle), text, Theme.Color(Theme.Text), new(1, .5f));
        if (counter.Glow > 0 && Math.Abs(counter.Moved) >= .5)
        {
            string moved = (counter.Moved > 0 ? "+" : "−") + Units.Count(Math.Round(Math.Abs(counter.Moved)));
            Canvas.Foreground.TextOver(Fonts.Strong, new(right, middle + 36), moved,
                Theme.Color(counter.Moved > 0 ? Theme.Good : Theme.Warning, counter.Glow), new(1, .5f));
        }
        return x - 30;
    }

    // ---- the bar along the bottom ---------------------------------------

    private void DrawBar(Vector2 screen)
    {
        float slide = BarHeight * Ease(_cinema); var min = new Vector2(0, screen.Y - BarHeight + slide);
        var canvas = Kit.BeginArea("centre-bar", min, new(screen.X, BarHeight));
        canvas.Gradient(min, min + new Vector2(screen.X, BarHeight), new(.03f, .048f, .078f, .86f), new(.022f, .036f, .06f, .96f));
        canvas.Rule(min, screen.X, Theme.Color(Theme.Line));
        const float timeWidth = 262; float cell = Math.Min(158, (screen.X - timeWidth - 60) / 6), x = 14; int key = 1;
        foreach (var (place, door) in Doors)
        {
            bool here = _room?.Place == place;
            if (Kit.Hit("door" + key, new(x, min.Y + 6), new(cell - 6, BarHeight - 12), out _, out float glow, door.Tip))
            {
                if (here) GoOutside(); else Open(place);
            }
            float on = Kit.Ease(ImGui.GetItemID() ^ 0x5bd1e995, here); var a = new Vector2(x, min.Y + 6);
            var b = a + new Vector2(cell - 6, BarHeight - 12);
            if (glow > 0 || on > 0) canvas.Fill(a, b, Theme.Color(Theme.Raised, Math.Max(glow * .8f, on)), 5);
            if (on > 0) canvas.Fill(new(a.X + 12, min.Y), new(b.X - 12, min.Y + 2), Theme.Color(Theme.Accent, on));
            var ink = Theme.Mix(Theme.Mix(Theme.Dim, Theme.Text, glow), Theme.Text, on); bool wide = cell > 128;
            Marks.Draw(canvas, Marks.Of(place), new(x + 24, min.Y + BarHeight / 2), 10, Theme.Color(Theme.Mix(ink, Theme.Accent, on)), 1.5f);
            int waiting = Attention(place); bool alone = waiting == 0 && Focus.Shown;
            canvas.Text(Fonts.Strong, new(x + 43, min.Y + BarHeight / 2 - (alone ? 0 : 7)), Fonts.Strong.Fit(door.Name, cell - 52), Theme.Color(ink), new(0, .5f));
            if (!alone) canvas.Text(Fonts.Small, new(x + 43, min.Y + BarHeight / 2 + 11), waiting > 0 ? wide ? Noun(place, waiting) : waiting.ToString()
                : $"Key {key}", Theme.Color(waiting > 0 ? Theme.Accent : Theme.Faint), new(0, .5f));
            x += cell; key++;
        }
        float left = screen.X - timeWidth;
        canvas.Fill(new(left, min.Y + 14), new(left + 1, min.Y + BarHeight - 14), Theme.Color(Theme.Line));
        left += 16;
        if (_room is null)
        {
            ImGui.SetCursorScreenPos(new(left, min.Y + 13));
            if (Kit.Button("Until morning", new(136, 36), enabled: _wait is null, tip: $"Let time pass until the sun is up ({Services.Keys.Say("M", PadButton.North)})"))
                WaitUntil(NextMorning);
            ImGui.SetCursorScreenPos(new(left + 144, min.Y + 13));
            if (Kit.Button("Wait…", new(86, 36), enabled: _wait is null, tip: Focus.Shown ? "Let more time pass" : "Let more time pass (T)")) Overlays.Push(new WaitOverlay(this));
        }
        else
        {
            ImGui.SetCursorScreenPos(new(left, min.Y + 13)); if (Kit.Button("Step outside", new(230, 36), tip: $"Back to the yard ({Services.Keys.Say("Esc", PadButton.East)})")) GoOutside();
        }
        Kit.EndPanel();
    }

    /// <summary>How many things in a place want looking at.</summary>
    internal int Attention(Place place)
    {
        var c = Career.Campaign;
        return place switch
        {
            Place.Missions => c.ActiveMissions.Count(m => m.Choices.Count > 0)
            + c.AvailableMissions.Count(m => m.Kind == MissionKind.Story || Career.IsNew("offer." + m.Id)),
            Place.Research => c.Content.Tech.Values.Count(t => c.StatusOf(t) == TechStatus.Affordable), Place.Office => (c.CanRequestRelief ? 1 : 0)
            + c.Facilities.Count(f => f.Status == FacilityStatus.Available && Career.IsNew("works." + f.Definition.Id)),
            Place.Observatory => News.Of(Career).Count(n => Career.IsNew("news." + n.Id)),
            Place.Crew => c.Candidates.Count(p => Career.IsNew("candidate." + p.Id) && p.HireCost <= c.State.Funds), _ => 0,
        };
    }
    private static string Noun(Place place, int n) =>
        place switch { Place.Missions => $"{n} new", Place.Research => n == 1 ? "1 drawing" : $"{n} drawings",
        Place.Crew => $"{n} to meet", Place.Observatory => "News", _ => "To look at" };

    // ---- outdoors -------------------------------------------------------

    /// <summary>A sign over each building, and the buildings themselves as buttons. The bar below has the names already, so a sign only says its own when somebody looks at it.</summary>
    private void DrawDoors(Canvas back, Vector2 screen)
    {
        var mouse = ImGui.GetIO().MousePos; bool free = !ImGui.GetIO().WantCaptureMouse && _wait is null;
        var signs = new List<(Place Place, Vector2 Foot, Vector2 Min, Vector2 Size, Vector2[][] Hulls)>();
        foreach (var (place, boxes) in CentreScene.Buildings)
        {
            var hulls = boxes.Select(Hull).OfType<Vector2[]>().ToArray();
            if (hulls.Length == 0) continue;
            var box = boxes[0];
            if (!_scene.TryProject(box.Centre with { Y = box.Height + 4 }, out var foot)) continue;
            if (foot.X < 30 || foot.X > screen.X - 30 || foot.Y < TopHeight || foot.Y > screen.Y - BarHeight) continue;
            var size = new Vector2(32, 28);
            var at = foot - new Vector2(size.X / 2, 54);
            // The note about what to do next hangs over the view; a sign beside it leans out from under it.
            if (at.X < _noteEnd.X + 10 && at.Y < _noteEnd.Y + 6) at.X = _noteEnd.X + 10;
            signs.Add((place, foot, at, size, hulls));
        }
        // Signs that would cover one another are stacked, the nearer building's lower.
        signs.Sort((a, b) => b.Foot.Y.CompareTo(a.Foot.Y));
        for (int i = 0; i < signs.Count; i++) for (int again = 0; again < 6; again++) for (int k = 0; k < i; k++)
        {
            var a = signs[i]; var b = signs[k];
            if (a.Min.X < b.Min.X + b.Size.X + 8 && b.Min.X < a.Min.X + a.Size.X + 8 && a.Min.Y < b.Min.Y + b.Size.Y + 6
                && b.Min.Y < a.Min.Y + a.Size.Y + 6)
                signs[i] = a with { Min = a.Min with { Y = b.Min.Y - a.Size.Y - 6 } };
        }

        Place? hovered = Pointed; if (free && hovered is null) foreach (var s in signs) if (Kit.Inside(mouse, s.Min, s.Min + s.Size)) { hovered = s.Place; break; }
        if (free && hovered is null) foreach (var s in signs) if (s.Hulls.Any(h => Within(h, mouse))) { hovered = s.Place; break; }
        foreach (var s in signs.OrderBy(s => s.Place == hovered))
        {
            bool hot = hovered == s.Place; float glow = Kit.Ease(ImGui.GetID("sign" + s.Place), hot), named = Services.Settings.Instruments == HowMuch.Full ? 1 : glow, across = MathF.Round(s.Size.X + Fonts.Strong.Width(Doors[s.Place].Name) * named + 14 * named); int waiting = Attention(s.Place);
            if (glow > 0) foreach (var hull in s.Hulls)
            {
                back.FillConvex(hull, Theme.Color(Theme.Accent, .1f * glow)); back.Path(hull, Theme.Color(Theme.Accent, .85f * glow), 1.6f, true);
            }
            var min = Canvas.Snap(s.Min - new Vector2((across - s.Size.X) / 2, glow * 2)); var max = min + s.Size with { X = across };
            back.Line(new(Math.Clamp(s.Foot.X, min.X + 12, max.X - 12), max.Y), s.Foot, Theme.Color(Theme.Mix(Theme.Text, Theme.Accent, glow), .55f));
            back.Disc(s.Foot, 2.4f, Theme.Color(Theme.Mix(Theme.Text, Theme.Accent, glow)));
            Kit.Glass(back, min, max, 1, 6);
            if (glow > 0) back.Outline(min, max, Theme.Color(Theme.Accent, glow), 6);
            Marks.Draw(back, Marks.Of(s.Place), min + new Vector2(16, 14), 8, Theme.Color(Theme.Mix(Theme.Text, Theme.Accent, glow)), 1.4f);
            if (named > .6f) back.Text(Fonts.Strong, min + new Vector2(32, 14), Doors[s.Place].Name, Theme.Color(Theme.Text, (named - .6f) / .4f), new(0, .5f));
            if (waiting > 0)
            {
                var c = new Vector2(max.X - 1, min.Y + 1); back.Disc(c, 8.5f, Theme.Color(Theme.Accent));
                back.Text(Fonts.Label, c, waiting.ToString(), Theme.Color(new Vector4(.09f, .06f, .03f, 1)), new(.5f, .5f));
            }
        }
        if (hovered is not { } target || Focus.On) return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { Services.Audio.PlayUi(UiSound.Confirm); Open(target); }
    }

    /// <summary>Outline of a building's box on the screen, or null when part of it is behind the camera.</summary>
    private Vector2[]? Hull((Vector3 Centre, Vector2 Half, float Height) box)
    {
        var points = new List<Vector2>(8);
        for (int i = 0; i < 8; i++)
        {
            if (!_scene.TryProject(box.Centre
                + new Vector3((i & 1) == 0 ? -box.Half.X : box.Half.X, (i & 2) == 0 ? -1 : box.Height, (i & 4) == 0 ? -box.Half.Y : box.Half.Y),
                out var p))
                return null;
            points.Add(p);
        }
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y)); var hull = new List<Vector2>();
        static float Turn(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        foreach (int pass in (ReadOnlySpan<int>)[0, 1])
        {
            int start = hull.Count;
            foreach (var p in pass == 0 ? points : Enumerable.Reverse(points))
            {
                while (hull.Count >= start + 2 && Turn(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return [.. hull];
    }
    private static bool Within(Vector2[] hull, Vector2 p)
    {
        for (int i = 0; i < hull.Length; i++)
        {
            Vector2 a = hull[i], b = hull[(i + 1) % hull.Length]; if ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X) < 0) return false;
        }
        return true;
    }

    // ---- what to do next ------------------------------------------------

    private Vector2 _noteEnd;
    private void DrawGoals(Vector2 screen)
    {
        _noteEnd = default;
        if (_cinema > .2f || _wait is not null) return;
        var goals = Goals.Of(Career.Campaign); var first = goals[0];
        float width = Math.Min(400, screen.X * .32f), inner = width - 104;
        var color = Ink.Hex(Career.Campaign.Content.Characters.GetValueOrDefault(first.Speaker)?.Color ?? "#E3B565");
        var title = Fonts.Number.Wrap(first.Text, inner).Take(2).ToArray();
        var detail = Fonts.Small.Wrap(first.Detail, inner).Take(5).ToArray();
        float height = Math.Max(104, 34 + title.Length * 24 + detail.Length * 17 + 48);
        int more = Math.Min(3, goals.Count - 1); var min = new Vector2(Margin, TopHeight + Margin);
        var canvas = Kit.BeginPanel("goal", min, new(width, height + (more > 0 ? 14 + more * 30 : 0)));
        _noteEnd = min + new Vector2(width, height + (more > 0 ? 14 + more * 30 : 0));
        canvas.Fill(min, min + new Vector2(3, height), Theme.Color(color), 1.5f);
        Portrait.Draw(canvas, min + new Vector2(16, 16), 58, first.Speaker, new(Expression.Calm, Clock));
        float x = min.X + 90, y = min.Y + 16;
        canvas.Label(new(x, y), "Next", Theme.Color(color)); y += 17;
        foreach (string l in title) { canvas.Text(Fonts.Number, new(x, y), l, Theme.Color(Theme.Text)); y += 24; }
        y += 2;
        foreach (string l in detail) { canvas.Text(Fonts.Small, new(x, y), l, Theme.Color(Theme.Dim)); y += 17; }
        ImGui.SetCursorScreenPos(new(x, min.Y + height - 42)); if (Kit.Button(first.Action, new(0, 30), ButtonKind.Primary)) Follow(first);
        if (more > 0) canvas.Rule(new(min.X + 16, min.Y + height + 2), width - 32, Theme.Color(Theme.Line)); y = min.Y + height + 8;
        foreach (var goal in goals.Skip(1).Take(more))
        {
            if (Kit.Hit("goal" + y, new(min.X + 8, y), new(width - 16, 28), out _, out float glow, goal.Detail)) Follow(goal);
            if (glow > 0) canvas.Fill(new(min.X + 8, y), new(min.X + width - 8, y + 28), Theme.Color(Theme.Raised, glow * .8f), 4);
            Marks.Draw(canvas, goal.Place is { } p ? Marks.Of(p) : Mark.Clock, new(min.X + 26, y + 14), 7,
                Theme.Color(Theme.Mix(Theme.Faint, Theme.Accent, glow)), 1.3f);
            canvas.Text(Fonts.Body, new(min.X + 44, y + 14), Fonts.Body.Fit(goal.Text, width - 60),
                Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)), new(0, .5f));
            y += 30;
        }
        Kit.EndPanel();
    }
    private void Follow(Goal goal) { if (goal.Place is { } place) Open(place, goal.Mission); else Overlays.Push(new WaitOverlay(this)); }

    /// <summary>A long wait: the days go by on a card, because a strobing sky is unkind to the eyes.</summary>
    private void DrawCalendar(Vector2 screen, Wait w)
    {
        float fade = (float)Math.Clamp(Math.Min(w.Age / .3, (w.RealSeconds - w.Age) / .3), 0, 1);
        var canvas = Canvas.Foreground;
        canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.012f, .02f, .035f, .5f * fade)));
        var t = Career.Calendar.Split(Career.State.TimeSeconds);
        var size = new Vector2(230, 200); var min = Canvas.Snap((screen - size) / 2); var max = min + size;
        float o = fade;
        canvas.Fill(min + new Vector2(4, 6), max + new Vector2(4, 6), Theme.Color(new Vector4(0, 0, 0, .3f * o)), 3);
        canvas.Fill(min, max, Theme.Color(Paper.Sheet, o), 3);
        canvas.Fill(min, new(max.X, min.Y + 46), Theme.Color(Paper.Red, o), 3);
        canvas.Text(Fonts.Number, new(min.X + size.X / 2, min.Y + 23), $"Year {t.Years + 1}", Theme.Color(Paper.Sheet, o), new(.5f, .5f));
        canvas.Text(Fonts.Title, new(min.X + size.X / 2, min.Y + 112), (t.Days + 1).ToString(), Theme.Color(Paper.Ink, o), new(.5f, .5f));
        canvas.Label(new(min.X + size.X / 2, min.Y + 172), "Day", Theme.Color(Paper.Faded, o), new(.5f, .5f));
    }
}
