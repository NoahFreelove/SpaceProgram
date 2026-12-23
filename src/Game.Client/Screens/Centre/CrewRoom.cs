using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>Crew quarters: who works here, who would like to, and the corridor nobody hurries through.</summary>
internal sealed class CrewRoom(SpaceCentreScreen centre) : Room(centre)
{
    private const float ListWidth = 318;
    private int _tab; private string? _selected; private double _age;
    internal override Place Place => Place.Crew;
    internal override string Host => "rendell";
    internal override string Mood => _tab == 2 ? "deep" : "meridian";
    internal override void Update(double seconds) => _age += seconds;
    /// <summary>Whoever comes because there is somebody new to meet finds them, not the people already here.</summary>
    internal void Greet() { if (Centre.Attention(Place) > 0) Show(1); }
    internal void Show(int tab) { if (_tab == tab) return; _tab = tab; _selected = null; _age = 0; }

    internal static string TradeOf(CrewRole role) => role switch { CrewRole.Pilot => "Pilot", CrewRole.Engineer => "Engineer", _ => "Scientist" };
    /// <summary>Continues "Cass Rendell ...".</summary>
    internal static string StatusOf(Career career, CrewMember c) => c.Status switch
    {
        CrewStatus.Ready => "is ready", CrewStatus.Flying => $"is flying {c.Vessel}",
        CrewStatus.Injured => $"is in the infirmary, {career.Calendar.Duration(Math.Max(0, c.ReadyAt - career.State.TimeSeconds))} to go",
        CrewStatus.Away => career.State.Vessels.GetValueOrDefault(c.Vessel ?? "") is { } v
        ? $"is {(v.Landed ? "on" : "around")} {v.Body}, aboard {c.Vessel}" : "is away", _ => "is remembered",
    };
    private static Vector4 ColorOf(CrewStatus status) =>
        status switch { CrewStatus.Ready => Theme.Good, CrewStatus.Injured => Theme.Warning, _ => Theme.Orbit };
    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        if (_tab == 2) { DrawWall(min, size); return; }
        (min, size) = WithHost(min, size); int left = Math.Min((int)size.X, (int)ListWidth);
        DrawList(min, new(left, size.Y)); min.X += left + Gap; size.X -= left + Gap;
        if (_tab == 0 && (Campaign.Roster.FirstOrDefault(c => c.Id == _selected) ?? Campaign.Roster.FirstOrDefault()) is { } member)
            DrawFile(min, size, member);
        else if (_tab == 1 && (Campaign.Candidates.FirstOrDefault(c => c.Id == _selected) ?? Campaign.Candidates.FirstOrDefault()) is { } person)
            DrawApplication(min, size, person);
        else { var canvas = Kit.BeginPanel("nobody", min, size); Empty(canvas, min, size, "Nobody at the moment."); Kit.EndPanel(); }
    }

    private int TabBar(Canvas canvas, Vector2 min) =>
        Tabs(canvas, min, [("Roster", Campaign.Roster.Count), ("Applicants", Campaign.Candidates.Count), ("The Wall", 0)], _tab);

    private void DrawList(Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginPanel("people", min, size); int tab = TabBar(canvas, min + new Vector2(4, 4));
        canvas.Rule(new(min.X, min.Y + 40), size.X, Theme.Color(Theme.Line)); const float row = 74;
        float width = size.X - 24;
        var origin = BeginScroll("list" + _tab, min + new Vector2(8, 48), size - new Vector2(12, 56)); var list = Canvas.Window; int n = 0;
        void Card(string id, string face, string name, CrewRole role, string line, Vector4 color, float dim = 1)
        {
            var a = origin + new Vector2(0, n++ * (row + 4)); var b = a + new Vector2(width, row);
            bool on = (_selected ?? (_tab == 0 ? Campaign.Roster.FirstOrDefault()?.Id : Campaign.Candidates.FirstOrDefault()?.Id)) == id;
            if (Kit.Pick("who" + id, a, new(width, row), out float glow)) { _selected = id; Career.MarkSeen("candidate." + id); }
            list.Fill(a, b, Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Mix(new(.075f, .108f, .158f, .7f), new(.12f, .17f, .235f, 1), glow)), 4);
            if (on) list.Outline(a, b, Theme.Color(Theme.Accent, .5f), 4);
            Portrait.Draw(list, a + new Vector2(7, 7), row - 14, face, new(Expression.Calm, Centre.Clock), dim, role);
            float x = a.X + row + 6;
            list.Text(Fonts.Strong, new(x, a.Y + 21), Fonts.Strong.Fit(name, b.X - x - 10), Theme.Color(Theme.Text), new(0, .5f));
            list.Text(Fonts.Small, new(x, a.Y + 39), TradeOf(role), Theme.Color(Theme.Dim), new(0, .5f));
            list.Text(Fonts.Small, new(x, a.Y + 56), Fonts.Small.Fit(line, b.X - x - 10), Theme.Color(color), new(0, .5f));
        }
        if (_tab == 0)
            foreach (var c in Campaign.Roster)
                Card(c.Id, c.Character ?? c.Id, c.Name, c.Role, Capital(StatusOf(Career, c)[3..]), ColorOf(c.Status), c.Status == CrewStatus.Ready
                    ? 1 : .7f);
        else
            foreach (var p in Campaign.Candidates)
                Card(p.Id, p.Character ?? p.Id, p.Name, p.Role, Career.Money(p.HireCost), p.HireCost > Campaign.State.Funds ? Theme.Warning
                    : Marks.Funds);
        EndScroll(origin, n * (row + 4)); Kit.EndPanel(); if (tab != _tab) Show(tab);
    }

    // ---- files ----------------------------------------------------------

    private (Canvas Canvas, float X, float Y, float Width) Sheet(string id, Vector2 min, Vector2 size, string head, string face, string name,
        CrewRole role, int level, string bio, Expression mood)
    {
        var area = Kit.BeginArea(id, min, size); Paper.Leaf(area, min, min + size - new Vector2(4, 0));
        float pad = size.X > 620 ? 34 : 22, x = min.X + pad, width = size.X - pad * 2 - 4, y = min.Y + 24;
        area.Label(new(x, y), head, Theme.Color(Paper.Faded)); y += 20;
        area.Rule(new(x, y), width, Theme.Color(Paper.Rule)); y += 20; float photo = Math.Min(150, width * .32f);
        area.Fill(new Vector2(x - 4, y - 4) + new Vector2(3, 4), new Vector2(x + photo + 4, y + photo + 4) + new Vector2(3, 4),
            Theme.Color(new Vector4(0, 0, 0, .18f)));
        area.Fill(new(x - 4, y - 4), new(x + photo + 4, y + photo + 4), Theme.Color(new Vector4(.98f, .97f, .94f, 1)));
        Portrait.Draw(area, new(x, y), photo, face, new(mood, Centre.Clock), 1, role);
        area.Line(new(x + photo * .5f, y - 14), new(x + photo * .5f, y + 14), Theme.Color(new Vector4(.55f, .56f, .58f, 1)), 3);
        area.Line(new(x + photo * .5f + 6, y - 9), new(x + photo * .5f + 6, y + 18), Theme.Color(new Vector4(.7f, .71f, .73f, 1)), 2);
        float tx = x + photo + 26, tw = width - photo - 26, ty = y;
        foreach (string l in Fonts.Big.Wrap(name, tw)) { area.Text(Fonts.Big, new(tx, ty), l, Theme.Color(Paper.Ink)); ty += 36; }
        area.Text(Fonts.Strong, new(tx, ty), TradeOf(role), Theme.Color(Paper.Blue));
        float sx = tx + Fonts.Strong.Width(TradeOf(role)) + 16;
        for (int i = 0; i < 5; i++) Marks.Star(area, new(sx + i * 15, ty + 5), 6, Theme.Color(i < level ? Paper.Amber : Paper.Rule), 1.1f, i < level);
        ty = Paper.Write(area, Fonts.Body, new(tx, ty + 24), tw, bio, Paper.Ink, 21);
        y = Math.Max(y + photo + 24, ty + 14); area.Rule(new(x, y), width, Theme.Color(Paper.Rule));
        return (area, x, y + 18, width);
    }

    private void DrawFile(Vector2 min, Vector2 size, CrewMember c)
    {
        var (area, x, y, width) =
            Sheet("file", min, size, "Personnel file", c.Character ?? c.Id, c.Name, c.Role, c.Level, c.Bio, c.Status == CrewStatus.Injured
            ? Expression.Worried : Expression.Calm);
        void Fact(float at, string label, string value)
        {
            area.Text(Fonts.Small, new(at, y), label, Theme.Color(Paper.Faded));
            area.Text(Fonts.Number, new(at, y + 18), value, Theme.Color(Paper.Ink));
        }
        float cell = width / 3; Fact(x, "Flights", c.Flights.ToString());
        Fact(x + cell, "Time in the seat", c.SecondsFlown > 0 ? Career.Calendar.Duration(c.SecondsFlown) : "None yet");
        double next = c.Level < 5 ? CrewMember.ExperienceFor(c.Level + 1) : 0;
        Fact(x + cell * 2, c.Level < 5 ? "Until the next star" : "Stars", c.Level < 5 ? Units.Count(Math.Ceiling(next - c.Experience))
            : "All of them");
        y += 56;
        area.Label(new(x, y), "Good for", Theme.Color(Paper.Faded));
        y = Paper.Write(area, Fonts.Body, new(x, y + 20), width, Campaign.PerkOf(c.Role, c.Level), Paper.Ink, 21) + 10;
        area.Label(new(x, y), "At the moment", Theme.Color(Paper.Faded));
        y = Paper.Write(area, Fonts.Body, new(x, y + 20), width, $"{c.Name.Split(' ')[0]} {StatusOf(Career, c)}.", c.Status == CrewStatus.Injured
            ? Paper.Red : Paper.Ink, 21) + 10;
        var deeds = c.Bodies.Select(Deed).OfType<string>().ToArray();
        if (deeds.Length > 0)
        {
            area.Label(new(x, y), "Sewn on the jacket", Theme.Color(Paper.Faded)); y += 24; float bx = x;
            foreach (string d in deeds)
            {
                float w = Fonts.Small.Width(d) + 22;
                if (bx + w > x + width) { bx = x; y += 32; }
                if (y > min.Y + size.Y - 30) break;
                area.Fill(new(bx, y - 5), new(bx + w, y + 19), Theme.Color(Paper.Blue), 12);
                area.Outline(new(bx + 2, y - 3), new(bx + w - 2, y + 17), Theme.Color(Paper.Sheet, .6f), 10);
                area.Text(Fonts.Small, new(bx + 11, y + 7), d, Theme.Color(Paper.Sheet), new(0, .5f)); bx += w + 8;
            }
            y += 38;
        }
        var log = Campaign.State.Log.Where(e => e.Crew.Contains(c.Id)).Reverse().ToArray();
        if (log.Length > 0 && y + 44 < min.Y + size.Y - 20)
        {
            area.Label(new(x, y), "Has flown", Theme.Color(Paper.Faded)); y += 22;
            foreach (var e in log)
            {
                if (y + 22 > min.Y + size.Y - 16) break;
                area.Text(Fonts.Body, new(x, y), Career.Day(e.LaunchedAt), Theme.Color(Paper.Faded));
                area.Text(Fonts.Strong, new(x + 150, y), Fonts.Strong.Fit(e.Vessel, 170), Theme.Color(Paper.Ink));
                area.Text(Fonts.Body, new(x + 330, y), Fonts.Body.Fit(OfficeRoom.Fate(e), width - 330), Theme.Color(Paper.Ink));
                y += 22;
            }
        }
        Kit.EndPanel();
    }
    /// <summary>What the campaign credits somebody with, in words for a badge.</summary>
    private static string? Deed(string key) =>
        key == "space" ? "Out of the air"
        : key.Split(':') is [var what, var body]
        ? what switch { "orbit" => $"Orbited {body}", "reach" => $"Been to {body}", "land" => $"Stood on {body}", _ => null } : null;

    private void DrawApplication(Vector2 min, Vector2 size, CrewDefinition p)
    {
        const float foot = 54; Career.MarkSeen("candidate." + p.Id);
        var (area, x, y, width) =
            Sheet("application", min, size - new Vector2(0, foot), "Application for employment", p.Character ?? p.Id, p.Name, p.Role, p.Level,
            p.Bio, Expression.Pleased);
        area.Label(new(x, y), "Would be good for", Theme.Color(Paper.Faded));
        y = Paper.Write(area, Fonts.Body, new(x, y + 20), width, Campaign.PerkOf(p.Role, p.Level), Paper.Ink, 21) + 10;
        area.Label(new(x, y), "Training, a suit and a locker", Theme.Color(Paper.Faded));
        area.Text(Fonts.Number, new(x, y + 20), Career.Money(p.HireCost), Theme.Color(Paper.Ink)); Kit.EndPanel();
        var bar = Kit.BeginArea("hire", min + new Vector2(0, size.Y - foot + 14), new(size.X, foot - 14));
        ImGui.SetCursorScreenPos(min + new Vector2(size.X - 194, size.Y - foot + 14));
        bool can = p.HireCost <= Campaign.State.Funds;
        if (Kit.Button($"Hire {p.Name.Split(' ')[0]}", new(190, 38), ButtonKind.Primary, can, can ? null
            : $"{Career.Money(p.HireCost - Campaign.State.Funds)} short") && Centre.Do($"Hired {p.Name}", () => Campaign.Hire(p.Id)))
        {
            _tab = 0; _selected = p.Id;
        }
        Kit.EndPanel();
    }

    // ---- the corridor ---------------------------------------------------

    /// <summary>A white wall and a row of brass hooks. Nothing here moves, counts or can be bought.</summary>
    private void DrawWall(Vector2 min, Vector2 size)
    {
        var area = Kit.BeginArea("wall", min, size); var max = min + size;
        float o = (float)Math.Clamp(_age / .9, 0, 1), dado = max.Y - size.Y * .2f;
        area.Gradient(min, new(max.X, dado), new(.83f, .82f, .78f, 1), new(.7f, .69f, .65f, 1), 2);
        area.Gradient(new(min.X, dado), max, new(.4f, .43f, .42f, 1), new(.29f, .32f, .32f, 1));
        area.Fill(new(min.X, dado - 4), new(max.X, dado), Theme.Color(new Vector4(.55f, .56f, .53f, 1)));
        for (float x = min.X + 90; x < max.X; x += 230) area.Fill(new(x, min.Y), new(x + 1, dado - 4), Theme.Color(new Vector4(0, 0, 0, .05f)));
        var story = Campaign.Compose("wall"); var lost = Campaign.Memorial;
        float rail = min.Y + Math.Max(74, size.Y * .16f);
        area.Gradient(new(min.X, rail - 9), new(max.X, rail + 9), new(.36f, .24f, .15f, 1), new(.26f, .165f, .1f, 1));
        area.Fill(new(min.X, rail + 9), new(max.X, rail + 14), Theme.Color(new Vector4(0, 0, 0, .1f)));
        const float card = 176; int hooks = Math.Max(1, (int)((size.X - 40) / (card + 20)));
        float start = min.X + (size.X - hooks * (card + 20)) / 2 + (card + 20) / 2;
        int first = Math.Max(0, lost.Count - hooks); CrewMember? near = null;
        float frame = Math.Min(card - 28, (dado - rail) * .44f);
        for (int i = 0; i < hooks; i++)
        {
            float x = start + i * (card + 20); if (first + i < lost.Count)
            {
                var c = lost[first + i]; float top = rail + 34; var a = new Vector2(x - frame / 2 - 9, top);
                var b = a + new Vector2(frame + 18, frame + 18);
                area.Path([new(x, rail + 4), new(a.X + 16, top), new(b.X - 16, top)], Theme.Color(new Vector4(.45f, .38f, .22f, o)), 1.2f, true);
                area.Fill(a + new Vector2(4, 6), b + new Vector2(4, 6), Theme.Color(new Vector4(0, 0, 0, .16f * o)));
                area.Fill(a, b, Theme.Color(new Vector4(.2f, .13f, .085f, o)));
                area.Fill(a + new Vector2(5), b - new Vector2(5), Theme.Color(new Vector4(.93f, .91f, .85f, o)));
                Portrait.Draw(area, a + new Vector2(9), frame, c.Character ?? c.Id, default, o, c.Role, faded: true);
                if (Kit.Look("lost" + c.Id, a, b - a)) near = c;
                float y = b.Y + 14;
                area.Gradient(new(x - card / 2, y), new(x + card / 2, y + 42), new(.78f, .64f, .34f, o), new(.62f, .48f, .24f, o), 2);
                var ink = Theme.Color(new Vector4(.2f, .13f, .05f, o));
                area.Text(Fonts.Strong, new(x, y + 14), Fonts.Strong.Fit(c.Name, card - 12), ink, new(.5f, .5f));
                area.Text(Fonts.Small, new(x, y + 30), Career.Day(c.LostAt ?? 0), ink, new(.5f, .5f));
            }
            Hook(area, new(x, rail));
        }
        // The words belonging to whoever is being looked at, or to the corridor itself.
        near ??= lost.Count == 1 ? lost[0] : null; var words = Theme.Color(new Vector4(.2f, .2f, .19f, o));
        if (lost.Count == 0)
        {
            var lines = Fonts.Number.Wrap(story.Paragraphs[0].Text, Math.Min(620, size.X - 80));
            float y = (rail + dado) / 2 - lines.Count * 14;
            foreach (string l in lines) { area.Text(Fonts.Number, new(min.X + size.X / 2, y), l, words, new(.5f, 0)); y += 29; }
        }
        else
        {
            string text = near?.Epitaph is { Length: > 0 } e ? e : story.Paragraphs.Count > 0 ? story.Paragraphs[0].Text : "";
            var pale = Theme.Color(new Vector4(.93f, .92f, .88f, o));
            var lines = Fonts.Number.Wrap(text, Math.Min(760, size.X - 260));
            float y = (dado + max.Y) / 2 - lines.Count * 13;
            foreach (string l in lines) { area.Text(Fonts.Number, new(min.X + size.X / 2, y), l, pale, new(.5f, 0)); y += 27; }
        }
        var bar = min + new Vector2(14, 12);
        float w = Fonts.Strong.Width("Roster") + Fonts.Strong.Width("Applicants") + Fonts.Strong.Width("The Wall") + 130;
        Kit.Glass(area, bar, bar + new Vector2(w + (Focus.On ? 38 : 0), 40), .95f, 4); int tab = TabBar(area, bar + new Vector2(4, 2));
        Kit.EndPanel();
        if (tab != _tab) Show(tab);
    }
    private static void Hook(Canvas canvas, Vector2 at)
    {
        uint brass = Theme.Color(new Vector4(.84f, .68f, .33f, 1)), dark = Theme.Color(new Vector4(.5f, .37f, .15f, 1));
        canvas.Disc(at, 6.5f, dark); canvas.Disc(at + new Vector2(-.6f, -.8f), 5.6f, brass);
        canvas.Path([at + new Vector2(0, 4), at + new Vector2(0, 14), at + new Vector2(3, 18), at + new Vector2(8, 18), at + new Vector2(11, 13)],
            dark, 4);
        canvas.Path([at + new Vector2(-.5f, 3), at + new Vector2(-.5f, 13.5f), at + new Vector2(2.6f, 17.2f), at + new Vector2(7.6f, 17.2f),
            at + new Vector2(10.4f, 12.6f)], brass, 2.4f);
        canvas.Disc(at + new Vector2(-1.8f, -2), 1.5f, Theme.Color(new Vector4(1, .95f, .75f, 1)));
    }
}
