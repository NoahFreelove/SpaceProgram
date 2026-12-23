using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Screens.Hangar;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Vehicles;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>The hangar office: drawings of everything that could be flown, and the way to the assembly floor.</summary>
internal sealed class DrawingOffice : Room
{
    private const float ListWidth = 318;
    /// <param name="Craft">Null when it cannot be built; then <paramref name="Problem"/> says why.</param>
    private sealed record Sketch(CraftDesign Design, CraftLoadout? Craft, string Origin, string? Problem);
    private readonly CraftLibrary _library; private readonly CraftWork? _unfinished;
    private readonly List<Sketch> _sketches = []; private string? _selected; private FlightPlan? _plan; private string _planned = "";
    private readonly Dictionary<CraftDesign, StageLine[]> _stages = [];
    /// <summary>One press of the staging key: its number on the way down to 0, what it does and what it is good for.</summary>
    private readonly record struct StageLine(int Number, IReadOnlyList<StageMark> Acts, double DeltaV);
    internal override Place Place => Place.Hangar;
    internal override string Host => "varga";
    internal override string Mood => "hangar";

    internal DrawingOffice(SpaceCentreScreen centre) : base(centre)
    {
        _library = CraftLibrary.For(centre.Services);
        _unfinished = _library.LoadDraft(CareerFlow.WorkspaceOf(Career.Folder)) is { Design.Parts.Count: > 0 } work ? work : null; Collect();
    }

    private void Collect()
    {
        _sketches.Clear(); if (Career.Journal.LastCraft is { } last) Add(last, "Flown last");
        foreach (var own in _library.Own()) if (own.Design is { } drawn && _sketches.All(s => s.Design.Name != drawn.Name)) Add(drawn, "Ours");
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
    /// <summary>What has to be developed first, by the name it has in Research.</summary>
    private string Awaits(Sketch s)
    {
        var wanted = Missing(s).Select(p => Campaign.Content.Parts.ProvidersOf(p.Id) is { Count: > 0 } from ? Campaign.Content.Tech[from[0]].Name : p.Name).Distinct().ToArray();
        return wanted.Length == 1 ? $"Needs \"{wanted[0]}\"" : $"Needs {wanted.Length} from Research";
    }
    private StageLine[] StagesOf(Sketch s)
    {
        if (_stages.TryGetValue(s.Design, out var known)) return known;
        var editor = new CraftEditor(Services.Parts, s.Design); var home = Ground.Of(Centre.Scene.Session.System, Campaign.Content.Home.Body)[0];
        var copies = editor.Compiled.NodeOf.ToLookup(n => n.Value);
        var figures = editor.Compiled.Assembly is { } craft ? CraftFigures.Of(craft, home, true).Stages : [];
        var lines = new List<StageLine>();
        for (int i = 0; i < editor.Stages.Count; i++) if (editor.StageNumber(i) is { } number)
            lines.Add(new(number, StageMarks.Of(editor.Stages[i].Where(id => copies[id].Any())
                .Select(id => (Services.Parts.Find(editor.Design.Find(id)!.Part)!, copies[id].Count()))),
                figures.FirstOrDefault(f => f.Index == i)?.DeltaV ?? 0));
        return _stages[s.Design] = [.. lines.OrderByDescending(l => l.Number)];
    }
    private FlightPlan Plan(Sketch s)
    {
        string key = $"{s.Design.Name}/{Campaign.State.Tech.Count}/{Campaign.State.Funds}/{Campaign.State.Active.Count}";
        if (_plan is not null && key == _planned) return _plan;
        _planned = key; return _plan = Campaign.PlanFlight(new(s.Craft!, Campaign.UnusedName(s.Design.Name)));
    }

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        (min, size) = WithHost(min, size);
        // What can fly today, cheapest first, so the first drawing a new administrator sees is the one to start with.
        // Before them all the one for the job that has been taken on.
        var order = _sketches.OrderBy(s => s.Craft is null || Missing(s).Length > 0).ThenBy(s => s.Origin != "Flown last").ThenBy(s => s.Origin != "Ours")
            .ThenBy(s => s.Craft is null ? double.MaxValue : Campaign.CostOf(s.Craft)).ToArray(); FindTheJob(order);
        if (_job is { } job) order = [job.Sketch, .. order.Where(s => s != job.Sketch)];
        var chosen = order.FirstOrDefault(s => s.Design.Id + s.Origin == _selected) ?? order.FirstOrDefault();
        Chosen = chosen?.Design.Name; DrawShelf(min, new(ListWidth, size.Y), order, chosen);
        min.X += ListWidth + Gap; size.X -= ListWidth + Gap;
        if (chosen is null)
        {
            var canvas = Kit.BeginPanel("sheet", min, size); Empty(canvas, min, size, "There are no drawings yet."); Kit.EndPanel(); return;
        }
        DrawSheet(min, size, chosen);
    }

