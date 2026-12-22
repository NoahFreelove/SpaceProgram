using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Vehicles;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>The hangar office: drawings of everything that could be flown, and the way to the assembly floor.</summary>
internal sealed class HangarRoom : Room
{
    private const float ListWidth = 318;
    /// <param name="Craft">Null when it cannot be built; then <paramref name="Problem"/> says why.</param>
    private sealed record Sketch(CraftDesign Design, CraftLoadout? Craft, string Origin, string? Problem);
    private readonly List<Sketch> _sketches = []; private string? _selected; private FlightPlan? _plan; private string _planned = "";
    internal override Place Place => Place.Hangar;
    internal override string Host => "varga";
    internal override string Mood => "hangar";

    internal HangarRoom(SpaceCentreScreen centre) : base(centre) => Collect();

    private void Collect()
    {
        _sketches.Clear(); if (Career.Journal.LastCraft is { } last) Add(last, "Flown last");
        foreach (var design in PartCatalog.StockCrafts(Services.Content))
            if (_sketches.All(s => s.Design.Name != design.Name)) Add(design, "Varga's drawer");
        void Add(CraftDesign design, string origin)
        {
            try { _sketches.Add(new(design, Services.Parts.Build(design), origin, null)); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { _sketches.Add(new(design, null, origin, ex.Message)); }
        }
    }
    private PartDefinition[] Missing(Sketch s) =>
        s.Craft is null ? [] : s.Craft.Parts.Select(p => p.Definition).DistinctBy(d => d.Id).Where(d => !Campaign.IsPartAvailable(d.Id)).ToArray();
    private FlightPlan Plan(Sketch s)
    {
        string key = $"{s.Design.Name}/{Campaign.State.Tech.Count}/{Campaign.State.Funds}/{Campaign.State.Active.Count}";
        if (_plan is not null && key == _planned) return _plan;
        _planned = key; return _plan = Campaign.PlanFlight(new(s.Craft!, Campaign.UnusedName(s.Design.Name)));
    }

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        (min, size) = WithHost(min, size);
        var order = _sketches.OrderBy(s => s.Craft is null || Missing(s).Length > 0).ToArray();
        var chosen = order.FirstOrDefault(s => s.Design.Id + s.Origin == _selected) ?? order.FirstOrDefault();
        DrawShelf(min, new(ListWidth, size.Y), order, chosen);
        min.X += ListWidth + Gap; size.X -= ListWidth + Gap;
        if (chosen is null)
        {
            var canvas = Kit.BeginPanel("sheet", min, size); Empty(canvas, min, size, "There are no drawings yet."); Kit.EndPanel(); return;
        }
        DrawSheet(min, size, chosen);
    }

    private void DrawShelf(Vector2 min, Vector2 size, Sketch[] order, Sketch? chosen)
    {
        var canvas = Kit.BeginPanel("shelf", min, size, "Drawings"); const float row = 78;
        var origin = BeginScroll("sketches", min + new Vector2(8, 44), size - new Vector2(12, 52));
        var list = Canvas.Window; float width = size.X - 24;
        for (int i = 0; i < order.Length; i++)
        {
            var s = order[i]; bool ready = s.Craft is not null && Missing(s).Length == 0, on = s == chosen;
            var a = origin + new Vector2(0, i * (row + 4)); var b = a + new Vector2(width, row);
            if (Kit.Hit("sketch" + i, a, new(width, row), out _, out float glow)) _selected = s.Design.Id + s.Origin;
            list.Fill(a, b, Theme.Color(on ? new(.09f, .2f, .34f, 1) : Theme.Mix(new(.07f, .125f, .2f, .75f), new(.09f, .17f, .28f, 1), glow)), 4);
            if (on) list.Outline(a, b, Theme.Color(Blueprint.Line, .55f), 4);
            if (s.Craft is not null)
                CraftDrawing.Of(s.Craft)
                    .Draw(list, a + new Vector2(10, 7), a + new Vector2(62, row - 7), ready ? Blueprint.Line : Blueprint.Dim with { W = .4f }, 1,
                    .12f);
            float x = a.X + 74;
            list.Text(Fonts.Strong, new(x, a.Y + 24), Fonts.Strong.Fit(s.Design.Name, b.X - x - 10), Theme.Color(ready ? Theme.Text : Theme.Dim),
                new(0, .5f));
            list.Text(Fonts.Small, new(x, a.Y + 42), s.Origin, Theme.Color(Theme.Dim), new(0, .5f));
            if (ready)
                Marks.Amount(list, new(x, a.Y + 60), Mark.Funds, Units.Count(Campaign.CostOf(s.Craft!)),
                    Campaign.CostOf(s.Craft!) > Campaign.State.Funds ? Theme.Warning : Theme.Text, Fonts.Small);
            else
            {
                Marks.Draw(list, Mark.Lock, new(x + 6, a.Y + 59), 5.5f, Theme.Color(Theme.Faint), 1.2f);
                list.Text(Fonts.Small, new(x + 18, a.Y + 60), s.Craft is null ? "Cannot be read" : "Needs new parts", Theme.Color(Theme.Faint),
                    new(0, .5f));
            }
        }
        EndScroll(origin, order.Length * (row + 4)); Kit.EndPanel();
    }

