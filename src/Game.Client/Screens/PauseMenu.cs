using System;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Screens;

internal sealed class PauseMenu(FlightScreen flight) : Overlay
{
    internal override string Title => "Paused";
    internal override Vector2 Size => new(420, flight.ReturnToHangar is null ? 526 : 572);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var services = stack.Services; var session = flight.Session; canvas.Text(Fonts.Strong, min + new Vector2(0, 2), session.Active.VesselName, Theme.Color(Theme.Accent)); canvas.Text(Fonts.Small, min + new Vector2(size.X, 3), Calendar.For(session.System, session.World).Elapsed(session.MissionSeconds), Theme.Color(Theme.Dim), new(1, 0)); canvas.Text(Fonts.Small, min + new Vector2(0, 24), SaveStore.SituationOf(session), Theme.Color(Theme.Dim));
        float y = min.Y + 50; bool Item(string label, bool enabled = true, string? detail = null) { ImGui.SetCursorScreenPos(new(min.X - 10, y)); y += 46; return Kit.MenuItem(label, size.X + 20, detail, enabled); }
        if (Item("Resume")) stack.Pop();
        if (Item("Save game", session.Active.Condition != HullCondition.Destroyed)) stack.Push(new SavesOverlay(GameFlow.Saves, flight));
        if (Item("Load game")) stack.Push(new SavesOverlay(GameFlow.Saves));
        if (Item("Revert to launch", flight.CanRevert)) stack.Push(new ConfirmOverlay("Revert to launch?", "The flight goes back to the moment before liftoff. Everything since then is undone.", "Revert", () => { stack.Clear(); flight.Revert(); }));
        if (flight.ReturnToHangar is { } back && Item("Revert to hangar"))
            stack.Push(new ConfirmOverlay("Revert to hangar?", "The craft goes back to the hangar as it was before launch. This flight is undone.", "Revert", back));
        if (Item("Flight summary")) { stack.Clear(); flight.ShowSummary(); }
        if (Item("Settings")) stack.Push(new SettingsOverlay(services)); if (Item("Controls")) stack.Push(new HelpOverlay());
        if (Item("Quit to title")) stack.Push(new ConfirmOverlay("Quit to title?", "Anything since your last save is lost.", "Quit", () => GameFlow.QuitToMenu(services)));
    }
}
