using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>Mission control: the board on the left, the briefing itself on paper.</summary>
internal sealed class MissionRoom(SpaceCentreScreen centre) : Room(centre)
{
    private const float ListWidth = 318;
    private int _tab = -1; private string? _selected; private string? _stamped; private double _stampAge;
    internal override Place Place => Place.Missions;
    internal override string Host => "okafor";

    private sealed record Card(string Id, string Title, MissionKind Kind, string Giver, string Line, bool New, Mission? Mission);

    internal void Select(string id)
    {
        _selected = id; _tab = Campaign.State.Active.ContainsKey(id) ? 1 : Campaign.AvailableMissions.Any(m => m.Id == id) ? 0 : 2;
    }

    internal override void Update(double seconds) => _stampAge += seconds;

    private List<Card> Cards(int tab)
    {
        string Pay(Reward r) =>
            r.Funds != 0 ? Career.Money(r.Funds)
            : r.Science != 0 ? $"{Units.Count(r.Science)} science" : r.Reputation != 0 ? $"{Units.Count(r.Reputation)} reputation" : "";
        return tab switch
        {
            0 => Campaign.AvailableMissions.Select(m => new Card(m.Id, m.Title, m.Kind, m.Giver,
            m.Cost > 0 ? $"Costs {Career.Money(m.Cost)} to begin" : Pay(m.Advance + Campaign.PayFor(m, m.Reward)),
            Career.IsNew("offer." + m.Id), m)).ToList(),
            1 => Campaign.ActiveMissions.Select(m => new Card(m.Id, m.Title, m.Kind, m.Giver, m.Choices.Count > 0 ? "Waiting for your decision"
            : Deadline(m) ?? Pay(Campaign.PayFor(m, m.Reward)), m.Choices.Count > 0, m)).ToList(),
            _ => Campaign.State.Completed.OrderByDescending(c => c.Value.TimeSeconds).Select(c =>
            {
                var m = Campaign.Find(c.Key);
                return new Card(c.Key, c.Value.Title, m?.Kind ?? MissionKind.Contract, m?.Giver ?? "", Career.Day(c.Value.TimeSeconds),
                    false, m);
            }).ToList(),
        };
    }
    private string? Deadline(Mission m) =>
        Campaign.DueDate(m) is { } at ? $"{Career.Calendar.Duration(at - Campaign.State.TimeSeconds)} left"
        : null;