    private void DrawSheet(Vector2 min, Vector2 size, Sketch s)
    {
        const float foot = 54; var area = Kit.BeginArea("sheet", min, size);
        var max = min + new Vector2(size.X - 4, size.Y - foot); Blueprint.Sheet(area, min, max);
        float side = Math.Clamp(size.X * .4f, 240, 330), x = min.X + 30; var missing = Missing(s);
        area.Label(new(x, min.Y + 28), "Meridian Space Programme · Drawing office", Theme.Color(Blueprint.Dim));
        area.Text(Fonts.Big, new(x, min.Y + 50), Fonts.Big.Fit(s.Design.Name, size.X - side - 80), Theme.Color(Blueprint.Line));
        float y = min.Y + 98, width = size.X - side - 74;
        foreach (string l in Fonts.Body.Wrap(s.Design.Description ?? "", width).Take(4))
        {
            area.Text(Fonts.Body, new(x, y), l, Theme.Color(Blueprint.Dim)); y += 20;
        }
        y += 14;
        var box = (Min: new Vector2(max.X - side - 6, min.Y + 34), Max: new Vector2(max.X - 58, max.Y - 38)); if (s.Craft is { } craft)
        {
            var drawing = CraftDrawing.Of(craft);
            var (scale, ground) = drawing.Draw(area, box.Min, box.Max, Blueprint.Line, 1.2f, .09f, 46);
            area.Line(new(box.Min.X - 4, ground.Y), new(box.Max.X + 34, ground.Y), Theme.Color(Blueprint.Dim), 1);
            for (float h = box.Min.X; h < box.Max.X + 28; h += 9)
                area.Line(new(h, ground.Y + 6), new(h + 6, ground.Y), Theme.Color(Blueprint.Dim, .5f), 1);
            float tall = drawing.High.Y - drawing.Low.Y;
            float right = Math.Min(box.Max.X + 24, (box.Min.X + box.Max.X) / 2 + (drawing.High.X - drawing.Low.X) / 2 * scale + 30);
            Blueprint.Measure(area, new(right, ground.Y), new(right, ground.Y - tall * scale), Units.Distance(tall));
            var plan = Plan(s);
            void Fact(string label, string value, Vector4? color = null)
            {
                area.Text(Fonts.Body, new(x, y), label, Theme.Color(Blueprint.Dim));
                area.Text(Fonts.Strong, new(x + Math.Min(width, 250), y), value, Theme.Color(color ?? Blueprint.Line), new(1, 0));
                y += 22;
            }
            Fact("On the pad", Units.Mass(plan.MassKg)); Fact("Speed to spend", Units.Speed(plan.DeltaV));
            Fact("Stages", plan.Stages.ToString()); Fact("Seats", plan.Seats == 0 ? "None" : plan.Seats.ToString());
            Fact("Price", Career.Money(plan.Cost), plan.Cost > Campaign.State.Funds ? Theme.Warning : null); y += 14;
            if (missing.Length > 0)
            {
                area.Label(new(x, y), "Still on the drawing board", Theme.Color(Theme.Warning)); y += 22;
                foreach (var part in missing.Take(5))
                {
                    string by = Campaign.Content.Parts.ProvidersOf(part.Id) is { Count: > 0 } from ? Campaign.Content.Tech[from[0]].Name : "";
                    y = Write(area, new(x, y), width, by.Length > 0 ? $"{part.Name}, from \"{by}\"" : part.Name);
                }
                if (missing.Length > 5) area.Text(Fonts.Body, new(x, y), $"and {missing.Length - 5} more", Theme.Color(Blueprint.Dim));
            }
            else if (Campaign.ActiveMissions.Where(m => m.Choices.Count == 0).ToArray() is { Length: > 0 } jobs)
            {
                area.Label(new(x, y), "Work it could do", Theme.Color(Blueprint.Dim)); y += 22;
                foreach (var m in jobs)
                {
                    bool reaches = m.Estimate.DeltaV <= plan.DeltaV, seats = m.Estimate.Crew <= plan.Seats;
                    if (y > max.Y - 30) break;
                    Marks.Draw(area, reaches && seats ? Mark.Flag : Mark.Lock, new(x + 7, y + 5), 6,
                        Theme.Color(reaches && seats ? Theme.Good : Theme.Warning), 1.3f);
                    area.Text(Fonts.Body, new(x + 22, y), Fonts.Body.Fit(m.Title, width - 22), Theme.Color(Blueprint.Line));
                    y += 18;
                    if (!reaches || !seats)
                    {
                        area.Text(Fonts.Small, new(x + 22, y), !seats ? $"Needs {m.Estimate.Crew} aboard"
                            : $"Asks for about {Units.Speed(m.Estimate.DeltaV)}", Theme.Color(Theme.Warning));
                        y += 18;
                    }
                    y += 4;
                }
            }
        }
        else Write(area, new(x, y), width, s.Problem ?? "");
        Actions(new(min.X, min.Y + size.Y - foot + 14), size.X - 4, s, missing.Length == 0); Kit.EndPanel();
        static float Write(Canvas canvas, Vector2 at, float width, string text)
        {
            foreach (string l in Fonts.Body.Wrap(text, width)) { canvas.Text(Fonts.Body, at, l, Theme.Color(Blueprint.Line)); at.Y += 20; }
            return at.Y;
        }
    }

