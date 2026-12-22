using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.Campaigns;

public enum FacilityStatus { Locked, Available, Running, Dark }

/// <summary>A standing work as the office sees it.</summary>
/// <param name="Price">What opening it would cost now: building it if it is new, and the first month.</param>
/// <param name="Blocked">Why it cannot be opened, or empty.</param>
public sealed record FacilityView(FacilityDefinition Definition, FacilityStatus Status, double Price, string Blocked)
{
    /// <summary>What a month of it costs at present; less than the listed sum while the programme is put on short rations.</summary>
    public double Monthly { get; init; }
}

public enum AgendaKind { Story, Deadline, Opening, Grant, YearEnd, CrewReturn }

/// <summary>Something with a date.</summary>
/// <param name="Subject">Mission or crew id, or the id the story gave the date.</param>
/// <param name="Amount">Crowns: what a grant brings after bills, or, negative, what the year end would take.</param>
public sealed record AgendaEntry(AgendaKind Kind, double AtSeconds, string Text, string Subject = "", double Amount = 0);

/// <summary>What has to be kept running, what it costs, and when things are due.</summary>
public sealed partial class Campaign
{
    private IEnumerable<FacilityDefinition> Running => State.Facilities.Count == 0 ? [] : Content.Facilities.Values.Where(f => State.Facilities.GetValueOrDefault(f.Id));

    /// <summary>Everything that is built, can be built, or is known to be possible one day.</summary>
    public IReadOnlyList<FacilityView> Facilities => Content.Facilities.Values.Select(f =>
    {
        bool open = f.When?.Holds(State, TriggerContext.About("")) ?? true, built = State.Facilities.TryGetValue(f.Id, out bool running); double price = f.Upkeep + (built ? 0 : f.Cost);
        var status = running ? FacilityStatus.Running : !open || f.Body is { } body && !Reachable(body) ? FacilityStatus.Locked : built ? FacilityStatus.Dark : FacilityStatus.Available;
        string blocked = status switch
        {
            FacilityStatus.Running => "Already running.", FacilityStatus.Locked => f.Locked == "" ? "Not possible at present." : f.Locked,
            _ => State.Funds < price ? $"Takes {Units.Count(price)} {Content.Rules.Currency.Name}; the account holds {Units.Count(Math.Floor(State.Funds))}." : "",
        };
        return new FacilityView(f, status, price, blocked) { Monthly = BillFor(f) };
    }).Where(v => v.Status != FacilityStatus.Locked || v.Definition.Locked != "").ToArray();

    /// <summary>What everything running costs at the next grant.</summary>
    public double MonthlyUpkeep => Running.Sum(BillFor);
    private double BillFor(FacilityDefinition f) => Math.Round(f.Upkeep * Pace);

    /// <summary>Builds a facility, or lights one up again, paying the first month in advance.</summary>
    public void OpenFacility(string id)
    {
        var view = Facilities.FirstOrDefault(f => f.Definition.Id == id) ?? throw new InvalidOperationException($"There is no \"{id}\" to open.");
        if (view.Blocked != "") throw new InvalidOperationException(view.Blocked);
        Spend(view.Price, view.Definition.Name); State.Facilities[id] = true; Changed();
        Trigger("facilityOpened", TriggerContext.About(id, view.Status == FacilityStatus.Available ? 1 : 0)); Settle();
    }

    /// <summary>Stops the bills. It stays built.</summary>
    public void CloseFacility(string id)
    {
        if (!State.Facilities.GetValueOrDefault(id)) throw new InvalidOperationException($"\"{id}\" is not running.");
        if (Content.Facilities.TryGetValue(id, out var f) && f.Binding) throw new InvalidOperationException($"{f.Name} cannot be closed.");
        State.Facilities[id] = false; Changed(); Trigger("facilityClosed", TriggerContext.About(id)); Settle();
    }

