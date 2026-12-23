using System;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using ImGuiNET;

namespace Game.Client.Flight;

internal enum Drawer { None, Parts, Craft, Log, Computer, Programme }

/// <summary>A tab a campaign adds to the drawer. <paramref name="Draw"/> gets the width to use and leaves the cursor below what it drew.</summary>
internal sealed record DrawerPage(string Title, Func<float> Height, Action<Canvas, float> Draw);

// The drawer on the left: parts to operate, other craft and the flight log.
internal sealed partial class FlightHud
{
    private const float DrawerWidth = 292, DrawerNeeds = 260;
    private static readonly string[] DrawerTabs = ["Parts", "Craft", "Log", "Computer"];
    private Drawer _drawer;
    /// <summary>One more tab, for flights that belong to a campaign.</summary>
    internal DrawerPage? Programme { get; set; }
    /// <summary>Instruments that would find something new if they were used here and now.</summary>
    internal int Readings { get; set; }
    /// <summary>A reading some job is waiting for, that can be taken here.</summary>
    internal string? Wanted { get; set; }

    internal bool DrawerOpen => _drawer != Drawer.None;
    /// <summary>With a pad: the next thing in focus is the first one in the drawer.</summary>
    internal bool LeadsToDrawer { get; set; }
    internal void CloseDrawer() => _drawer = Drawer.None;
    internal void ToggleDrawer(Drawer tab) { _drawer = _drawer == tab ? Drawer.None : tab; _own = null; }

    private void DrawDrawer(FlightSession session, FlightTelemetry t, Vector2 min, float bottom)
    {
        if (_drawer == Drawer.None) return;
        float height = Math.Clamp(DrawerContent(session), 120, bottom - min.Y); var canvas = Kit.BeginPanel("drawer", min, new(DrawerWidth, height));
        ImGui.SetCursorScreenPos(min + new Vector2(10, 9)); _drawer = (Drawer)(1 + Kit.Segmented("tabs", Programme is null ? DrawerTabs : [.. DrawerTabs, Programme.Title], (int)_drawer - 1, DrawerWidth - (Focus.On ? 20 : 50), 26, true));
        // With a pad there is a button for going back, and the names of the pages can use the room.
        if (!Focus.On)
        {
            if (Kit.Hit("close-drawer", min + new Vector2(DrawerWidth - 32, 11), new(22, 22), out _, out float glow)) _drawer = Drawer.None;
            Icons.Draw(canvas, Icon.Close, min + new Vector2(DrawerWidth - 21, 22), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));
        }
        ImGui.SetCursorScreenPos(min + new Vector2(8, 44)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        ImGui.BeginChild("list", new(DrawerWidth - 12, height - 52)); var list = Canvas.Window; Focus.Region(); int first = Focus.Mark();
        switch (_drawer)
        {
            case Drawer.Parts: ListParts(list, session); break;
            case Drawer.Craft: ListCraft(list, session, t); break;
            case Drawer.Log: ListLog(list, session); break;
            case Drawer.Computer: ListPrograms(list, session); break;
            case Drawer.Programme: Programme?.Draw(list, DrawerWidth - 20); break;
        }
        if (LeadsToDrawer) LeadsToDrawer = !Focus.Enter(first);
        ImGui.EndChild(); ImGui.PopStyleVar(2); Kit.EndPanel();
    }

    private float DrawerContent(FlightSession session) => 56 + _drawer switch
    {
        Drawer.Parts => session.Active.Loadout.Parts.Count(p => Operable(p.Definition)) * 30,
        Drawer.Craft => 44 + session.Flyable.Count * 62 + 36, Drawer.Log => 44 + Math.Max(1, session.History.Log.Count + _notes.Count) * 38, Drawer.Computer => _computerUsed, Drawer.Programme => Programme?.Height() ?? 0, _ => 0,
    };

    // ---- parts ----------------------------------------------------------