    private void Actions(Vector2 at, float width, Sketch s, bool ready)
    {
        ImGui.SetCursorScreenPos(new(at.X + width - 200, at.Y));
        if (Kit.Button("Take it to the pad", new(200, 38), ButtonKind.Primary, s.Craft is not null && ready, ready ? null
            : "Some of its parts have not been developed yet"))
            Centre.Overlays.Push(new LaunchOverlay(Centre, s.Design, s.Craft!));
    }
}

/// <summary>The last paperwork before the pad: a name, the crew, and the people who have to say yes.</summary>
internal sealed class LaunchOverlay : Overlay
{
    private readonly SpaceCentreScreen _centre; private readonly CraftDesign _design; private readonly CraftLoadout _craft; private readonly List<string> _crew = []; private string _name, _planned = "?"; private FlightPlan _plan = null!; private string? _problem; private Vote[] _votes = []; private double _age;
    private sealed record Vote(string Speaker, string Text, bool? Go);
    internal override string Title => "Before we go";
    internal override Vector2 Size => new(1040, 660);
    private Campaign Campaign => _centre.Career.Campaign;

    internal LaunchOverlay(SpaceCentreScreen centre, CraftDesign design, CraftLoadout craft)
    {
        _centre = centre; _design = design; _craft = craft; _name = Campaign.UnusedName(design.Name);
        int seats = Campaign.Content.Parts.SeatsOf(craft);
        var ready = Campaign.Roster.Where(c => c.Status == CrewStatus.Ready).ToArray();
        _crew.AddRange(centre.Career.Journal.LastCrew.Where(id => ready.Any(c => c.Id == id)).Take(seats));
        int wanted = Math.Clamp(Campaign.ActiveMissions.Select(m => m.Estimate.Crew).DefaultIfEmpty(0).Max(), 0, seats);
        foreach (var c in ready.OrderBy(c => c.Role != CrewRole.Pilot).ThenByDescending(c => c.Level))
            if (_crew.Count < Math.Max(wanted, craft.Parts.Any(p => p.Definition.Command is { Crew: 0 }) ? 0 : Math.Min(1, seats))
                && !_crew.Contains(c.Id))
                _crew.Add(c.Id);
        Check();
    }