    internal static Vector4 ColorOf(MissionKind kind) =>
        kind switch { MissionKind.Story => Theme.Accent, MissionKind.Program => Theme.Orbit, _ => Theme.Good };
    internal static string NameOf(MissionKind kind) =>
        kind switch { MissionKind.Story => "Story", MissionKind.Program => "Programme", _ => "Contract" };

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        if (_tab < 0)
            _tab = Campaign.ActiveMissions.Any(m => m.Choices.Count > 0) ? 1
                : Campaign.AvailableMissions.Count > 0 ? 0 : Campaign.ActiveMissions.Count > 0 ? 1 : 0;
        (min, size) = WithHost(min, size); var cards = Cards(_tab); DrawBoard(min, new(ListWidth, size.Y), cards);
        var chosen = cards.FirstOrDefault(c => c.Id == _selected) ?? cards.FirstOrDefault(); min.X += ListWidth + Gap; size.X -= ListWidth + Gap;
        if (chosen is null)
        {
            var canvas = Kit.BeginPanel("briefing", min, size);
            Empty(canvas, min, size,
                _tab switch { 0 => "The board is clear. New work comes in every few days, and finishing what is under way tends to bring more.",
                1 => "Nothing is under way. Take something from the board; Okafor has used the good chalk.",
                _ => "Nothing finished yet. It will look better with something on it." });
            Kit.EndPanel(); return;
        }
        if (_tab == 0) Career.MarkSeen("offer." + chosen.Id); DrawBriefing(min, size, chosen);
    }

    private void DrawBoard(Vector2 min, Vector2 size, List<Card> cards)
    {
        var canvas = Kit.BeginPanel("board", min, size);
        int tab = Tabs(canvas, min + new Vector2(4, 4),
            [("On offer", Campaign.AvailableMissions.Count), ("Under way", Campaign.ActiveMissions.Count),
            ("Done", Campaign.State.Completed.Count)], _tab);
        if (tab != _tab) { _tab = tab; _selected = null; }
        canvas.Rule(new(min.X, min.Y + 40), size.X, Theme.Color(Theme.Line)); const float row = 66;
        string? shown = cards.Any(c => c.Id == _selected) ? _selected : cards.FirstOrDefault()?.Id;
        var origin = BeginScroll("cards" + _tab, min + new Vector2(8, 48), size - new Vector2(12, 56));
        var list = Canvas.Window; float width = size.X - 24;
        for (int i = 0; i < cards.Count; i++)
        {
            var c = cards[i]; var a = origin + new Vector2(0, i * (row + 4)); var b = a + new Vector2(width, row);
            if (Kit.Pick("card" + c.Id, a, new(width, row), out float glow)) _selected = c.Id;
            bool on = c.Id == shown; var color = ColorOf(c.Kind);
            list.Fill(a, b, Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Mix(new(.075f, .108f, .158f, .7f), new(.12f, .17f, .235f, 1), glow)), 4);
            list.Fill(a, new(a.X + 3, b.Y), Theme.Color(color, on ? 1 : .6f + glow * .4f), 1.5f);
            if (on) list.Outline(a, b, Theme.Color(color, .5f), 4);
            if (c.Giver.Length > 0) Portrait.Draw(list, a + new Vector2(12, 11), 44, c.Giver); float x = a.X + (c.Giver.Length > 0 ? 68 : 16);
            list.Label(new(x, a.Y + 12), NameOf(c.Kind), Theme.Color(color));
            if (c.New)
            {
                float w = Canvas.LabelWidth("New"); list.Label(new(b.X - 12 - w, a.Y + 12), _tab == 1 ? "" : "New", Theme.Color(Theme.Accent));
            }
            list.Text(Fonts.Strong, new(x, a.Y + 34), Fonts.Strong.Fit(c.Title, b.X - x - 10), Theme.Color(Theme.Text), new(0, .5f));
            list.Text(Fonts.Small, new(x, a.Y + 52), Fonts.Small.Fit(c.Line, b.X - x - 10),
                Theme.Color(c.New && _tab == 1 ? Theme.Accent : Theme.Dim), new(0, .5f));
        }
        EndScroll(origin, cards.Count * (row + 4)); Kit.EndPanel();
    }

    // ---- the paper ------------------------------------------------------

    private void DrawBriefing(Vector2 min, Vector2 size, Card card)
    {
        const float foot = 54; var area = Kit.BeginArea("briefing", min, size);
        var sheet = new Vector2(size.X, size.Y - foot);
        Paper.Leaf(area, min, min + sheet - new Vector2(4, 0), ColorOf(card.Kind));
        float pad = size.X > 620 ? 34 : 22;
        var m = card.Mission; var done = _tab == 2 ? Campaign.State.Completed.GetValueOrDefault(card.Id) : null;
        float left = min.X + pad, width = size.X - pad * 2 - 4, y = min.Y + 24;
        area.Label(new(left, y), "Meridian Space Programme", Theme.Color(Paper.Faded));
        area.Label(new(left + width, y), done is null ? m is null ? "" : $"{NameOf(card.Kind)} · Act {Roman(m.Act)}"
            : Career.Day(done.TimeSeconds), Theme.Color(Paper.Faded), new(1, 0));
        y += 22; area.Rule(new(left, y), width, Theme.Color(Paper.Rule)); y += 18;
        float x = left;
        if (card.Giver.Length > 0)
        {
            Portrait.Draw(area, new(left, y), 72, card.Giver, new(done is null ? Expression.Calm : Expression.Pleased, Centre.Clock)); x += 90;
        }
        var title = Fonts.Big.Wrap(card.Title, left + width - x);
        foreach (string l in title.Take(2)) { area.Text(Fonts.Big, new(x, y + 4), l, Theme.Color(Paper.Ink)); y += 36; }
        if (card.Giver.Length > 0)
        {
            var who = Campaign.Content.Characters.GetValueOrDefault(card.Giver);
            area.Text(Fonts.Body, new(x, y + 6), $"From {who?.Name}, {who?.Role}", Theme.Color(Paper.Faded));
        }
        y = Math.Max(y + 30, min.Y + 64 + 72 + 14);

        var origin = BeginScroll("paper" + card.Id + _tab, new(left, y), new(width + 14, min.Y + sheet.Y - y - 10), true);
        var paper = Canvas.Window; float at = origin.Y; float text = Math.Min(width, 720);
        if (done is not null && m is not null && m.Debrief.Count > 0)
        {
            foreach (string p in m.Debrief) at = Paper.Write(paper, Fonts.Body, new(origin.X, at), text, Services.Keys.Expand(p), Paper.Ink, 21) + 10;
            at += 6; paper.Rule(new(origin.X, at), text, Theme.Color(Paper.Rule)); at += 16;
        }
        if (done is not null) at = DrawSettled(paper, new(origin.X, at), text, done, m); else if (m is not null)
        {
            foreach (string p in m.Briefing) at = Paper.Write(paper, Fonts.Body, new(origin.X, at), text, Services.Keys.Expand(p), Paper.Ink, 21) + 10; at += 8;
            bool beside = width > 600 && m.Choices.Count == 0;
            float terms = 216, first = beside ? Math.Min(width - terms - 30, 640) : width;
            float a = m.Choices.Count > 0 ? at : DrawObjectives(paper, new(origin.X, at), first, m),
                b = DrawTerms(paper, beside ? new(origin.X + width - terms, at) : new(origin.X, a + 12), beside ? terms : width, m);
            at = Math.Max(a, b);
        }
        EndScroll(origin, at - origin.Y + 8);
        if (done is not null) Paper.Stamp(area, new(min.X + size.X - 128, min.Y + 92), "Done", Paper.Green, .75f);
        else
        if (_tab == 1)
        {
            float land = _stamped == card.Id ? (float)Math.Clamp(1 - _stampAge / .12, 0, 1) : 0;
            Paper.Stamp(area, new(min.X + size.X - 138, min.Y + 92 - land * 30), "Accepted", Paper.Blue, .75f * (1 - land));
        }
        DrawActions(new(min.X, min.Y + size.Y - foot + 14), size.X - 4, card); Kit.EndPanel();
    }
    internal static string Roman(int act) => act switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", _ => act.ToString() };

    private float DrawObjectives(Canvas canvas, Vector2 at, float width, Mission m)
    {
        canvas.Label(at, "What has to happen", Theme.Color(Paper.Faded)); float y = at.Y + 22; bool bonus = false;
        foreach (var o in Campaign.Checklist(m.Id))
        {
            if (o.Bonus && !bonus)
            {
                bonus = true; y += 8; canvas.Label(new(at.X, y), "And, if it can be managed", Theme.Color(Paper.Amber)); y += 22;
            }
            float x = at.X + o.Depth * 18; Box(canvas, new(x + 7, y + 6), o.State, o.Bonus);
            y = Paper.Write(canvas, Fonts.Body, new(x + 26, y + 1), width - o.Depth * 18 - 26, o.Text, o.State == ObjectiveState.Done ? Paper.Green
                : Paper.Ink, 20);
            if (o.Fraction is > 0 and < 1)
            {
                canvas.Fill(new(x + 26, y - 1), new(x + 186, y + 2), Theme.Color(Paper.Rule));
                canvas.Fill(new(x + 26, y - 1), new(x + 26 + 160 * (float)o.Fraction, y + 2), Theme.Color(Paper.Blue));
                canvas.Text(Fonts.Small, new(x + 194, y + .5f), o.Reading, Theme.Color(Paper.Faded), new(0, .5f));
                y += 9;
            }
            y += 4;
        }
        if (m.Estimate.Hint.Length == 0) return y;
        y += 10; canvas.Label(new(at.X, y), "Pencilled in the margin", Theme.Color(Paper.Faded));
        return Paper.Write(canvas, Fonts.Body, new(at.X, y + 20), width, Services.Keys.Expand(m.Estimate.Hint), Paper.Faded, 20);
    }
    private static void Box(Canvas canvas, Vector2 c, ObjectiveState state, bool bonus)
    {
        uint ink = Theme.Color(state == ObjectiveState.Done ? Paper.Green
            : state == ObjectiveState.Failed ? Paper.Red : bonus ? Paper.Amber : Paper.Ink);
        var h = new Vector2(6.5f); canvas.Outline(c - h, c + h, ink, bonus ? 6.5f : 1.5f, 1.4f);
        if (state == ObjectiveState.Done) canvas.Path([c + new Vector2(-4, 0), c + new Vector2(-1, 4), c + new Vector2(6, -7)], ink, 2.2f);
        else if (state == ObjectiveState.Failed)
        {
            canvas.Line(c - h * .6f, c + h * .6f, ink, 1.8f); canvas.Line(c + new Vector2(-4, 4), c + new Vector2(4, -4), ink, 1.8f);
        }
    }

    private float DrawTerms(Canvas canvas, Vector2 at, float width, Mission m)
    {
        float y = at.Y; void Head(string text) { canvas.Label(new(at.X, y), text, Theme.Color(Paper.Faded)); y += 20; }
        void Line(string label, string value, Vector4? color = null)
        {
            canvas.Text(Fonts.Body, new(at.X, y), label, Theme.Color(Paper.Faded));
            canvas.Text(Fonts.Strong, new(at.X + Math.Min(width, 260), y), value, Theme.Color(color ?? Paper.Ink), new(1, 0));
            y += 21;
        }
        void Sum(string head, Reward r, int sign = 1)
        {
            if (r == Reward.None) return;
            Head(head);
            string S(double v) => (sign * v < 0 ? "−" : "") + Units.Count(Math.Abs(v));
            if (r.Funds != 0)
                Line(Campaign.Content.Rules.Currency.Name[..1].ToUpperInvariant() + Campaign.Content.Rules.Currency.Name[1..], S(r.Funds));
            if (r.Science != 0) Line("Science", S(r.Science));
            if (r.Reputation != 0) Line("Reputation", S(r.Reputation));
            y += 8;
        }
        if (m.Cost > 0) Sum(Campaign.State.Active.ContainsKey(m.Id) ? "Already paid" : "To begin", new(m.Cost), -1);
        Sum("In advance", m.Advance); Sum("When it is done", Campaign.PayFor(m, m.Reward));
        if (m.Bonus.Count > 0) Sum(m.Bonus.Count > 1 ? "With all extras" : "With the extra", Campaign.PayFor(m, m.Bonus.Aggregate(Reward.None, (sum, b) => sum + b.Reward)));
        Sum("If it is not", m.Penalty, -1);
        var due = Campaign.DueDate(m); bool any = due is not null || m.DeadlineDays > 0 || m.Estimate.DeltaV > 0 || m.Estimate.Crew > 0; if (!any) return y; Head("Conditions");
        if (due is { } last)
        {
            double left = last - Campaign.State.TimeSeconds; Line("Done by", Career.Day(last));
            Line("Time left", Career.Calendar.Duration(left), left < 5 * Units.DaySeconds ? Paper.Red : null);
        }
        if (m.IsDated && Campaign.Agenda.FirstOrDefault(e => e.Kind == AgendaKind.Story) is { } day) Line(day.Text, Career.Day(day.AtSeconds));
        if (due is null && m.DeadlineDays > 0) Line("Time allowed", $"{Units.Count(m.DeadlineDays)} days");
        if (Campaign.State.Contracts.GetValueOrDefault(m.Id) is { } offer && !Campaign.State.Active.ContainsKey(m.Id))
            Line("Offer stands for", Career.Calendar.Duration(offer.ExpiresAt - Campaign.State.TimeSeconds));
        if (m.Estimate.DeltaV > 0) Line("Δv needed", Units.Speed(m.Estimate.DeltaV));
        if (m.Estimate.Crew > 0) Line("People aboard", m.Estimate.Crew.ToString());
        if (m.Estimate.DeltaV > 0)
        {
            canvas.Text(Fonts.Body, new(at.X, y), "Difficulty", Theme.Color(Paper.Faded)); int hard = Difficulty(m);
            float right = at.X + Math.Min(width, 260);
            for (int i = 0; i < 5; i++)
            {
                var c = new Vector2(right - 5 - (4 - i) * 14, y + 5);
                if (i < hard) canvas.Disc(c, 4.6f, Theme.Color(hard >= 4 ? Paper.Red : Paper.Ink));
                else canvas.Ring(c, 4.4f, Theme.Color(Paper.Faded), 1.1f);
            }
            y += 21;
        }
        return y;
    }
    /// <summary>One to five, from how fast a craft has to be able to go and whether somebody is in it.</summary>
    internal static int Difficulty(Mission m) =>
        Math.Clamp((m.Estimate.DeltaV switch { < 1000 => 1, < 4000 => 2, < 7000 => 3, < 10000 => 4, _ => 5 }) + (m.Estimate.Crew > 0 ? 1 : 0), 1, 5);

    private float DrawSettled(Canvas canvas, Vector2 at, float width, CompletedMission done, Mission? m)
    {
        float y = at.Y; canvas.Label(new(at.X, y), "Settled", Theme.Color(Paper.Faded)); y += 24; float x = at.X;
        foreach (var (label, value) in (ReadOnlySpan<(string, string)>)[("Paid", Career.Money(done.Paid.Funds)),
            ("Science", Units.Count(done.Paid.Science)), ("Reputation", Units.Count(done.Paid.Reputation)),
            (done.Times > 1 ? "Times done" : "", done.Times.ToString()),
            (m?.Bonus.Count > 0 ? "Extras" : "", $"{done.BonusesMet} of {m?.Bonus.Count}")])
        {
            if (label.Length == 0 || value.StartsWith("0", StringComparison.Ordinal)) continue;
            canvas.Text(Fonts.Small, new(x, y), label, Theme.Color(Paper.Faded));
            canvas.Text(Fonts.Number, new(x, y + 18), value, Theme.Color(Paper.Ink));
            x += Math.Max(110, Fonts.Number.Width(value) + 34);
        }
        y += 54;
        if (m?.Choices.FirstOrDefault(c => c.Id == done.Choice) is { } choice)
        {
            canvas.Label(new(at.X, y), "Decided", Theme.Color(Paper.Faded));
            y = Paper.Write(canvas, Fonts.Strong, new(at.X, y + 20), width, choice.Label, Paper.Ink, 21);
            if (choice.Result.Length > 0) y = Paper.Write(canvas, Fonts.Body, new(at.X, y + 2), width, choice.Result, Paper.Ink, 21);
        }
        return y;
    }

    private void DrawActions(Vector2 at, float width, Card card)
    {
        if (card.Mission is not { } m || _tab == 2) return;
        float right = at.X + width;
        bool Right(string label, float w, ButtonKind kind, bool enabled = true, string? tip = null)
        {
            right -= w; ImGui.SetCursorScreenPos(new(right, at.Y)); right -= 10; return Kit.Button(label, new(w, 38), kind, enabled, tip);
        }
        if (_tab == 0)
        {
            string sign = m.Kind == MissionKind.Contract ? "Take the contract" : "Accept"; if (m.Cost > 0) sign += $" · {Units.Count(m.Cost)}";
            if (Right(sign, 190, ButtonKind.Primary, Campaign.CanAccept(m.Id),
                Campaign.CanAccept(m.Id) ? null : $"It takes {Career.Money(m.Cost)} to begin, and the account holds {Career.Money(Campaign.State.Funds)}."))
            {
                if (Centre.Do(m.Cost > 0 ? m.Title : $"Advance: {m.Title}", () => Campaign.Accept(m.Id))) { _tab = 1; _selected = m.Id; _stamped = m.Id; _stampAge = 0; }
            }
            return;
        }
        if (m.Choices.Count > 0) { if (Right("Decide…", 190, ButtonKind.Primary)) Centre.Overlays.Push(new DecisionOverlay(Centre, m)); return; }
        if (Right("To the hangar", 190, ButtonKind.Primary)) Centre.Open(Place.Hangar);
        bool can = Campaign.CanAbandon(m.Id);
        string cost = m.Advance.Funds > 0 ? $"The advance of {Career.Money(m.Advance.Funds)} goes back." : "Nothing has to be paid back.";
        if (m.Kind == MissionKind.Contract) cost += " The client will remember it.";
        if (Right("Hand it back", 130, ButtonKind.Normal, can, can ? cost
            : $"The advance of {Career.Money(m.Advance.Funds)} has to go back first, and it has been spent."))
            Centre.Overlays.Push(new ConfirmOverlay("Hand this back?", $"\"{m.Title}\" goes back on the board or to its client. {cost}",
                "Hand it back", () =>
        {
            Centre.Do($"Advance returned: {m.Title}", () => Campaign.Abandon(m.Id)); _tab = 0; _selected = null;
        }));
    }
}

