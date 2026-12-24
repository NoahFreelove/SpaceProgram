using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>The director's office: the accounts, the works that have to be kept running, the standing orders, the letters in the drawer and the book of records.</summary>
internal sealed class OfficeRoom(SpaceCentreScreen centre) : Room(centre)
{
    private static readonly string[] Names = ["Accounts", "Works", "Policy", "Letters", "Logbook"];
    private int _tab; private string? _letter;
    internal override Place Place => Place.Office;
    internal override string Host => "pemberton-ash";
    internal void Show(int tab) => _tab = tab;

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        (min, size) = WithHost(min, size); var bar = Kit.BeginPanel("drawers", min, new(size.X, 42));
        _tab = Tabs(bar, min + new Vector2(4, 4), Names.Select(n => (n, 0)).ToArray(), _tab); Kit.EndPanel();
        min.Y += 42 + Gap; size.Y -= 42 + Gap;
        switch (_tab)
        {
            case 0: DrawAccounts(min, size); break; case 1: DrawWorks(min, size); break; case 2: DrawPolicies(min, size); break;
            case 3: DrawLetters(min, size); break; default: DrawLogbook(min, size); break;
        }
    }

    // ---- accounts -------------------------------------------------------

    private void DrawAccounts(Vector2 min, Vector2 size)
    {
        float side = Math.Clamp(size.X * .34f, 260, 360); var area = Kit.BeginArea("ledger", min, size);
        var sheet = new Vector2(size.X - side - Gap, size.Y); Paper.Leaf(area, min, min + sheet);
        float x = min.X + 26, width = sheet.X - 52, y = min.Y + 22;
        area.Label(new(x, y), "Money, since we began", Theme.Color(Paper.Faded)); y += 24;
        float graph = Math.Clamp(size.Y * .34f, 120, 240); DrawGraph(area, new(x, y), new(x + width, y + graph));
        y += graph + 34;
        area.Label(new(x, y), "Entries", Theme.Color(Paper.Faded));
        area.Label(new(x + width - 100, y), "Amount", Theme.Color(Paper.Faded), new(1, 0));
        area.Label(new(x + width, y), "Balance", Theme.Color(Paper.Faded), new(1, 0)); y += 18;
        area.Rule(new(x, y), width, Theme.Color(Paper.Ink)); y += 4;
        var origin = BeginScroll("entries", new(x, y), new(width + 14, min.Y + sheet.Y - y - 14));
        var list = Canvas.Window; int n = 0;
        foreach (var l in Enumerable.Reverse(Career.Journal.Ledger).Take(120))
        {
            float row = origin.Y + n++ * 25 + 12;
            list.Text(Fonts.Small, new(x, row), Date(l.TimeSeconds), Theme.Color(Paper.Faded), new(0, .5f));
            list.Text(Fonts.Body, new(x + 92, row), Fonts.Body.Fit(l.Text, width - 300), Theme.Color(Paper.Ink), new(0, .5f));
            list.Text(Fonts.Strong, new(x + width - 100, row), (l.Amount < 0 ? "−" : "+") + Units.Count(Math.Round(Math.Abs(l.Amount))),
                Theme.Color(l.Amount < 0 ? Paper.Red : Paper.Green), new(1, .5f));
            list.Text(Fonts.Body, new(x + width, row), Units.Count(Math.Round(l.Balance)), Theme.Color(Paper.Ink), new(1, .5f));
            list.Rule(new(x, row + 12), width, Theme.Color(Paper.Rule));
        }
        EndScroll(origin, n * 25 + 6); Kit.EndPanel(); min.X += sheet.X + Gap;
        var canvas = Kit.BeginPanel("treasury", min, new(side, size.Y)); x = min.X + 20; width = side - 40;
        y = min.Y + 22; var rules = Campaign.Content.Rules;
        canvas.Label(new(x, y), "In the account", Theme.Color(Theme.Dim));
        canvas.Text(Fonts.Big, new(x, y + 18), Career.Money(Campaign.State.Funds),
            Theme.Color(Campaign.CanRequestRelief ? Theme.Warning : Theme.Text));
        y += 66;
        void Row(string label, string value, Vector4? color = null) => y = Kit.Row(canvas, new(x, y), width, label, value, color);
        Row("Monthly grant", Career.Money(Campaign.MonthlyGrant)); double bills = Campaign.MonthlyUpkeep;
        if (bills > 0)
        {
            Row("Bills for the works", $"−{Career.Money(bills)}", bills > Campaign.MonthlyGrant ? Theme.Warning : null);
            Row("A month brings", (bills > Campaign.MonthlyGrant ? "−" : "+") + Career.Money(Math.Abs(Campaign.MonthlyGrant - bills)),
                bills > Campaign.MonthlyGrant ? Theme.Warning : null);
        }
        Row("Next one in", Career.Calendar.Duration(Campaign.State.NextGrantAt - Campaign.State.TimeSeconds));
        double S(string name) => Campaign.State.Statistics.GetValueOrDefault(name);
        Row("Earned so far", Career.Money(S("fundsEarned"))); Row("Spent so far", Career.Money(S("fundsSpent")));
        y += 10; canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 14;
        if (Campaign.Agenda.FirstOrDefault(e => e.Kind == AgendaKind.YearEnd) is { } closing)
        {
            canvas.Label(new(x, y), "When the books close", Theme.Color(Theme.Dim)); y += 18;
            Row("In", Career.Calendar.Duration(closing.AtSeconds - Campaign.State.TimeSeconds)); Row("May be kept", Career.Money(Campaign.CarryOver));
            Row("The Treasury takes back", Career.Money(Campaign.Reclaimed), Campaign.Reclaimed > 0 ? Theme.Warning : null);
            y = Paper.Write(canvas, Fonts.Small, new(x, y + 6), width, Campaign.Reclaimed > 0
                ? $"{rules.Reclaim * 100:0}% of whatever is above that sum goes back. A rocket on the pad is not money in the account."
                : "Nothing goes back as things stand.", Campaign.Reclaimed > 0 ? Theme.Warning : Theme.Dim, 17) + 12;
            canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 14;
        }
        int quiet = rules.GrantMonths - Campaign.State.QuietMonths;
        y = Paper.Write(canvas, Fonts.Small, new(x, y), width, quiet > 0
            ? $"The grant grows with reputation. It shrinks to a token if nothing flies for {rules.GrantMonths} months."
            : "Nothing has flown for months, and the Treasury has noticed. The grant comes back with the next flight.", quiet > 0 ? Theme.Dim
            : Theme.Warning, 17) + 14;
        canvas.Label(new(x, y), "A word with the Treasury", Theme.Color(Theme.Dim)); y += 18;
        bool can = Campaign.CanRequestRelief;
        y = Paper.Write(canvas, Fonts.Small, new(x, y), width, can
            ? $"Pemberton-Ash can bring the account up to {Career.Money(rules.ReliefTo
            * Campaign.State.Act)}. It costs {Units.Count(rules.ReliefReputation)} reputation, and some of his."
            : $"He will only ask when the account falls below {Career.Money(rules.ReliefBelow * Campaign.State.Act)}.", Theme.Dim, 17) + 10;
        ImGui.SetCursorScreenPos(new(x, y));
        if (Kit.Button("Ask for help", new(width, 36), can ? ButtonKind.Primary : ButtonKind.Normal, can))
            Centre.Do("Postage", () => Campaign.RequestRelief());
        Kit.EndPanel();
    }
    private string Date(double seconds) { var t = Career.Calendar.Split(seconds); return $"Y{t.Years + 1} D{t.Days + 1}"; }

    private void DrawGraph(Canvas canvas, Vector2 min, Vector2 max)
    {
        var ledger = Career.Journal.Ledger;
        double now = Math.Max(Campaign.State.TimeSeconds, 1), start = ledger.Count > 0 ? ledger[0].TimeSeconds : 0,
            span = Math.Max(1, now - start), top = Math.Max(1000, ledger.Select(l => l.Balance).Append(Campaign.State.Funds).Max() * 1.08),
            step = Math.Pow(10, Math.Floor(Math.Log10(top)));
        if (top / step < 2.5) step /= 2;
        float height = max.Y - min.Y; min.X += 46;
        for (double v = 0; v <= top; v += step)
        {
            float y = max.Y - (float)(v / top) * height;
            canvas.Rule(new(min.X, y), max.X - min.X, Theme.Color(v == 0 ? Paper.Ink : Paper.Rule));
            canvas.Text(Fonts.Small, new(min.X - 8, y), v >= 1000 ? $"{v / 1000:0.#}k" : $"{v:0}", Theme.Color(Paper.Faded), new(1, .5f));
        }
        // Balances hold until the next entry, so the line goes in steps.
        var line = new List<Vector2>();
        Vector2 At(double t, double v) => new(min.X + (float)((t - start) / span) * (max.X - min.X), max.Y - (float)(v / top) * height);
        foreach (var l in ledger) { if (line.Count > 0) line.Add(new(At(l.TimeSeconds, 0).X, line[^1].Y)); line.Add(At(l.TimeSeconds, l.Balance)); }
        line.Add(At(now, Campaign.State.Funds));
        if (line.Count < 2) return;
        for (int i = 1; i < line.Count; i++)
            if (line[i].X > line[i - 1].X) canvas.Fill(new(line[i - 1].X, line[i - 1].Y), new(line[i].X, max.Y), Theme.Color(Paper.Blue, .1f));
        canvas.Path(line.ToArray(), Theme.Color(Paper.Blue), 2); canvas.Disc(line[^1], 4, Theme.Color(Paper.Blue));
        canvas.Text(Fonts.Small, new(min.X, max.Y + 12), Date(start), Theme.Color(Paper.Faded), new(0, .5f));
        canvas.Text(Fonts.Small, new(max.X, max.Y + 12), "Today", Theme.Color(Paper.Faded), new(1, .5f));
    }

    // ---- works ----------------------------------------------------------

    /// <summary>What is built and has to be paid for every month, what could be, and what will be possible one day.</summary>
    private void DrawWorks(Vector2 min, Vector2 size)
    {
        var works = Campaign.Facilities; foreach (var w in works.Where(w => w.Status == FacilityStatus.Available)) Career.MarkSeen("works." + w.Definition.Id);
        var canvas = Kit.BeginPanel("works", min, size); float x = min.X + 22, width = size.X - 44; double bills = Campaign.MonthlyUpkeep;
        canvas.Text(Fonts.Number, new(x, min.Y + 28), "Standing works", Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, new(x + width, min.Y + 28), bills > 0
            ? $"{Career.Money(bills)} a month, out of a grant of {Career.Money(Campaign.MonthlyGrant)}" : "Nothing is running, and nothing is owed.",
            Theme.Color(bills > Campaign.MonthlyGrant ? Theme.Warning : Theme.Dim), new(1, .5f));
        var origin = BeginScroll("built", min + new Vector2(14, 52), size - new Vector2(20, 60));
        var list = Canvas.Window; int columns = size.X > 860 ? 2 : 1; const float height = 176;
        float cell = (size.X - 28 - (columns - 1) * 12) / columns;
        for (int i = 0; i < works.Count; i++)
        {
            var (work, status, price, blocked) = works[i]; double monthly = works[i].Monthly; bool on = status == FacilityStatus.Running, locked = status == FacilityStatus.Locked;
            var a = origin + new Vector2(i % columns * (cell + 12), i / columns * (height + 12)); var b = a + new Vector2(cell, height);
            string who = work.Speaker ?? Host;
            list.Fill(a, b, Theme.Color(on ? new(.12f, .19f, .19f, 1) : new(.075f, .108f, .158f, locked ? .45f : .8f)), 5);
            list.Outline(a, b, Theme.Color(on ? Theme.Good : Theme.Line), 5, on ? 1.5f : 1);
            Portrait.Draw(list, a + new Vector2(12, 12), 72, who, new(on ? Expression.Pleased : Expression.Calm, Centre.Clock), locked ? .45f : 1);
            float tx = a.X + 98, y = a.Y + 14; list.Text(Fonts.Number, new(tx, y), work.Name, Theme.Color(locked ? Theme.Dim : Theme.Text));
            list.Text(Fonts.Small, new(tx, y + 24), work.Body is { } body ? $"{NameOf(who)} · on {body}" : NameOf(who),
                Theme.Color(ColorOf(who), locked ? .6f : 1));
            Paper.Write(list, Fonts.Small, new(tx, y + 44), cell - 112, locked ? blocked : work.Description,
                locked ? Theme.Dim : Theme.Mix(Theme.Dim, Theme.Text, .4f), 16.5f);
            if (locked) { Marks.Draw(list, Mark.Lock, new(b.X - 24, b.Y - 26), 8, Theme.Color(Theme.Faint)); continue; }
            var (state, tint) = status switch
            {
                FacilityStatus.Running => ("Running", Theme.Good), FacilityStatus.Dark => ("Built, and dark", Theme.Warning), _ => ("Not built", Theme.Dim),
            };
            float after = list.Text(Fonts.Strong, new(tx, b.Y - 26), state, Theme.Color(tint), new(0, .5f));
            list.Text(Fonts.Small, new(after + 12, b.Y - 26), $"{Career.Money(monthly)} a month", Theme.Color(Theme.Dim), new(0, .5f));
            ImGui.SetCursorScreenPos(new(b.X - 162, b.Y - 42));
            if (on)
            {
                if (Kit.Button($"Close it##{work.Id}", new(150, 30), ButtonKind.Normal, !work.Binding, work.Binding ? "There is a lease, and it is signed." :
                    "The bills stop. It stays built, and can be opened again for a month's money.")) Centre.Do(work.Name, () => Campaign.CloseFacility(work.Id));
            }
            else if (Kit.Button($"{(status == FacilityStatus.Dark ? "Light it" : "Build it")} · {Units.Count(price)}##{work.Id}", new(150, 30), ButtonKind.Primary,
                blocked.Length == 0, blocked.Length > 0 ? blocked : "The first month is included.")) Centre.Do(work.Name, () => Campaign.OpenFacility(work.Id));
        }
        EndScroll(origin, (works.Count + columns - 1) / columns * (height + 12)); Kit.EndPanel();
    }

    // ---- policy ---------------------------------------------------------

    private void DrawPolicies(Vector2 min, Vector2 size)
    {
        var policies = Campaign.AvailableStrategies.Concat(Campaign.State.Strategies.Select(id => Campaign.Content.Strategies.GetValueOrDefault(id))
            .OfType<StrategyDefinition>()).DistinctBy(p => p.Id).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        var canvas = Kit.BeginPanel("policies", min, size); float x = min.X + 22, width = size.X - 44;
        int active = Campaign.State.Strategies.Count, most = Campaign.Content.Rules.MaxStrategies;
        canvas.Text(Fonts.Number, new(x, min.Y + 28), "Standing orders", Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, new(x + width, min.Y + 28), most == 1
            ? active == 0 ? "One at a time. None at present." : "One at a time. Withdraw it to try another." : $"{active} of {most} in force",
            Theme.Color(Theme.Dim), new(1, .5f));
        var origin = BeginScroll("orders", min + new Vector2(14, 52), size - new Vector2(20, 60));
        var list = Canvas.Window; int columns = size.X > 860 ? 2 : 1; const float height = 176;
        float cell = (size.X - 28 - (columns - 1) * 12) / columns;
        for (int i = 0; i < policies.Length; i++)
        {
            var p = policies[i]; bool on = Campaign.State.Strategies.Contains(p.Id);
            var a = origin + new Vector2(i % columns * (cell + 12), i / columns * (height + 12));
            var b = a + new Vector2(cell, height); string who = p.Speaker ?? Host; var color = ColorOf(who);
            list.Fill(a, b, Theme.Color(on ? new(.12f, .19f, .19f, 1) : new(.075f, .108f, .158f, .8f)), 5);
            list.Outline(a, b, Theme.Color(on ? Theme.Good : Theme.Line), 5, on ? 1.5f : 1);
            Portrait.Draw(list, a + new Vector2(12, 12), 72, who, new(on ? Expression.Pleased : Expression.Calm, Centre.Clock));
            float tx = a.X + 98, y = a.Y + 14; list.Text(Fonts.Number, new(tx, y), p.Name, Theme.Color(Theme.Text));
            list.Text(Fonts.Small, new(tx, y + 24), NameOf(who), Theme.Color(color));
            y = Paper.Write(list, Fonts.Small, new(tx, y + 44), cell - 112, p.Description, Theme.Mix(Theme.Dim, Theme.Text, .4f), 16.5f);
            ImGui.SetCursorScreenPos(new(b.X - 142, b.Y - 42));
            if (on)
            {
                list.Text(Fonts.Strong, new(tx, b.Y - 26), "In force", Theme.Color(Theme.Good), new(0, .5f));
                if (Kit.Button($"Withdraw##{p.Id}", new(130, 30))) Centre.Do(p.Name, () => Campaign.Repeal(p.Id));
                continue;
            }
            if (p.ReputationCost > 0)
                Marks.Amount(list, new(tx, b.Y - 26), Mark.Reputation, Units.Count(p.ReputationCost), p.ReputationCost > Campaign.State.Reputation
                    ? Theme.Warning : Theme.Text, Fonts.Small);
            bool free = active < most, rich = p.ReputationCost <= Campaign.State.Reputation;
            if (Kit.Button($"Adopt##{p.Id}", new(130, 30), ButtonKind.Primary, free && rich, !free ? "Withdraw the one in force first"
                : rich ? null : "Not enough reputation to see it through"))
                Centre.Do(p.Name, () => Campaign.Adopt(p.Id));
        }
        EndScroll(origin, (policies.Length + columns - 1) / columns * (height + 12)); Kit.EndPanel();
    }

    // ---- letters --------------------------------------------------------

    private sealed record Letter(string Id, string Title, string When, string? From, IReadOnlyList<(string? Speaker, string Text)> Body);
    private List<Letter> Letters()
    {
        var letters = new List<Letter>();
        if (Campaign.State.Flags.ContainsKey("epilogue") && Campaign.Content.Texts.ContainsKey("epilogue"))
        {
            var t = Campaign.Compose("epilogue"); letters.Add(new("epilogue", t.Title, "", null, t.Paragraphs));
        }
        for (int act = Campaign.State.Act; act >= 1; act--)
        {
            foreach (var (id, done) in Campaign.State.Completed.Where(c =>
                Campaign.Content.Missions.GetValueOrDefault(c.Key) is { Kind: not MissionKind.Contract } m && m.Act == act)
                .OrderByDescending(c => c.Value.TimeSeconds))
            {
                var m = Campaign.Find(id)!;
                letters.Add(new(id, m.Title, Career.Day(done.TimeSeconds), m.Giver,
                    [.. m.Briefing.Select(b => ((string?)null, Services.Keys.Expand(b))), .. m.Debrief.Select(d => ((string?)m.Giver, d))]));
            }
            if (Campaign.Content.Texts.ContainsKey($"act-{act}"))
            {
                var t = Campaign.Compose($"act-{act}"); letters.Add(new($"act-{act}", t.Title, "", null, t.Paragraphs));
            }
        }
        return letters;
    }

    private void DrawLetters(Vector2 min, Vector2 size)
    {
        const float listWidth = 290; var letters = Letters();
        var shown = letters.FirstOrDefault(l => l.Id == _letter) ?? letters.FirstOrDefault();
        var canvas = Kit.BeginPanel("drawer", min, new(listWidth, size.Y), "In the drawer");
        var origin = BeginScroll("letters", min + new Vector2(8, 40), new(listWidth - 12, size.Y - 48));
        var list = Canvas.Window; float y = origin.Y;
        foreach (var l in letters)
        {
            bool chapter = l.From is null; float row = chapter ? 38 : 48; var a = new Vector2(origin.X, y);
            bool on = l == shown;
            if (Kit.Pick("l" + l.Id, a, new(listWidth - 24, row - 2), out float glow)) _letter = l.Id;
            if (on || glow > 0)
                list.Fill(a, a + new Vector2(listWidth - 24, row - 2),
                    Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Raised, on ? 1 : glow * .8f), 4);
            if (chapter)
                list.Text(Fonts.Strong, a + new Vector2(12, 18), Fonts.Strong.Fit(l.Title, listWidth - 48), Theme.Color(Theme.Accent), new(0, .5f));
            else
            {
                Marks.Draw(list, Mark.Letter, a + new Vector2(20, 23), 7.5f, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)), 1.2f);
                list.Text(Fonts.Body, a + new Vector2(38, 16), Fonts.Body.Fit(l.Title, listWidth - 74), Theme.Color(Theme.Text), new(0, .5f));
                list.Text(Fonts.Small, a + new Vector2(38, 33), l.When, Theme.Color(Theme.Dim), new(0, .5f));
            }
            y += row;
        }
        EndScroll(origin, y - origin.Y); Kit.EndPanel();
        if (shown is null) return;
        min.X += listWidth + Gap; size.X -= listWidth + Gap; float width = Math.Min(size.X - 4, 800);
        var area = Kit.BeginArea("letter", min, size); Paper.Leaf(area, min, min + new Vector2(width, size.Y));
        float x = min.X + 40, w = width - 80, ty = min.Y + 30;
        area.Text(Fonts.Big, new(x, ty), Fonts.Big.Fit(shown.Title, w), Theme.Color(Paper.Ink)); ty += 40;
        if (shown.When.Length > 0)
        {
            area.Text(Fonts.Small, new(x, ty), $"{NameOf(shown.From!)}, settled {char.ToLowerInvariant(shown.When[0])}{shown.When[1..]}",
                Theme.Color(Paper.Faded));
            ty += 22;
        }
        area.Rule(new(x, ty), w, Theme.Color(Paper.Rule)); ty += 18;
        origin = BeginScroll("body" + shown.Id, new(x, ty), new(w + 14, min.Y + size.Y - ty - 20), true);
        var page = Canvas.Window; y = origin.Y;
        foreach (var (speaker, text) in shown.Body)
        {
            if (speaker is not null)
            {
                Portrait.Draw(page, new(x, y), 52, speaker);
                y = Math.Max(Paper.Write(page, Fonts.Body, new(x + 68, y + 4), w - 68, text, Paper.Ink, 21), y + 54) + 14;
            }
            else y = Paper.Write(page, Fonts.Body, new(x, y), w, text, Paper.Ink, 21) + 12;
        }
        EndScroll(origin, y - origin.Y); Kit.EndPanel();
    }

    // ---- the book -------------------------------------------------------

    private void DrawLogbook(Vector2 min, Vector2 size)
    {
        var area = Kit.BeginArea("book", min, size); Paper.Leaf(area, min, min + size - new Vector2(4, 0));
        float x = min.X + 28, width = size.X - 60, y = min.Y + 24;
        double S(string name) => Campaign.State.Statistics.GetValueOrDefault(name);
        (string Label, string Value)[] figures = [("Flights", Units.Count(S("flights"))), ("Brought back", Units.Count(S("recoveries"))),
            ("Lost", Units.Count(S("vesselsLost"))), ("Landings", Units.Count(S("landings"))), ("Highest", Units.Distance(S("maxAltitude"))),
            ("Fastest", Units.Speed(S("maxSpeed"))), ("Time flown", Career.Calendar.Duration(S("flightSeconds"))),
            ("Science found", Units.Count(Math.Round(S("scienceEarned")))), ("Jobs done", Units.Count(S("missionsCompleted"))),
            ("Worlds reached", Campaign.State.Visited.Count.ToString())];
        int columns = Math.Max(3, (int)(width / 150)); float cell = width / columns;
        for (int i = 0; i < figures.Length; i++)
        {
            var p = new Vector2(x + i % columns * cell, y + i / columns * 56);
            area.Text(Fonts.Small, p, figures[i].Label, Theme.Color(Paper.Faded));
            area.Text(Fonts.Number, p + new Vector2(0, 17), figures[i].Value, Theme.Color(Paper.Ink));
        }
        y += (figures.Length + columns - 1) / columns * 56 + 10; float[] at = [0, .13f, .36f, .56f, .7f, .83f];
        string[] heads = ["Date", "Craft", "What became of it", "Highest", "Science", "Cost, net"];
        for (int i = 0; i < heads.Length; i++) area.Label(new(x + at[i] * width, y), heads[i], Theme.Color(Paper.Faded));
        y += 18; area.Rule(new(x, y), width, Theme.Color(Paper.Ink)); y += 4;
        var origin = BeginScroll("flights", new(x, y), new(width + 14, min.Y + size.Y - y - 14));
        var list = Canvas.Window; int n = 0;
        if (Campaign.State.Log.Count == 0)
            list.Text(Fonts.Body, origin + new Vector2(0, 18), "The first page is blank. Okafor has already numbered it.",
                Theme.Color(Paper.Faded), new(0, .5f));
        foreach (var e in Enumerable.Reverse(Campaign.State.Log))
        {
            float row = origin.Y + n++ * 27 + 13;
            void Cell(int i, UiFont font, string text, Vector4 color) =>
                list.Text(font, new(x + at[i] * width, row), font.Fit(text, ((i + 1 < at.Length ? at[i + 1] : 1) - at[i]) * width - 10),
                Theme.Color(color), new(0, .5f));
            Cell(0, Fonts.Small, Date(e.EndedAt), Paper.Faded); Cell(1, Fonts.Strong, e.Vessel, Paper.Ink);
            Cell(2, Fonts.Body, Fate(e), e.Outcome == FlightOutcome.Destroyed ? Paper.Red : Paper.Ink);
            Cell(3, Fonts.Body, Units.Distance(e.MaxAltitude), Paper.Ink);
            Cell(4, Fonts.Body, e.Science >= .5 ? Units.Count(Math.Round(e.Science)) : "", Paper.Ink);
            Cell(5, Fonts.Body, Units.Count(Math.Round(e.Cost - e.Recovered)), Paper.Ink);
            list.Rule(new(x, row + 13), width, Theme.Color(Paper.Rule));
        }
        EndScroll(origin, Math.Max(30, n * 27 + 6)); Kit.EndPanel();
    }
    internal static string Fate(FlightLogEntry e) =>
        e.Outcome switch { FlightOutcome.Recovered => "Brought back", FlightOutcome.LeftInOrbit => $"Left around {e.Body}",
        FlightOutcome.LeftOnSurface => $"Left on {e.Body}", FlightOutcome.Destroyed => $"Lost at {e.Body}", FlightOutcome.Gone => "Gone to another star", _ => "Never left the pad" };
}