    private void Check()
    {
        string key = $"{_name}\n{string.Join(",", _crew)}";
        if (key == _planned) return;
        _planned = key; _plan = Campaign.PlanFlight(new(_craft, _name.Trim(), _crew));
        string Of(string p) => p.StartsWith("Costs", StringComparison.Ordinal) ? "pemberton-ash"
            : p.Contains("developed", StringComparison.Ordinal) ? "varga"
            : p.Contains("seat", StringComparison.Ordinal) || p.Contains("crew", StringComparison.Ordinal)
            || p.Contains("available", StringComparison.Ordinal) || p.Contains("works here", StringComparison.Ordinal) ? "rendell" : "okafor";
        int flights = (int)Campaign.State.Statistics.GetValueOrDefault("flights");
        _votes = new[] { "varga", "pemberton-ash", "rendell", "okafor" }.Select(who =>
        {
            var no = _plan.Problems.Where(p => Of(p) == who).ToArray();
            if (no.Length > 0) return new Vote(who, string.Join(" ", no), false);
            var doubts = _plan.Warnings.Where(w => who == (w.Contains("aboard.", StringComparison.Ordinal)
                && w.Contains("needs", StringComparison.Ordinal) ? "rendell" : "varga")).ToArray();
            if (doubts.Length > 0) return new Vote(who, string.Join(" ", doubts), null);
            string id = "poll-" + who;
            var said = Campaign.Content.Texts.ContainsKey(id) ? Campaign.Compose(id).Paragraphs : [];
            return new Vote(who, said.Count == 0 ? "Go." : said[flights % said.Count].Text, true);
        }).ToArray();
    }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        _age += ImGui.GetIO().DeltaTime; float side = 264, x = min.X + side + 26, width = size.X - side - 26;
        var sheet = min + new Vector2(side, size.Y); Blueprint.Sheet(canvas, min, sheet);
        var (scale, ground) = CraftDrawing.Of(_craft)
            .Draw(canvas, min + new Vector2(30, 34), sheet - new Vector2(30, 128), Blueprint.Line, 1.1f, .09f, 40);
        canvas.Line(new(min.X + 22, ground.Y), new(sheet.X - 22, ground.Y), Theme.Color(Blueprint.Dim), 1);
        float fy = sheet.Y - 104;
        void Fact(string label, string value, Vector4? color = null)
        {
            canvas.Text(Fonts.Body, new(min.X + 24, fy), label, Theme.Color(Blueprint.Dim));
            canvas.Text(Fonts.Strong, new(sheet.X - 24, fy), value, Theme.Color(color ?? Blueprint.Line), new(1, 0));
            fy += 21;
        }
        double left = Campaign.State.Funds - _plan.Cost; Fact("Mass", Units.Mass(_plan.MassKg));
        Fact("Speed to spend", Units.Speed(_plan.DeltaV)); Fact("Price", _centre.Career.Money(_plan.Cost));
        Fact("Leaves us", _centre.Career.Money(left), left < 0 ? Theme.Danger : null);