    /// <summary>The grant arrives, the bills go out, and once a year the Treasury asks for its change.</summary>
    private void PassMonth()
    {
        Pay(new(MonthlyGrant), "Monthly grant");
        foreach (var f in Running.ToArray())
        {
            double bill = f.Binding ? Math.Min(BillFor(f), Math.Max(0, State.Funds)) : BillFor(f);
            // Nothing here can put the account in the red: what cannot be paid for stops.
            if (bill > State.Funds) { State.Facilities[f.Id] = false; Changed(); Notice(new(NoticeKind.Funds, $"{f.Name} has gone dark", 0, f.Id)); Trigger("facilityDark", TriggerContext.About(f.Id)); continue; }
            Spend(bill, f.Name); if (f.Yield is { } yield) Pay(yield * Pace, f.Name);
        }
        State.QuietMonths++; State.Months++;
        Trigger("monthPassed", TriggerContext.About("", State.QuietMonths));
        int left = Content.Rules.YearMonths - State.Months % Content.Rules.YearMonths;
        if (left == 1) Trigger("yearEnding", TriggerContext.About("", Reclaimed));
        if (left != Content.Rules.YearMonths) return;
        double back = Reclaimed; Take(back, "Returned to the Treasury"); Trigger("yearEnd", TriggerContext.About("", back));
    }

    /// <summary>What the Treasury would take back if the books closed today: part of whatever is above the sum that may be carried over.</summary>
    public double Reclaimed => Math.Round(Math.Max(0, State.Funds - CarryOver) * Content.Rules.Reclaim);
    /// <summary>What may be kept past the end of the year without questions.</summary>
    public double CarryOver => Content.Rules.CarryOver * State.Act;

    /// <summary>Everything with a date, soonest first.</summary>
    public IReadOnlyList<AgendaEntry> Agenda
    {
        get
        {
            double month = Content.Rules.MonthDays * Units.DaySeconds; int left = Content.Rules.YearMonths - State.Months % Content.Rules.YearMonths;
            var list = new List<AgendaEntry>
            {
                new(AgendaKind.Grant, State.NextGrantAt, "Monthly grant", "", MonthlyGrant - MonthlyUpkeep),
                new(AgendaKind.YearEnd, State.NextGrantAt + (left - 1) * month, "End of the financial year", "", -Reclaimed),
            };
            foreach (var (id, date) in State.Dates) list.Add(new(AgendaKind.Story, date.AtSeconds, date.Name, id));
            foreach (var m in State.Active.Values) if (m is { Fulfilled: false, DeadlineAt: { } at } && Find(m.Id) is { } mission) list.Add(new(AgendaKind.Deadline, at, mission.Title, m.Id));
            foreach (var m in Content.Dated.Select(m => m.For(State))) if (OpensAt(m) is { } opens && opens > State.TimeSeconds && Promised(m)) list.Add(new(AgendaKind.Opening, opens, m.Title, m.Id));
            foreach (var m in AvailableMissions) if (DueAt(m) is { } due) list.Add(new(AgendaKind.Deadline, due, m.Title, m.Id));
            foreach (var c in State.Crew.Values) if (c.Status == CrewStatus.Injured) list.Add(new(AgendaKind.CrewReturn, c.ReadyAt, c.Name, c.Id));
            return list.Where(e => e.AtSeconds > State.TimeSeconds).OrderBy(e => e.AtSeconds).ThenBy(e => e.Kind).ToArray();
        }
    }
    /// <summary>Only its date keeps this mission from being offered.</summary>
    private bool Promised(Mission m) => !State.Active.ContainsKey(m.Id) && !State.Closed.Contains(m.Id) && !State.Completed.ContainsKey(m.Id) && m.Bodies.All(Reachable)
        && (State.Opened.Contains(m.Id) || !m.Json.Hidden && m.Act <= State.Act && (m.Requires?.Holds(State, TriggerContext.About("")) ?? true));
}