/// <summary>A choice that changes the story. It takes two deliberate steps, and the answer stays on the table until it has been read.</summary>
internal sealed class DecisionOverlay(SpaceCentreScreen centre, Mission mission) : Overlay
{
    private string? _picked, _over, _result; private double _age;
    internal override string Title => mission.Title;
    internal override Vector2 Size => new(1060, 640);
    internal override bool CloseButton => _result is null;

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        _age += ImGui.GetIO().DeltaTime; const float side = 300, gap = 28;
        // Whoever argues for the answer under the pointer, or for the one that is picked, steps forward.
        string speaker = mission.Choices.FirstOrDefault(c => c.Id == (_result is null ? _over ?? _picked : _picked))?.Speaker ?? mission.Giver; _over = null;
        var people = centre.Career.Campaign.Content.Characters; var who = people.GetValueOrDefault(speaker);
        var color = Ink.Hex(who?.Color ?? "#C8D0D8"); float face = Math.Min(side, size.Y * .42f);
        Portrait.Draw(canvas, min, face, speaker, new(_result is null ? Expression.Worried : Expression.Calm, centre.Clock));
        canvas.Fill(min + new Vector2(0, face), min + new Vector2(face, face + 3), Theme.Color(color));
        float y = min.Y + face + 18; canvas.Text(Fonts.Strong, new(min.X, y), who?.Name ?? "", Theme.Color(color));
        y += 24;
        foreach (string l in Fonts.Small.Wrap(speaker == mission.Giver ? centre.Services.Keys.Expand(mission.Briefing[^1]) : who?.Role ?? "", side))
        {
            if (y > min.Y + size.Y - 12) break; canvas.Text(Fonts.Small, new(min.X, y), l, Theme.Color(Theme.Dim)); y += 17;
        }
        float x = min.X + side + gap, width = size.X - side - gap;
        if (_result is not null) { DrawResult(stack, canvas, new(x, min.Y), new(width, size.Y)); return; }
        y = min.Y; int n = mission.Choices.Count; float room = size.Y - 58, height = Math.Min(190, (room - (n - 1) * 12) / n), head = n > 3 ? 23 : 30;
        for (int i = 0; i < n; i++)
        {
            var c = mission.Choices[i]; bool open = centre.Career.Campaign.IsOpen(c), on = _picked == c.Id;
            var a = new Vector2(x, y); var b = a + new Vector2(width, height); ImGui.BeginDisabled(!open);
            if (Kit.Hit("choice" + i, a, new(width, height), out bool over, out float glow) && open) _picked = c.Id;
            if (over) _over = c.Id;
            ImGui.EndDisabled();
            if (!open) glow = 0;
            canvas.Fill(a, b, Theme.Color(on ? new(.2f, .155f, .09f, 1)
                : Theme.Mix(new(.075f, .108f, .158f, .8f), new(.13f, .18f, .25f, 1), glow)), 6);
            canvas.Outline(a, b, Theme.Color(on ? Theme.Accent : Theme.Mix(Theme.Line, Theme.Accent, glow * .7f)), 6, on ? 1.6f : 1);
            var middle = a + new Vector2(28, head);
            if (open)
            {
                canvas.Ring(middle, 8, Theme.Color(on ? Theme.Accent : Theme.Dim), 1.5f);
                if (on) canvas.Disc(middle, 4.5f, Theme.Color(Theme.Accent));
            }
            else Marks.Draw(canvas, Mark.Lock, middle, 9, Theme.Color(Theme.Faint));
            canvas.Text(Fonts.Number, new(a.X + 52, a.Y + head), c.Label, Theme.Color(open ? Theme.Text : Theme.Dim), new(0, .5f));
            if (people.GetValueOrDefault(c.Speaker ?? "") is { } by)
                canvas.Text(Fonts.Small, new(b.X - 18, a.Y + head), by.Name, Theme.Color(Ink.Hex(by.Color)), new(1, .5f));
            float ty = a.Y + head + 24 - (n > 3 ? 5 : 0);
            foreach (string l in Fonts.Body.Wrap(open || c.Locked.Length == 0 ? c.Text : c.Locked, width - 80))
            {
                if (ty > b.Y - 14) break;
                canvas.Text(Fonts.Body, new(a.X + 52, ty), l, Theme.Color(open ? Theme.Mix(Theme.Dim, Theme.Text, .55f) : Theme.Faint));
                ty += 20;
            }
            y += height + 12;
        }
        canvas.Text(Fonts.Small, new(x, min.Y + size.Y - 19), "There is no going back from this one.", Theme.Color(Theme.Dim), new(0, .5f));
        var picked = mission.Choices.FirstOrDefault(c => c.Id == _picked);
        ImGui.SetCursorScreenPos(new(min.X + size.X - 230, min.Y + size.Y - 38));
        if (Kit.Button("That is my decision", new(230, 38), ButtonKind.Primary, picked is not null)) Decide(picked!);
    }
    private void Decide(ChoiceDefinition picked)
    {
        string result = ""; centre.Speech.Held = true;
        if (centre.Do(mission.Title, () => result = centre.Career.Campaign.Choose(mission.Id, picked.Id)))
        {
            _result = result; _age = 0;
        }
        else centre.Speech.Held = false;
    }

    private void DrawResult(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float In(double from) => (float)Math.Clamp((_age - from) / .6, 0, 1);
        canvas.Label(new(min.X, min.Y + 60), "Decided", Theme.Color(Theme.Accent, In(0)));
        canvas.Text(Fonts.Big, new(min.X, min.Y + 82), mission.Choices.First(c => c.Id == _picked).Label, Theme.Color(Theme.Text, In(.1)));
        float y = min.Y + 150;
        foreach (string p in _result!.Length > 0 ? [_result] : mission.Debrief) foreach (string l in Fonts.Number.Wrap(p, size.X - 20))
        {
            canvas.Text(Fonts.Number, new(min.X, y), l, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, .6f), In(.8))); y += 29;
        }
        ImGui.SetCursorScreenPos(min + new Vector2(size.X - 170, size.Y - 38));
        if (Kit.Button("Carry on", new(170, 38), ButtonKind.Primary, _age > .8)) stack.Pop();
    }
    internal override void Closed() => centre.Speech.Held = false;
}
