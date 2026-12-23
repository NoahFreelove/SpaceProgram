using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Vehicles;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>The last paperwork before the pad: a name, the crew, and the people who have to say yes.</summary>
internal sealed class LaunchOverlay : Overlay
{
    private readonly GameServices _services; private readonly Career _career; private readonly CraftDesign _design; private readonly CraftLoadout _craft; private readonly List<string> _crew = []; private string _name, _planned = "?"; private FlightPlan _plan = null!; private string? _problem; private Vote[] _votes = []; private double _age;
    private sealed record Vote(string Speaker, string Text, bool? Go);
    internal override string Title => "Before we go";
    internal override Vector2 Size => new(1040, 660);
    private Campaign Campaign => _career.Campaign;

    internal LaunchOverlay(GameServices services, Career career, CraftDesign design, CraftLoadout craft)
    {
        _services = services; _career = career; _design = design; _craft = craft; _name = Campaign.UnusedName(design.Name);
        int seats = Campaign.Content.Parts.SeatsOf(craft);
        var ready = Campaign.Roster.Where(c => c.Status == CrewStatus.Ready).ToArray();
        _crew.AddRange(career.Journal.LastCrew.Where(id => ready.Any(c => c.Id == id)).Take(seats));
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
        Fact("Δv", Units.Speed(_plan.DeltaV)); Fact("Price", _career.Money(_plan.Cost));
        Fact("Leaves us", _career.Money(left), left < 0 ? Theme.Danger : null);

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
            Portrait.Draw(canvas, new(x + 6, y + 3), row - 11, v.Speaker, new(v.Go == true ? Expression.Calm : Expression.Worried, _age), o);
            float tx = x + row + 6, tw = width - row - 104;
            canvas.Text(Fonts.Small, new(tx, y + 14), who?.Name ?? v.Speaker, Theme.Color(Ink.Hex(who?.Color ?? "#C8D0D8"), o), new(0, .5f));
            var lines = Fonts.Body.Wrap(v.Text, tw);
            if (lines.Count == 1) canvas.Text(Fonts.Body, new(tx, y + 35), lines[0], Theme.Color(Theme.Text, o), new(0, .5f));
            else
                for (int l = 0; l < Math.Min(2, lines.Count); l++)
                    canvas.Text(Fonts.Small, new(tx, y + 30 + l * 15),
                        Fonts.Small.Fit(l == 1 && lines.Count > 2 ? lines[1] + " " + lines[2] : lines[l], tw + 10), Theme.Color(Theme.Text, o),
                        new(0, .5f));
            if (lines.Count > 1 && Kit.Hit("vote" + i, new(tx, y), new(tw, row - 5), out _, out _, v.Text, true)) { }
            string verdict = v.Go switch { true => "Go", false => "No go", _ => "Go, but" };
            canvas.Text(Fonts.Strong, new(x + width - 34, middle - 2), verdict, Theme.Color(color, o), new(1, .5f));
            canvas.Disc(new(x + width - 18, middle - 2), 5, Theme.Color(color, o)); y += row;
        }
        if (_problem is not null)
            canvas.Text(Fonts.Small, new(x, min.Y + size.Y - 20), Fonts.Small.Fit(_problem, width - 330), Theme.Color(Theme.Danger), new(0, .5f));
        ImGui.SetCursorScreenPos(new(x + width - 320, min.Y + size.Y - 38)); if (Kit.Button("Not today", new(120, 38))) { stack.Pop(); return; }
        ImGui.SetCursorScreenPos(new(x + width - 190, min.Y + size.Y - 38));
        if (Kit.Button("Roll it out", new(190, 38), ButtonKind.Primary, _plan.CanLaunch, _plan.CanLaunch
            ? $"{_career.Money(_plan.Cost)} leaves the account" : string.Join(" ", _plan.Problems)))
            Go(stack);
    }
    private void Go(OverlayStack stack)
    {
        _problem = _career.Launch(new(_craft, _name.Trim(), _crew.ToArray()), _design);
        if (_problem is null) { stack.Clear(); _services.App.Show(CareerFlow.FlightScreenFor(_services, _career)); }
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
                : $"{c.Name} {CrewRoom.StatusOf(_career, c)}";
            if (Kit.Hit("seat" + c.Id, a, new(card, card + 20), out _, out float glow, tip) && ready)
            {
                if (on) _crew.Remove(c.Id); else { if (_crew.Count >= _plan.Seats) _crew.RemoveAt(_crew.Count - 1); _crew.Add(c.Id); } Check();
            }
            canvas.Fill(a, a + new Vector2(card, card + 20), Theme.Color(on ? new(.2f, .155f, .09f, 1) : new(.075f, .108f, .158f, .8f)), 4);
            Portrait.Draw(canvas, a + new Vector2(3), card - 6, c.Character ?? c.Id, new(on ? Expression.Pleased : Expression.Calm, _age),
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
