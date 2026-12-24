using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Client.Visuals;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Craft;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens;

/// <summary>Somebody who goes along on a flight, sees every tick of it and answers for saving and starting over.
/// Without one a flight stands alone and uses the sandbox's own saves.</summary>
internal interface IFlightCompanion : IDisposable
{
    void Ticked(FlightSession session);
    void Update(double seconds);
    void QuickSave();
    void QuickLoad();
    bool CanRevert { get; }
    void Revert();
    /// <summary>Undoes the flight and goes back to where the craft was chosen.</summary>
    void Abandon();
    /// <summary>Puts everything away as it is and leaves for the title screen.</summary>
    void SaveAndQuit();
    /// <summary>What the flight means so far, for the summary.</summary>
    SummaryPage? Page(FlightSession session);
    /// <summary>See <see cref="IScreen.Keep"/> and <see cref="IScreen.WaysOn"/>.</summary>
    Kept Keep(bool proven) => default;
    /// <summary>The same without waiting for the disk.</summary>
    Task<Kept> KeepSoon() => Task.FromResult<Kept>(default);
    IEnumerable<WayOn> WaysOn() => [];
}

/// <summary>Flying: owns the session and wires it to view, HUD, map and audio.</summary>
internal sealed partial class FlightScreen : IScreen
{
    private const double FineShare = 1.0 / 3, ThrottlePerSecond = .6;
    private readonly GameServices _services;
    private readonly FlightView _view;
    private readonly IMouse? _mouse; private double _frameSeconds;
    internal FlightSession Session { get; private set; }
    internal FlightCamera Camera { get; } = new();
    internal EventCamera Watch { get; } = new();
    internal MapView Map { get; }
    internal FlightHud Hud { get; }
    internal OverlayStack Overlays { get; }
    internal bool MapOpen { get; private set; }
    /// <summary>Takes the craft back to where it was built; null when it did not come from there.</summary>
    internal Action? ReturnToHangar { get; init; }
    /// <summary>Whether another flight was loaded since. The hangar then still has the craft that was built last, which is not this one.</summary>
    internal bool IsAnotherFlight { get; private set; }
    /// <summary>Where the summary's last button leads, with the finished flight. Null goes to the title screen.</summary>
    internal Action<FlightSummary>? ReturnToCentre { get; set; }
    /// <summary>What the sandbox calls that place.</summary>
    internal string ReturnLabel { get; init; } = "Hangar";
    /// <summary>Set for flights that belong to a campaign.</summary>
    internal IFlightCompanion? Companion { get; set; }
    /// <summary>A stray the craft is going by, for whoever draws it or looks at it.</summary>
    internal StrayBeside? Passing { set { _view.Passing = value; Watch.Passing = value; } }