    private void ListParts(Canvas canvas, FlightSession session)
    {
        const float width = DrawerWidth - 20, height = 30;
        var parts = session.Active.Loadout.Parts.Where(p => Operable(p.Definition));
        foreach (var part in parts.OrderBy(p => p.Definition.Kind).ThenBy(p => p.Definition.Name, StringComparer.Ordinal))
        {
            var min = ImGui.GetCursorScreenPos(); ImGui.PushID(part.Id); var (state, color) = StateOf(session, part);
            _actions.Clear(); if (!session.Active.Loadout.Status[part.Index].Broken) OfferActions(session, part, session.Active.Loadout.Status[part.Index]);
            bool quick = _actions.Count > 0; float button = quick ? 78 : 0;
            if (Kit.Hit("row", min, new(width - button - 4, height - 2), out _, out float glow)) OpenPart(part.Id, min + new Vector2(DrawerWidth + 4, -8));
            if (glow > 0 || part.Id == _part)
                canvas.Fill(min, min + new Vector2(width, height - 2), Theme.Color(Theme.Raised, part.Id == _part ? 1 : glow * .8f), 4);
            PartIcons.Draw(canvas, part.Definition.Kind, min + new Vector2(16, 14), 8, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, glow)));
            float room = width - button - 38;
            canvas.Text(Fonts.Small, min + new Vector2(32, 8), Fonts.Small.Fit(part.Definition.Name, room), Theme.Color(Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, min + new Vector2(32, 21), Fonts.Small.Fit(state, room), Theme.Color(color), new(0, .5f));
            if (quick)
            {
                ImGui.SetCursorScreenPos(min + new Vector2(width - button, 3)); var a = _actions[0];
                string label = a.Label == "Take a reading" ? "Read" : a.Label;
                if (Kit.Button(label + "##quick", new(button - 2, 23), a.Primary ? ButtonKind.Primary : ButtonKind.Normal, a.Ready, a.Tip)) a.Do();
            }
            ImGui.SetCursorScreenPos(min + new Vector2(0, height)); ImGui.Dummy(new(1, 0)); ImGui.PopID();
        }
    }

    // ---- craft ----------------------------------------------------------

    private void ListCraft(Canvas canvas, FlightSession session, FlightTelemetry t)
    {
        const float width = DrawerWidth - 20; int debris = session.Crafts.Count(c => c.IsDebris);
        foreach (var craft in session.Flyable) CraftRow(canvas, session, craft, width);
        var min = ImGui.GetCursorScreenPos(); bool show = ShowDebris;
        string count = debris switch { 0 => "No debris about", 1 => "1 piece of debris", _ => $"{debris} pieces of debris" };
        canvas.Text(Fonts.Small, min + new Vector2(8, 17), count, Theme.Color(Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Small, min + new Vector2(width - 50, 17), "Show", Theme.Color(Theme.Dim), new(1, .5f));
        ImGui.SetCursorScreenPos(min + new Vector2(width - 44, 6));
        if (Kit.Toggle("debris", ref show, "Marks debris in the scene")) ShowDebris = show;
        canvas.Text(Fonts.Small, min + new Vector2(8, 46),
            $"{KeyOf(GameAction.PreviousCraft)} and {KeyOf(GameAction.NextCraft)} switch between craft", Theme.Color(Theme.Faint), new(0, .5f));
        ImGui.SetCursorScreenPos(min + new Vector2(0, 60)); ImGui.Dummy(new(1, 0));
    }

    private void CraftRow(Canvas canvas, FlightSession session, FlightCraft craft, float width)
    {
        var min = ImGui.GetCursorScreenPos(); ImGui.PushID(craft.VesselName);
        bool own = craft == session.Active, target = session.Target == craft.VesselName; const float height = 60;
        canvas.Fill(min, min + new Vector2(width, height - 4),
            Theme.Color(own ? new Vector4(.13f, .175f, .235f, .95f) : new Vector4(.07f, .1f, .145f, .8f)), 4);
        if (own) canvas.Fill(min + new Vector2(0, 6), min + new Vector2(3, height - 10), Theme.Color(Theme.Accent), 1.5f);
        canvas.Text(Fonts.Strong, min + new Vector2(12, 13), Fonts.Strong.Fit(craft.VesselName, width - 100),
            Theme.Color(target ? Theme.Target : Theme.Text), new(0, .5f));
        var vessel = session.VesselOf(craft); double now = session.Clock.CurrentSeconds;
        double away = (vessel.AbsolutePosition(now) - session.Vessel.AbsolutePosition(now)).Length;
        string where = own ? "You are flying this"
            : vessel.Parent == session.Vessel.Parent ? $"{Format.Distance(away)} away" : $"Near {vessel.Parent.Name}";
        canvas.Text(Fonts.Small, min + new Vector2(width - 10, 13), where, Theme.Color(Theme.Dim), new(1, .5f)); float x = 10;
        void Action(string label, float w, Action act, bool ready = true, string? tip = null)
        {
            ImGui.SetCursorScreenPos(min + new Vector2(x, 27)); if (Kit.Button(label, new(w, 23), enabled: ready, tip: tip)) act(); x += w + 6;
        }
        string? problem = session.RecoveryProblem(craft);
        if (own) Action("Recover", 84, () => Commands?.Recover(), problem is null, problem ?? "End the flight and bring the craft home.");
        else
        {
            Action("Fly", 60, () => session.SwitchTo(craft.VesselName));
            Action(target ? "Clear target" : "Target", 88, () => session.Target = target ? null : craft.VesselName);
            Action(problem is null ? "Recover" : "Terminate", 84, () => Commands?.Remove(craft.VesselName), tip: problem is null ? "Bring it home."
                : "Removes the craft for good.");
        }
        ImGui.SetCursorScreenPos(min + new Vector2(0, height)); ImGui.Dummy(new(1, 0)); ImGui.PopID();
    }

    // ---- log ------------------------------------------------------------

    private void ListLog(Canvas canvas, FlightSession session)
    {
        const float width = DrawerWidth - 24; var calendar = CalendarOf(session); ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos());
        if (Kit.Button("Flight summary", new(width, 28), tip: $"Figures and records of this flight ({KeyOf(GameAction.FlightLog)})")) Commands?.ShowSummary();
        ImGui.Dummy(new(1, 8));
        var log = Record(session).ToList();
        if (log.Count == 0)
        {
            canvas.Text(Fonts.Small, ImGui.GetCursorScreenPos() + new Vector2(4, 8), "Nothing has happened yet.", Theme.Color(Theme.Dim),
                new(0, .5f));
            return;
        }
        for (int i = log.Count - 1; i >= 0; i--) LogLine(canvas, calendar, log[i], width);
    }

    private const float LogText = 62;
    internal static void LogLine(Canvas canvas, Calendar calendar, FlightLogLine line, float width)
    {
        var min = ImGui.GetCursorScreenPos(); var text = Fonts.Small.Wrap(line.Text, width - LogText);
        canvas.Text(Fonts.Small, min + new Vector2(4, 9), calendar.Clock(line.MissionSeconds), Theme.Color(Theme.Faint), new(0, .5f));
        bool bad = line.Kind is FlightEventKind.Destroyed or FlightEventKind.PartFailed or FlightEventKind.StructuralFailure or FlightEventKind.ChuteTorn;
        var color = bad ? Theme.Danger : line.Own ? Theme.Text : Theme.Dim;
        for (int i = 0; i < text.Count; i++) canvas.Text(Fonts.Small, min + new Vector2(LogText, 9 + i * 16), text[i], Theme.Color(color), new(0, .5f));
        ImGui.Dummy(new(width, text.Count * 16 + 6));
    }
}