        float y = min.Y; canvas.Label(new(x, y), "Painted on the side", Theme.Color(Theme.Dim));
        ImGui.SetCursorScreenPos(new(x, y + 18)); ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, (36 - ImGui.GetFontSize()) / 2));
        if (ImGui.InputText("##name", ref _name, 40)) Check();
        ImGui.PopStyleVar(); y += 74;
        y = DrawSeats(canvas, new(x, y), width);
        canvas.Label(new(x, y), "Going round the room", Theme.Color(Theme.Dim)); y += 20;
        float row = Math.Min(62, (min.Y + size.Y - 56 - y) / _votes.Length);
        for (int i = 0; i < _votes.Length; i++)
        {
            var v = _votes[i]; float o = (float)Math.Clamp((_age - .15 - i * .16) / .25, 0, 1);
            var who = Campaign.Content.Characters.GetValueOrDefault(v.Speaker);
            var color = v.Go switch { true => Theme.Good, false => Theme.Danger, _ => Theme.Warning };
            float middle = y + row / 2;
            canvas.Fill(new(x, y), new(x + width, y + row - 5), Theme.Color(new Vector4(.075f, .108f, .158f, .7f), o), 4);
            Portrait.Draw(canvas, new(x + 6, y + 3), row - 11, v.Speaker, new(v.Go == true ? Expression.Calm : Expression.Worried, _centre.Clock), o);
            float tx = x + row + 6, tw = width - row - 104;
            canvas.Text(Fonts.Small, new(tx, y + 14), who?.Name ?? v.Speaker, Theme.Color(Ink.Hex(who?.Color ?? "#C8D0D8"), o), new(0, .5f));
            var lines = Fonts.Body.Wrap(v.Text, tw);
            if (lines.Count == 1) canvas.Text(Fonts.Body, new(tx, y + 35), lines[0], Theme.Color(Theme.Text, o), new(0, .5f));
            else
                for (int l = 0; l < Math.Min(2, lines.Count); l++)
                    canvas.Text(Fonts.Small, new(tx, y + 30 + l * 15),
                        Fonts.Small.Fit(l == 1 && lines.Count > 2 ? lines[1] + " " + lines[2] : lines[l], tw + 10), Theme.Color(Theme.Text, o),
                        new(0, .5f));
            if (lines.Count > 1 && Kit.Hit("vote" + i, new(tx, y), new(tw, row - 5), out _, out _, v.Text)) { }
            string verdict = v.Go switch { true => "Go", false => "No go", _ => "Go, but" };
            canvas.Text(Fonts.Strong, new(x + width - 34, middle - 2), verdict, Theme.Color(color, o), new(1, .5f));
            canvas.Disc(new(x + width - 18, middle - 2), 5, Theme.Color(color, o)); y += row;
        }
        if (_problem is not null)
            canvas.Text(Fonts.Small, new(x, min.Y + size.Y - 20), Fonts.Small.Fit(_problem, width - 330), Theme.Color(Theme.Danger), new(0, .5f));
        ImGui.SetCursorScreenPos(new(x + width - 320, min.Y + size.Y - 38)); if (Kit.Button("Not today", new(120, 38))) { stack.Pop(); return; }
        ImGui.SetCursorScreenPos(new(x + width - 190, min.Y + size.Y - 38));
        if (Kit.Button("Roll it out", new(190, 38), ButtonKind.Primary, _plan.CanLaunch, _plan.CanLaunch
            ? $"{_centre.Career.Money(_plan.Cost)} leaves the account" : string.Join(" ", _plan.Problems)))
            Go(stack);
    }
    private void Go(OverlayStack stack)
    {
        _problem = _centre.Career.Launch(new(_craft, _name.Trim(), _crew.ToArray()), _design); if (_problem is null) { stack.Clear(); _centre.Fly(); }
    }

    private float DrawSeats(Canvas canvas, Vector2 at, float width)
    {
        if (_plan.Seats == 0)
        {
            canvas.Label(at, "Crew", Theme.Color(Theme.Dim));
            canvas.Text(Fonts.Body, at + new Vector2(0, 20), "Nobody rides in this one. Rendell has looked, and there is no chair.",
                Theme.Color(Theme.Dim));
            return at.Y + 54;
        }
        canvas.Label(at, $"Crew · {_crew.Count} of {_plan.Seats} seats", Theme.Color(Theme.Dim));
        float x = at.X, y = at.Y + 20; const float card = 74;
        var people = Campaign.Roster.OrderBy(c => c.Status != CrewStatus.Ready).ThenByDescending(c => _crew.Contains(c.Id)).ToArray();
        int fit = (int)((width + 8) / (card + 8));
        foreach (var c in people.Take(fit))
        {
            bool on = _crew.Contains(c.Id), ready = c.Status == CrewStatus.Ready; var a = new Vector2(x, y);
            string tip = ready ? $"{c.Name}, {c.Role.ToString().ToLowerInvariant()}. {Campaign.PerkOf(c.Role, c.Level)}"
                : $"{c.Name} {CrewRoom.StatusOf(_centre.Career, c)}";
            if (Kit.Hit("seat" + c.Id, a, new(card, card + 20), out _, out float glow, tip) && ready)
            {
                if (on) _crew.Remove(c.Id); else { if (_crew.Count >= _plan.Seats) _crew.RemoveAt(_crew.Count - 1); _crew.Add(c.Id); } Check();
            }
            canvas.Fill(a, a + new Vector2(card, card + 20), Theme.Color(on ? new(.2f, .155f, .09f, 1) : new(.075f, .108f, .158f, .8f)), 4);
            Portrait.Draw(canvas, a + new Vector2(3), card - 6, c.Character ?? c.Id, new(on ? Expression.Pleased : Expression.Calm, _centre.Clock),
                ready ? on ? 1 : .65f + glow * .35f : .3f, c.Role);
            canvas.Outline(a, a + new Vector2(card, card + 20), Theme.Color(on ? Theme.Accent : Theme.Mix(Theme.Line, Theme.Accent, glow * .7f)),
                4, on ? 1.6f : 1);
            canvas.Text(Fonts.Small, a + new Vector2(card / 2, card + 8), Fonts.Small.Fit(c.Name.Split(' ')[^1], card - 6),
                Theme.Color(on ? Theme.Text : Theme.Dim), new(.5f, .5f));
            x += card + 8;
        }
        return y + card + 38;
    }
}