    internal FlightScreen(GameServices services, FlightSession session)
    {
        _services = services; _view = new(services); Map = new(services); Hud = new(services); Overlays = new(services); Session = session; Map.Attach(Hud);
        Hud.Coach = new(services.Content, services.Settings.LearnedHints) { Enabled = services.Settings.ShowHints && !services.IsCapture };
        Hud.Coach.Learned += _ => { if (!_services.IsCapture) _services.Settings.Save(); };
        Hud.MeetWith = MeetWith; Map.TakeOver = Dock; Map.LookAt = WatchEvent; Hud.Commands = new(() => ShowSummary(), () => ShowSummary(), AskToRemove);
        Camera.Distance = Math.Max(12, session.Active.Loadout.HeightMeters * 2.2); session.EventRaised += OnEvent; Hud.Listen(session);
        if ((session.Vessel.Mode == VesselMode.Landed || session.Start is not null) && session.MissionSeconds < 1) _launch = session.Save();
        _mouse = services.Input.Mice.Count > 0 ? services.Input.Mice[0] : null;
        if (_mouse is not null) _mouse.Scroll += OnScroll;
    }
    internal static FlightSession StockFlight(GameServices s, LaunchKind launch) =>
        new(s.Content, StartPlan.Home(s.Content), s.Parts.Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), launch);

    private void OnEvent(FlightEvent e)
    {
        Hud.On(e, Session); _services.Audio.On(e);
        // The craft needs its pilot.
        if (e.Kind is FlightEventKind.Destroyed or FlightEventKind.PartFailed or FlightEventKind.Overheating && e.Subject == Session.Active.VesselName) Watch.Stop();
    }
    private void OnScroll(IMouse mouse, ScrollWheel wheel)
    {
        if (!_services.PointerFree) return; if (MapOpen) Map.Scroll(wheel.Y); else if (Watch.Active) Watch.Scroll(wheel.Y); else Camera.Scroll(wheel.Y);
    }
    internal void ToggleMap() { MapOpen = !MapOpen; Watch.Stop(); }
    internal void PlanTrip() { if (!MapOpen) { ToggleMap(); Map.ShowTrip(true); } else Map.ShowTrip(!Map.TripOpen); }
    /// <summary>Out of the map, with everything set for the last hundred metres.</summary>
    internal void Dock()
    {
        if (MapOpen) ToggleMap(); if (!Session.Controls.Rcs) Session.ToggleThrusters(); if (Session.Telemetry.Docking is not null) Session.Controls.Sas = SasMode.Dock;
    }
    internal void MeetWith(string craft) { if (!MapOpen) ToggleMap(); Map.TravelTo(Session, craft); }
    internal void WatchEvent() { MapOpen = false; Watch.Toggle(Session); }

    // ---- per tick and per frame -----------------------------------------

    public void FixedTick()
    {
        if (!_services.IsCapture) { if (Overlays.Any) return; ReadStick(); } else if (_services.Pad.InUse) ReadStick();
        Session.Tick(); _view.Tick(Session); Companion?.Ticked(Session);
    }

    private void ReadStick()
    {
        double fine = Hud.FineControl ? FineShare : 1; var c = Session.Controls;
        double Axis(GameAction plus, GameAction minus) => ((_services.Held(plus) ? 1 : 0) - (_services.Held(minus) ? 1 : 0)) * fine;
        c.Pitch = Axis(GameAction.PitchUp, GameAction.PitchDown); c.Yaw = Axis(GameAction.YawLeft, GameAction.YawRight);
        c.Roll = Axis(GameAction.RollLeft, GameAction.RollRight);
        var push = new Vec3d(Axis(GameAction.TranslateRight, GameAction.TranslateLeft), Axis(GameAction.TranslateForward, GameAction.TranslateBack), Axis(GameAction.TranslateUp, GameAction.TranslateDown));
        ReadPad(fine, ref push);
        // Next to a port the keys mean what the docking instrument shows, whichever side of the craft the port is on.
        c.Translate = FlightHud.Close(Session.Telemetry) is null ? push : Session.FromPort(push);
        double throttle = Axis(GameAction.ThrottleUp, GameAction.ThrottleDown);
        if (throttle != 0) c.Throttle = Math.Clamp(c.Throttle + throttle * ThrottlePerSecond * FlightSession.TickSeconds, 0, 1);
    }

    public void Update(double frameSeconds)
    {
        _frameSeconds = frameSeconds; UpdatePad(frameSeconds);
        if (_mouse is not null)
        {
            if (MapOpen) Map.Turn(_mouse, _services.PointerFree);
            else if (Watch.Active) Watch.Turn(_mouse, _services.PointerFree, _services.Settings);
            else Camera.Update(_mouse, _services.PointerFree, _services.Settings);
        }
        if (Hud.Coach is { } coach) { if (!_services.IsCapture) coach.Enabled = _services.Settings.ShowHints; coach.Planning = MapOpen && (Map.TripOpen || Map.SelectedNode >= 0); coach.Update(Session, MapOpen); }
        _services.Audio.Flight(Session, Session.Paused || Overlays.Any, cameraDistance: Camera.Distance);
        Companion?.Update(frameSeconds); if (!_services.IsCapture) { WatchForTheEnd(frameSeconds); SaveNowAndThen(frameSeconds); }
    }

    // ---- not losing it --------------------------------------------------

    private const double SecondsBetweenSaves = 180; private double _unsaved; private string? _saveProblem; private Task<Kept>? _saving;
    public string Called => "you were flying";
    public string Details => $"{(Companion is null ? "sandbox" : "career")}, {SaveStore.SituationOf(Session)}, {Session.MissionSeconds:0} s into the flight, {Session.Crafts.Count} craft, "
        + $"warp {Session.AppliedWarp:0}{(MapOpen ? ", map open" : "")}{(Watch.Active ? ", watching an event" : "")}{(Overlays.Top is { } top ? $", {top.GetType().Name}" : "")}";

    /// <summary>A wreck is not worth a save: it would only take the place of the last one that is.</summary>
    private bool WorthSaving => Session.Active.Condition != HullCondition.Destroyed && Session.MissionSeconds > 0;
    public Kept Keep(bool proven)
    {
        // An older state must not arrive after this one.
        _saving?.Wait(); if (!WorthSaving) return default; if (Companion is { } companion) return companion.Keep(proven);
        return Attempt(() => GameFlow.Saves.Write(Session, "Autosave", SaveStore.AutoSave, proven));
    }
    private static Kept Attempt(Action save)
    {
        try { save(); return new(true, null); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"Autosave: {ex}"); if (!SafeFile.IsFileError(ex)) Watchman.Report(ex);
            return new(true, $"Could not save, because {SafeFile.Say(ex)}");
        }
    }
    private Task<Kept> KeepSoon()
    {
        if (!WorthSaving) return Task.FromResult<Kept>(default); if (Companion is { } companion) return companion.KeepSoon();
        (string Path, string Text) made = default; var composed = Attempt(() => made = GameFlow.Saves.Compose(Session, "Autosave", SaveStore.AutoSave));
        return composed.Saved ? Task.Run(() => Attempt(() => SaveStore.Put(made.Path, made.Text))) : Task.FromResult(composed);
    }
    private void SaveNowAndThen(double seconds)
    {
        if (_saving is { IsCompleted: true } done)
        {
            _saving = null; string? problem = done.Result.Problem;
            if (problem is not null && problem != _saveProblem) Hud.Notify(problem, Theme.Danger, 8);
            _saveProblem = problem;
        }
        if (Session.Paused || Overlays.Any || (_unsaved += seconds) < SecondsBetweenSaves) return; _unsaved = 0; _saving = KeepSoon();
    }

    public IEnumerable<WayOn> WaysOn()
    {
        if (Companion is { } companion) return companion.WaysOn();
        var ways = GameFlow.Saves.WaysOn(_services).ToList();
        if (_launch is { } start) ways.Add(new(FromTheGround ? "Back to the launch" : "Back to the start", FromTheGround ? "The flight as it was before liftoff" : "The flight as it began",
            () => { _services.App.Show(new FlightScreen(_services, FlightSession.Load(_services.Content, start)) { ReturnToHangar = ReturnToHangar, ReturnToCentre = ReturnToCentre, ReturnLabel = ReturnLabel }); return null; }, "launch"));
        if (ReturnToHangar is { } back) ways.Add(new("Back to the hangar", IsAnotherFlight ? "The craft you built last" : "The craft as it was before the launch", () => { back(); return null; }));
        return ways;
    }

    public void Render(double alpha)
    {
        // On the map the lines are those of the last tick. An event is watched from where it was then, too.
        var vessel = Session.Vessel; if (MapOpen || Watch.Active) alpha = 1; Hud.Alpha = alpha;
        Camera.Focus = FlightView.FocusPosition(Session, vessel, alpha); Camera.Up = Session.Telemetry.Up;
        Camera.Axis = vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY;
        KeepAboveGround(Camera, vessel.Parent, alpha);
        if (MapOpen) Map.Frame(Session, _frameSeconds); else Watch.Frame(Session, _frameSeconds);
        if (Watch.Active) KeepAboveGround(Watch.Camera, vessel.Parent, alpha);
        _view.Draw(Session, MapOpen ? Map.Camera : Watch.Active ? Watch.Camera : Camera, alpha, MapOpen);
        _view.Finish();
    }

    private void KeepAboveGround(FlightCamera camera, Engine.Sim.CelestialBody body, double alpha)
    {
        double time = FlightView.TimeAt(Session, alpha);
        Vec3d local = camera.Position - body.AbsolutePosition(time), fixedDirection = (body.Rotation?.ToBodyFixed(local, time) ?? local).Normalized();
        double floor = body.SurfaceRadiusAt(fixedDirection) + 1; if (body.SeaLevelAltitude is { } sea && local.Length < body.Radius + sea + 30) floor = Math.Max(floor, body.Radius + sea + .8 + SeaRide.Of(Session).HeightAt(body, fixedDirection));
        if (local.Length < floor) camera.Focus += local.Normalized() * (floor - local.Length);
    }

    public void DrawUi(double frameSeconds)
    {
        var size = ImGui.GetIO().DisplaySize; bool instruments = Hud.Visible; Hud.Covered = Overlays.Any;
        if (MapOpen) Map.DrawUi(Session, Hud, frameSeconds);
        Hud.Planning = MapOpen && Map.SelectedNode == 0; Hud.BurnTold = MapOpen && Map.TripOpen; Hud.World = MapOpen ? null : new MapProjection(Camera.State, size);
        DrawPad(size);
        Hud.TopInset = _inset; Hud.Panels.Hands = _hands && _services.Pad.InUse; if (!MapOpen) Watch.DrawUi(_services, Session, size, frameSeconds); Hud.Offer = Watch.Offer(_services, Session, frameSeconds);
        Hud.Visible &= !Watch.Active; Hud.Draw(Session, MapOpen, frameSeconds); Hud.Visible = instruments; if (MapOpen) Map.DrawBurns(Overlays.Any);
        if (_services.Pad.InUse && !Overlays.Any && _services.Ui.PadPointer is { } at) PadPointer.Draw(Canvas.Foreground, at, _services.Ui.PadPress);
        Overlays.Draw(frameSeconds);
    }

    // ---- keys -----------------------------------------------------------

    public void KeyDown(Key key)
    {
        if (Overlays.KeyDown(key)) return;
        if (key == Key.Escape) { if (Hud.PartOpen) Hud.ClosePart(); else Overlays.Push(new PauseMenu(this)); return; }
        if (_services.Keys.ActionFor(key) is { } action) Do(action);
    }
    private void Do(GameAction action)
    {
        if (FlyKey(action) || DeviceKey(action)) return;
        switch (action)
        {
            case GameAction.Help: Overlays.Push(new HelpOverlay()); break;
            case GameAction.ToggleMap: ToggleMap(); break;
            case GameAction.NextFocus when MapOpen: Map.NextFocus(Session); break;
            case GameAction.WatchEvent: WatchEvent(); break;
            case GameAction.PlanTrip: PlanTrip(); break;
            case GameAction.NextTarget: if (!Session.NextTarget()) Hud.Notify($"No other craft at {Session.Vessel.Parent.Name}", Theme.Warning); break;
            case GameAction.NextPort: if (!Session.NextTargetPort()) Hud.Notify(Session.TargetCraft is null ? "Target a craft first" : "There is no other port that fits", Theme.Warning); break;
            case GameAction.Pause: Session.Paused = !Session.Paused; break;
            case GameAction.WarpUp: Session.ChangeWarp(1); break;
            case GameAction.WarpDown: Session.ChangeWarp(-1); break;
            case GameAction.WarpStop: Session.CancelWarp(); Session.RequestedWarp = 1; break;
            case GameAction.PreviousCraft: Session.SwitchCraft(-1); break;
            case GameAction.NextCraft: Session.SwitchCraft(1); break;
            case GameAction.PartList: Hud.ToggleDrawer(Drawer.Parts); break;
            case GameAction.Computer: Hud.ToggleDrawer(Drawer.Computer); break;
            case GameAction.FlightLog: ShowSummary(); break;
            case GameAction.ShowEverything: Hud.Visible = true; Hud.Panels.Everything = !Hud.Panels.Everything; break;
            case GameAction.ToggleHud: Hud.Visible = !Hud.Visible; break;
            case GameAction.QuickSave: QuickSave(); break;
            case GameAction.QuickLoad: QuickLoad(); break;
            case GameAction.Programme when Companion is not null: Hud.ToggleDrawer(Drawer.Programme); break;
        }
    }

    private bool FlyKey(GameAction action)
    {
        var c = Session.Controls;
        switch (action)
        {
            case GameAction.Stage: Session.Stage(); return true;
            case GameAction.ThrottleFull: c.Throttle = 1; return true;
            case GameAction.ThrottleCut: c.Throttle = 0; return true;
            case GameAction.ToggleSas: c.Sas = c.Sas == SasMode.Off ? SasMode.Hold : SasMode.Off; return true;
            case GameAction.FineControl: Hud.FineControl = !Hud.FineControl; return true;
            case GameAction.CycleSpeedFrame: FlightHud.CycleFrame(Session); return true;
            default: return false;
        }
    }

    private bool DeviceKey(GameAction action)
    {
        switch (action)
        {
            case GameAction.ToggleGear: Session.ToggleGear(); return true;
            case GameAction.ToggleRcs: Session.ToggleThrusters(); return true;
            case GameAction.ToggleLights: Session.ToggleLights(); return true;
            case GameAction.DeployParachutes: Session.DeployParachutes(); return true;
            case GameAction.ToggleSolarPanels: Session.ToggleSolarPanels(); return true;
            default: return false;
        }
    }

    /// <summary>The moment that was last put away in a save, so that leaving at that very moment needs no warning.</summary>
    private long? _savedAt;
    internal void Saved() => _savedAt = Session.Clock.TickCount;
    internal bool IsSaved => _savedAt == Session.Clock.TickCount;
    internal void QuickSave()
    {
        if (Companion is { } companion) { companion.QuickSave(); return; }
        var kept = Attempt(() => _quicksaved = GameFlow.Saves.Write(Session, "Quicksave", SaveStore.QuickSave).Written);
        if (kept.Saved) Saved(); Hud.Notify(kept.Problem ?? "Quicksaved", kept.Saved ? Theme.Good : Theme.Danger);
    }
    internal void QuickLoad()
    {
        if (Companion is { } companion) { companion.QuickLoad(); return; }
        if (GameFlow.Saves.Find(SaveStore.QuickSave) is not { } entry) { Hud.Notify("There is no quicksave yet", Theme.Warning); return; }
        if (GameFlow.Load(_services, GameFlow.Saves, entry, Overlays, session =>
        {
            // The launch of this flight is not the launch of that one.
            if (entry.Written != _quicksaved) { _launch = null; IsAnotherFlight = true; }
            Resume(session); Hud.Notify("Quicksave loaded", Theme.Good);
        }) is { } problem) Hud.Notify(problem, Theme.Danger);
    }

    // ---- ending a flight ------------------------------------------------

    private const double SettleBeforeSummary = 3, LongEnoughToMention = 1000;
    private double _ended; private bool _summarised; private readonly HashSet<FlightRecordKind> _records = [];

    /// <summary>Brings the summary up by itself after a crash or a landing at home, once the dust has settled.</summary>
    private void WatchForTheEnd(double seconds)
    {
        if (Overlays.Any || Session.Paused) return; bool lost = Session.Active.Condition == HullCondition.Destroyed;
        // Whatever is flying again has an end of its own to come.
        if (_summarised && !lost && Session.Vessel.Mode != VesselMode.Landed) _summarised = false; if (_summarised) return;
        bool home = Session.RecoveryProblem(Session.Active) is null
            && Session.Climb > (Companion is null ? LongEnoughToMention : 100);
        _ended = lost || home ? _ended + seconds : 0; if (_ended >= SettleBeforeSummary) ShowSummary();
    }

    internal void ShowSummary()
    {
        bool lost = Session.Active.Condition == HullCondition.Destroyed, recoverable = Session.RecoveryProblem(Session.Active) is null
            && Session.MissionSeconds > 0;
        var summary = FlightSummary.Of(Session);
        _summarised |= lost || recoverable;
        if (summary.Ending != FlightEnding.UnderWay && Session.MissionSeconds > 0 && Session.CountsForRecords) _records.UnionWith(FlightRecordBook.Enter(_services, summary));
        var next = lost ? Session.Flyable.FirstOrDefault() : null; Action carryOn = next is null ? () => { } : () => Session.SwitchTo(next.VesselName);
        string way = Companion is not null ? "Space centre" : ReturnToCentre is not null ? ReturnLabel : "Title screen"; Action leave = () => Leave(recoverable);
        // A career keeps what is still out there. The sandbox does not.
        if (Companion is null && !lost && !recoverable && Session.MissionSeconds > 0) leave = () => Overlays.Push(new ConfirmOverlay("Leave the flight?", "Anything since your last save is lost.", "Leave", () => Leave(false)));
        var choices = new SummaryChoices(CanRevert ? Revert : null, leave, recoverable ? "Recover craft" : way, carryOn,
            lost ? next is null ? "Keep watching" : $"Fly {next.VesselName}" : "Keep flying", RevertLabel);
        Overlays.Push(new FlightSummaryOverlay(summary, choices, Hud.CalendarOf(Session), _records,
            Companion?.Page(Session)));
    }
    private void Leave(bool recovered)
    {
        var summary = FlightSummary.Of(Session, recovered);
        if (ReturnToCentre is { } home) home(summary); else GameFlow.QuitToMenu(_services);
    }

    private void AskToRemove(string craft)
    {
        if (Session.Crafts.FirstOrDefault(c => c.VesselName == craft) is not { } found) return; bool home = Session.RecoveryProblem(found) is null;
        Overlays.Push(new ConfirmOverlay(home ? $"Recover {craft}?" : $"Terminate {craft}?", home
            ? "A truck drives out and brings it back to the shed." : "It is struck from the register, and so is anyone aboard. There is no undo.",
            home ? "Recover" : "Terminate", () => Session.RemoveCraft(craft)));
    }

    /// <summary>For a craft that wakes up far from everything: looks past it at what it falls round, with two suns side by side.</summary>
    internal void FaceTheSuns()
    {
        var centre = Session.Vessel.Parent; double now = Session.Clock.CurrentSeconds; if (!centre.IsBarycentre || centre.Children.OrderByDescending(b => b.GravitationalParameter).Take(2).ToArray() is not [var one, var other]) return;
        Vec3d apart = FlightCameraFrame.Upright(Session.Telemetry.Up, centre.Rotation?.SpinAxis ?? Vec3d.UnitY).Conjugate().Rotate(one.AbsolutePosition(now) - other.AbsolutePosition(now)); (Camera.Yaw, Camera.Pitch) = (Math.Atan2(-apart.Z, apart.X), 1.42); Camera.Distance *= .8;
    }

    /// <summary>State before liftoff, kept so the flight can be flown again.</summary>
    private string? _launch;
    /// <summary>When this flight was last quicksaved.</summary>
    private DateTime? _quicksaved;
    internal bool CanRevert => Session.MissionSeconds > 0 && (Companion?.CanRevert ?? _launch is not null);
    internal void Revert()
    {
        if (Companion is { } companion) { companion.Revert(); return; }
        if (_launch is null) return; Resume(FlightSession.Load(_services.Content, _launch)); Hud.Notify(Session.Start is null or { Way: StartWay.Pad } ? "Back on the pad" : "Back to the start");
    }
    /// <summary>Whether there is a liftoff to go back before. A flight of the sandbox may have begun in orbit, or on the way down.</summary>
    internal bool FromTheGround => Session.Start is null or { OnTheGround: true };
    internal string RevertLabel => FromTheGround ? "Revert to launch" : "Back to the start";

    /// <summary>Carries on with another session: the old one is let go of completely, along with its sounds and effects.</summary>
    internal void Resume(FlightSession session)
    {
        Session.EventRaised -= OnEvent; Session = session; session.EventRaised += OnEvent; Hud.Meet(session); Hud.Listen(session);
        _services.Audio.StopFlight(); _view.Tick(session); Watch.Stop(); _ended = 0; _summarised = false; _records.Clear();
    }

    public void Dispose()
    {
        Companion?.Dispose(); Session.EventRaised -= OnEvent; Hud.Listen(null); Overlays.Clear(); Map.Dispose(); Kit.KeyboardNavigation(false); if (_mouse is not null) _mouse.Scroll -= OnScroll;
        _services.Audio.StopFlight(); _view.Dispose();
    }
}