    private (Sketch Sketch, string Title)? _job; private string _jobKey = "";
    private void FindTheJob(Sketch[] order)
    {
        string key = $"{Campaign.State.Tech.Count}/{Campaign.State.Funds}/{string.Join(',', Campaign.State.Active.Keys)}"; if (key == _jobKey) return;
        _jobKey = key; _job = null; var ready = order.Where(s => s.Craft is not null && Missing(s).Length == 0 && Campaign.CostOf(s.Craft) <= Campaign.State.Funds).ToArray();
        foreach (var mission in Campaign.ActiveMissions) if (ready.FirstOrDefault(s => Campaign.CouldDo(mission, s.Craft!)) is { } fit) { _job = (fit, mission.Title); return; }
    }

    /// <summary>The drawing on the table.</summary>
    internal string? Chosen { get; private set; }
    private void DrawShelf(Vector2 min, Vector2 size, Sketch[] order, Sketch? chosen)
    {
        var canvas = Kit.BeginPanel("shelf", min, size, "Drawings"); const float row = 78;
        ImGui.SetCursorScreenPos(new(min.X + 10, min.Y + size.Y - 48));
        string build = _unfinished is null ? "Build something new" : $"Carry on with {Fonts.Strong.Fit(_unfinished.Design.Name, 150)}";
        if (Kit.Button(build, new(size.X - 20, 38), tip: "To the assembly hall")) CareerFlow.Hangar(Services, Career);
        var origin = BeginScroll("sketches", min + new Vector2(8, 44), size - new Vector2(12, 102));
        var list = Canvas.Window; float width = size.X - 24;
        for (int i = 0; i < order.Length; i++)
        {
            var s = order[i]; bool ready = s.Craft is not null && Missing(s).Length == 0, on = s == chosen;
            var a = origin + new Vector2(0, i * (row + 4)); var b = a + new Vector2(width, row);
            if (Kit.Pick("sketch" + i, a, new(width, row), out float glow)) _selected = s.Design.Id + s.Origin;
            list.Fill(a, b, Theme.Color(on ? new(.09f, .2f, .34f, 1) : Theme.Mix(new(.07f, .125f, .2f, .75f), new(.09f, .17f, .28f, 1), glow)), 4);
            if (on) list.Outline(a, b, Theme.Color(Blueprint.Line, .55f), 4);
            if (s.Craft is not null)
                CraftDrawing.Of(s.Craft)
                    .Draw(list, a + new Vector2(10, 7), a + new Vector2(62, row - 7), ready ? Blueprint.Line : Blueprint.Dim with { W = .4f }, 1,
                    .12f);
            float x = a.X + 74;
            list.Text(Fonts.Strong, new(x, a.Y + 24), Fonts.Strong.Fit(s.Design.Name, b.X - x - 10), Theme.Color(ready ? Theme.Text : Theme.Dim),
                new(0, .5f));
            list.Text(Fonts.Small, new(x, a.Y + 42), Fonts.Small.Fit(s == _job?.Sketch ? $"For {_job.Value.Title}" : s.Origin, b.X - x - 10), Theme.Color(Theme.Dim), new(0, .5f));
            if (ready)
                Marks.Amount(list, new(x, a.Y + 60), Mark.Funds, Units.Count(Campaign.CostOf(s.Craft!)),
                    Campaign.CostOf(s.Craft!) > Campaign.State.Funds ? Theme.Warning : Theme.Text, Fonts.Small);
            else
            {
                Marks.Draw(list, Mark.Lock, new(x + 6, a.Y + 59), 5.5f, Theme.Color(Theme.Faint), 1.2f);
                list.Text(Fonts.Small, new(x + 18, a.Y + 60), Fonts.Small.Fit(s.Craft is null ? "Cannot be read" : Awaits(s), b.X - x - 28), Theme.Color(Theme.Faint),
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
            var (scale, ground) = drawing.Draw(area, box.Min, box.Max, Blueprint.Line, 1.2f, .09f, 92);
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
            Fact("On the pad", Units.Mass(plan.MassKg)); Fact("Δv", Units.Speed(plan.DeltaV));
            Fact("Seats", plan.Seats == 0 ? "None" : plan.Seats.ToString());
            Fact("Price", Career.Money(plan.Cost), plan.Cost > Campaign.State.Funds ? Theme.Warning : null); y += 14;
            if (StagesOf(s) is { Length: > 1 } stages)
            {
                area.Label(new(x, y), "Stages, in the order they go", Theme.Color(Blueprint.Dim)); y += 24;
                foreach (var stage in stages.Take(8))
                {
                    if (y > max.Y - 110) break;
                    float end = x + Math.Min(width, 250), speed = stage.DeltaV > .5 ? Fonts.Strong.Width(Units.Speed(stage.DeltaV)) : 0;
                    area.Text(Fonts.Strong, new(x, y), stage.Number.ToString(), Theme.Color(Blueprint.Line), new(0, .5f));
                    float after = StageMarks.Draw(area, stage.Acts, new(x + 20, y), end - speed, Theme.Color(Blueprint.Line),
                        Theme.Color(Blueprint.Dim));
                    if (speed > 0) area.Text(Fonts.Strong, new(end, y), Units.Speed(stage.DeltaV), Theme.Color(Blueprint.Line), new(1, .5f));
                    else area.Text(Fonts.Small, new(after + 8, y), StageMarks.Name(stage.Acts), Theme.Color(Blueprint.Dim), new(0, .5f));
                    y += 22;
                }
                y += 6;
            }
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
            Centre.Overlays.Push(new LaunchOverlay(Services, Career, s.Design, s.Craft!));
        ImGui.SetCursorScreenPos(new(at.X + width - 410, at.Y));
        if (Kit.Button("Change it in the hall", new(200, 38), enabled: s.Craft is not null, tip: "Put it on the assembly floor"))
            Change(s.Design);
    }

    /// <summary>Takes a drawing to the hall, where it takes the place of whatever was left there. Asks first when that would lose something.</summary>
    private void Change(CraftDesign design)
    {
        void Go() => CareerFlow.Hangar(Services, Career, design);
        if (_unfinished is not { Changed: true } work || work.Design.Parts.SequenceEqual(design.Parts)) { Go(); return; }
        Centre.Overlays.Push(new UnsavedOverlay(work.Design.Name, save: () =>
        {
            string file = CraftLibrary.FileFor(work.Design.Name);
            if (file == work.File || !_library.Exists(file)) Save();
            else Centre.Overlays.Push(new ConfirmOverlay("Replace that craft?", $"There is already a craft called \"{work.Design.Name}\". Saving replaces it.", "Replace", Save));
        }, discard: Go));
        void Save()
        {
            try { _library.Save(work.Design); } catch (Exception ex) when (SafeFile.IsFileError(ex)) { Centre.Toast($"Could not save, because {SafeFile.Say(ex)}", Theme.Danger, 8); return; }
            Go();
        }
    }
}
