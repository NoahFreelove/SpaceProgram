using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Sim;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Flight;

/// <summary>The map: orbits, markers, encounters and maneuver planning drawn over the shared 3D scene.</summary>
/// <remarks>Lines are drawn by the interface rather than the scene renderer so that they can fade, dash
/// and pass dimly behind planets, and so that exactly what is drawn can be clicked.</remarks>
internal sealed partial class MapView(GameServices services)
{
    private const float PickDistance = 11;

    /// <summary>One clickable thing on the map. <paramref name="Time"/> marks a moment, <paramref name="Object"/> a body or craft.</summary>
    private sealed record Mark(string Key, Vector2 At, string Title, string Detail, Vector4 Color, double? Time = null, string? Object = null, PlannedLeg? Leg = null);

    private readonly List<Mark> _marks = []; private readonly List<(Vector2 Min, Vector2 Max)> _taken = []; private readonly List<(Vec3d Center, double Radius)> _solids = []; private readonly List<(Vector2 At, string Text, Vector4 Color, bool Under, bool Strong)> _tags = [];
    private readonly List<LinePoint> _line = [], _scratch = []; private Vector2[] _points = new Vector2[1024]; private uint[] _tints = new uint[1024];
    private TrajectoryPlan? _plan; private ClosestApproach? _approach; private (FlightSession? Session, int Revision, string Parent, string? Target, OrbitalElements Orbit) _planKey; private int _planAge;
    private int _node = -1, _grab = -1; private bool _moving; private string? _picked; private double _goal, _time; private Vec3d _drift; private string? _followed; private bool _framed;

    internal FlightCamera Camera { get; } = new() { Distance = 4e6, Pitch = .7, Yaw = .35, MinDistance = 500 };
    /// <summary>Body or vessel name the camera follows; null follows the active craft's parent.</summary>
    internal string? Focus { get; private set; }
    /// <summary>Index of the maneuver node being edited, or -1.</summary>
    internal int SelectedNode { get => _node; set => _node = value; }
    /// <summary>Trajectory shown right now, including planned burns.</summary>
    internal TrajectoryPlan? Trajectory => _plan;

    // ---- camera ---------------------------------------------------------

    /// <summary>Glides the camera to a body or craft.</summary>
    internal void FocusOn(FlightSession session, string name)
    {
        double time = session.Clock.CurrentSeconds; Focus = name; if (Locate(session, name, time) is not { } at) { Focus = null; return; }
        double size = session.System.Bodies.FirstOrDefault(b => b.Name == name)?.Radius ?? 0; _goal = size > 0 ? Math.Clamp(_goal, size * 3.2, size * 400) : Math.Clamp(_goal, 2000, 5e7); _ = at;
    }
    internal void NextFocus(FlightSession session)
    {
        var names = new List<string> { session.Vessel.Parent.Name, session.Active.VesselName }; if (session.Target is { } target) names.Add(target);
        names.AddRange(session.System.Bodies.Where(b => !b.IsBarycentre).Select(b => b.Name)); names = names.Distinct().ToList(); FocusOn(session, names[(names.IndexOf(Focus ?? names[0]) + 1) % names.Count]);
    }
    /// <summary>The pointer is on a handle of a burn, which a wheel or a step of the cross moves by one notch.</summary>
    internal bool OnHandle { get; private set; }
    internal void Notch(int by) => _notch = by;
    private int _notch;
    internal void Scroll(float notches) { double from = _goal > 0 ? _goal : Camera.Distance; _goal = Math.Clamp(from * Math.Pow(Notch(notches > 0 ? from * .999 : from * 1.001), -notches), 500, Furthest); }
    internal void Turn(IMouse mouse, bool allowed) { double yaw = Camera.Yaw, pitch = Camera.Pitch; Camera.Update(mouse, allowed, services.Settings); if (yaw != Camera.Yaw || pitch != Camera.Pitch) _face = null; }
    /// <summary>Yaw and pitch the camera is turning to by itself.</summary>
    private (double Yaw, double Pitch)? _face;

    private static Vec3d? Locate(FlightSession session, string name, double time) => session.System.Bodies.FirstOrDefault(b => b.Name == name)?.AbsolutePosition(time) ?? session.Controller.Vessels.FirstOrDefault(v => v.Name == name)?.AbsolutePosition(time);

    /// <summary>Places the camera for this frame. Call before drawing the scene.</summary>
    internal void Frame(FlightSession session, double frameSeconds = 1.0 / 60)
    {
        double time = session.Clock.CurrentSeconds; string name = Focus ?? session.Vessel.Parent.Name;
        if (Locate(session, name, time) is not { } target) { Focus = null; name = session.Vessel.Parent.Name; target = session.Vessel.Parent.AbsolutePosition(time); }
        if (!_framed)
        {
            // First look: the whole current orbit in view.
            _framed = true; FaceTheCraft(session, target, time); double apex = session.Telemetry.Orbit is { } o && double.IsFinite(o.ApoapsisAltitude) ? o.Elements.ApoapsisRadius : Math.Max(session.Vessel.Parent.Radius, (session.Vessel.AbsolutePosition(time) - target).Length); _goal = Camera.Distance = Math.Clamp(apex * 2.9, session.Vessel.Parent.Radius * 3.4, 1e13);
        }
        if (_followed is not null && _followed != name && Locate(session, _followed, time) is { } before) _drift += before - target;
        _followed = name; double ease = 1 - Math.Exp(-frameSeconds * 9); _drift *= 1 - ease; if (_drift.Length < 1) _drift = Vec3d.Zero;
        double body = session.System.Bodies.FirstOrDefault(b => b.Name == name)?.Radius ?? 0; _goal = Math.Max(_goal, Math.Max(500, body * 1.25)); Camera.MinDistance = Math.Max(500, body * 1.02);
        Camera.Distance = Math.Max(Camera.MinDistance, Camera.Distance * Math.Pow(_goal / Camera.Distance, ease)); Camera.Up = Camera.Axis = Vec3d.UnitY;
        if (_face is { } face) { double left = Math.IEEERemainder(face.Yaw - Camera.Yaw, 2 * Math.PI); Camera.Yaw += left * ease; Camera.Pitch += (face.Pitch - Camera.Pitch) * ease; if (Math.Abs(left) + Math.Abs(face.Pitch - Camera.Pitch) < 1e-3) _face = null; }
        // Lifted above the middle of the screen, which the instruments crowd from below.
        // Beside the panel on the left while that is open, so that what is being planned stays in the open.
        _beside += ((_tripOpen ? (TripWidth + 14) / 2 : 0) - _beside) * ease; double height = Math.Tan(Camera.State.VerticalFovRadians / 2) * Camera.Distance, unit = 2 * height / Math.Max(1, ImGui.GetIO().DisplaySize.Y);
        var turn = Camera.State.WorldOrientation; Camera.Focus = target + _drift; Camera.Focus -= turn.Rotate(Vec3d.UnitY) * (height * .14) + turn.Rotate(Vec3d.UnitX) * (_beside * unit);
    }
    /// <summary>Turns the first look to the side the craft is on, and from there as far towards the day as it still can be seen.</summary>
    private void FaceTheCraft(FlightSession session, Vec3d center, double time)
    {
        static double Bearing(Vec3d d) => Math.Atan2(d.X, d.Z); static double Turned(double a) => Math.IEEERemainder(a, Math.Tau);
        double craft = Bearing(session.Vessel.AbsolutePosition(time) - center), day = session.System.Suns.FirstOrDefault() is { } sun && sun != session.Vessel.Parent ? Turned(Bearing(sun.AbsolutePosition(time) - center) - craft) : 0;
        Camera.Up = Camera.Axis = Vec3d.UnitY; Camera.Yaw += Turned(craft + Math.Clamp(day, -.9, .9) - Bearing(Camera.Orientation.Rotate(Vec3d.UnitZ)));
    }
    private double _beside;
    /// <summary>Skips the glide; used by scripted captures.</summary>
    internal void Settle(double? distance = null) { if (distance is { } d) { _goal = d; _framed = true; } Camera.Distance = _goal > 0 ? _goal : Camera.Distance; _drift = Vec3d.Zero; _followed = Focus; _beside = _tripOpen ? (TripWidth + 14) / 2 : 0; }

    // ---- frame ----------------------------------------------------------

    internal void DrawUi(FlightSession session, FlightHud hud, double frameSeconds)
    {
        _time += frameSeconds; double now = session.Clock.CurrentSeconds; var size = ImGui.GetIO().DisplaySize; var view = new MapProjection(Camera.State, size); var canvas = Canvas.Background; _marks.Clear(); _taken.Clear(); _solids.Clear();
        Refresh(session); _node = Math.Min(_node, session.Plan.Nodes.Count - 1);
        bool beyond = Camera.Distance > Beyond;
        foreach (var body in session.System.Bodies) { var c = view.ToCamera(body.AbsolutePosition(now)); if (c.Z > 0 && view.Extent(body.Radius, c.Z) > 1.5f) _solids.Add((c, body.Radius)); }

        if (!beyond) foreach (var body in session.System.Bodies) if (body is { Orbit: { } orbit, Parent: { } parent } && body.Name != session.ComingCollision?.Smaller.Name) DrawBodyOrbit(canvas, view, session, body, orbit, parent, now);
        if (!beyond) foreach (var craft in session.Crafts) if (!craft.IsDebris && craft != session.Active && session.VesselOf(craft) is { Mode: VesselMode.Rails } other) DrawLine(canvas, view, new(other.Orbit), other.Parent.AbsolutePosition(now), other.Orbit, now, Theme.Dim with { W = .6f }, 1.2f, 2 * Math.PI, false);
        if (beyond) DrawHeavens(canvas, view, session);
        else { DrawTrajectory(canvas, view, session, now); DrawSwing(canvas, view, session, now); DrawApproach(canvas, view, session, now); DrawFalling(canvas, view, session, now); DrawObjects(canvas, view, session, now); DrawStrayMarks(canvas, view, session, now); }

        bool free = !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && !ImGui.IsAnyItemActive() && !ImGui.IsMouseDown(ImGuiMouseButton.Right); bool busy = SteerBurns(view, session, now, hud.Covered); PlaceTags(canvas);
        Interact(canvas, view, session, now, free && !busy); DrawCard(session, hud, now); hud.MapStackTop = null; if (_node >= 0) DrawNodeEditor(session, hud); else DrawTargetPanel(session, hud, now); DrawTrip(session, hud, now); DrawHeader(session, size);
    }

    private void Refresh(FlightSession session)
    {
        _planAge++; if (session.Telemetry.Orbit is not { } o) { _plan = null; _approach = null; return; }
        var key = (session, session.Plan.Revision, session.Vessel.Parent.Name, session.Target, o.Elements); bool passed = _plan?.Legs[0].EndTick is { } end && session.Clock.TickCount >= end;
        bool changed = _plan is null || passed || key.Item1 != _planKey.Session || key.Item2 != _planKey.Revision || key.Item3 != _planKey.Parent || key.Item4 != _planKey.Target;
        // Under thrust the orbit changes every frame; ten predictions a second look continuous.
        if (!changed && (o.Elements == _planKey.Orbit || _planAge < 6) && _planAge < 600) return;
        _planKey = key; _planAge = 0;
        try { _plan = TrajectoryPlan.Predict(session.System, session.Vessel.Parent, o.Elements, session.Clock, session.Plan.Nodes); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { _plan = null; }
        _approach = null; if (_plan is not null && session.TargetInfo is { Parent: { } parent } target && target.Name != session.Vessel.Parent.Name && !_plan.Legs.Any(l => l.Body.Name == target.Name))
            try { _approach = _plan.ApproachTo(target.StateAt, parent, target.Period, session.Clock); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
    }

    /// <summary>With a pad: nobody has moved the pointer yet, so what happens to lie under it is of no interest.</summary>
    internal bool Unasked { get; set; }
    private void Interact(Canvas canvas, in MapProjection view, FlightSession session, double now, bool free)
    {
        if (!free || Unasked && services.Pad?.InUse == true) return;
        var mouse = ImGui.GetIO().MousePos; Mark? hit = null; float best = PickDistance;
        foreach (var m in _marks) { float d = (m.At - mouse).Length() - (m.Object is null ? 0 : 2); if (d < best) { best = d; hit = m; } }
        if (hit is not null)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); canvas.Ring(hit.At, 11, Theme.Color(hit.Color, .8f), 1.4f); if (_picked != hit.Key) Kit.Tooltip(hit.Detail + (hit.Object is null ? "" : "\n" + services.Keys.Expand("{Twice} to focus")), hit.Title);
            if (hit.Object is not null && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) { FocusOn(session, hit.Object); _picked = null; services.Audio.PlayUi(UiSound.Confirm); }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _picked = _picked == hit.Key ? null : hit.Key; if (_picked is not null) Lead("card", true); services.Audio.PlayUi(UiSound.Click); }
            return;
        }
        if (_plan is not null && _line.Count > 1 && session.Plan.Nodes.Count < 6)
        {
            var (anomaly, distance, at) = OrbitLines.Pick(_line, mouse);
            if (distance < PickDistance - 2 && _editable is { } leg)
            {
                var path = new ConicPath(leg.Leg.Elements); long first = Math.Max(session.Clock.TickCount + 1, leg.StartTick + 1), tick = ManeuverGizmo.TickAt(path, anomaly, first, first, leg.EndTick - 1, session.Clock); double time = session.Clock.ToSeconds(new(tick));
                canvas.Disc(at, 5, Theme.Color(Theme.Accent)); canvas.Ring(at, 9, Theme.Color(Theme.Accent, .7f), 1.4f); ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                Kit.Tooltip($"{Format.Distance(path.At(path.AnomalyAt(time)).Length - leg.Body.Radius)} up, in {_hud?.CalendarOf(session).Duration(time - now)}", $"{services.Keys.Say("Click", PadButton.South)} to plan a burn here");
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { var node = new PlannedManeuver(tick, Vec3d.Zero); session.Plan.Add(node); _node = session.Plan.Nodes.ToList().IndexOf(node); _picked = null; Lead("node", true); services.Audio.PlayUi(UiSound.Confirm); }
                return;
            }
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _picked = null; _node = -1; }
    }

    // ---- with a pad -----------------------------------------------------

    /// <summary>The panel to move into next, because something in it has just been chosen or opened: "card", "node" or "trip".</summary>
    internal string? LeadsTo { get; private set; }
    /// <summary>True when the panel that was entered has closed by itself.</summary>
    internal bool PanelsGone => LeadsTo is null && _entered is { } was && !Open(was);
    private string? _entered;
    private bool Open(string panel) => panel switch { "card" => _picked is not null, "node" => _node >= 0, _ => _tripOpen };
    /// <param name="always">Also when the pad is not in there yet.</param>
    internal void Lead(string? panel, bool always) { if (Ui.Focus.Shown && always) LeadsTo = panel ?? (_picked is not null ? "card" : _node >= 0 ? "node" : _tripOpen ? "trip" : null); }
    private void Lead(string panel, int mark)
    {
        if (LeadsTo is { } to && !Open(to)) LeadsTo = null;
        if (LeadsTo == panel && Ui.Focus.Enter(mark)) { LeadsTo = null; _entered = panel; }
    }
    /// <summary>Closes the last thing that was opened. False when there was nothing.</summary>
    internal bool Back()
    {
        _entered = LeadsTo = null; if (_picked is not null) _picked = null; else if (_node >= 0) _node = -1; else if (_tripOpen) _tripOpen = false; else return false;
        return true;
    }
    /// <summary>The nearest thing on the map that can be chosen.</summary>
    internal Vector2? Nearest(Vector2 to)
    {
        Vector2? best = null; float least = float.PositiveInfinity; void Try(Vector2 at) { float d = Vector2.DistanceSquared(at, to); if (d < least) { least = d; best = at; } }
        foreach (var at in HandleSpots) Try(at); foreach (var b in _burns) Try(b.At);
        // Round the handles nothing else pulls at the pointer.
        if (HandleSpots.Count > 0 && _burns.Find(b => b.Index == _node) is { } burn && Vector2.Distance(burn.Hub, to) < WheelRadius + 10) return best;
        foreach (var m in _marks) Try(m.At);
        return best;
    }

    /// <summary>Selects a mark by key ("body:Luna", "-1:0:Ap"...) as a click would; used by captures.</summary>
    internal void Pick(string key) => _picked = key;

    // ---- objects --------------------------------------------------------

    /// <summary>What a body melts into from far away: its planet or its sun, and of two suns the heavier one. Null for that one itself.</summary>
    private static CelestialBody? Beside(CelestialBody body)
    {
        for (var b = body.Parent; b is not null; b = b.Parent) if (b.Heaviest != body) return b.Heaviest;
        return null;
    }
    private static Vector4 SunColor(FlightSession session, CelestialBody sun) =>
        FlightView.AppearanceOf(session.Content, sun).Star is { } star ? new(Vector3.Lerp(Vector3.One, star.Light / Math.Max(star.Light.X, Math.Max(star.Light.Y, star.Light.Z)), .8f), 1) : new(1, .87f, .55f, 1);

    private void DrawObjects(Canvas canvas, MapProjection view, FlightSession session, double now)
    {
        var calendar = _hud!.CalendarOf(session); Vec3d own = session.Vessel.AbsolutePosition(now);
        foreach (var body in session.System.Bodies.Where(b => !b.IsBarycentre).OrderBy(b => b.IsCentre ? 0 : b.Parent!.IsCentre ? 1 : 2))
        {
            Vec3d world = body.AbsolutePosition(now); if (!view.TryProject(world, out var at) || !view.OnScreen(at, 200)) continue;
            var c = view.ToCamera(world); float radius = view.Extent(body.Radius, c.Z); bool special = body.Name == session.Target || body.Name == (Focus ?? session.Vessel.Parent.Name);
            // Moons melt into their planet when far away; anything selected stays visible.
            if (!special && Beside(body) is { } parent && view.TryProject(parent.AbsolutePosition(now), out var host) && (host - at).Length() < 16) continue;
            if (_solids.Any(s => s.Center != c && OrbitLines.Hidden(c, s.Center, s.Radius))) continue;
            bool target = body.Name == session.Target; var color = target ? Theme.Target : body.IsCentre ? SunColor(session, body) : Theme.Text; if (radius is > 5 and < 600) Limb(canvas, view, c, body.Radius, Theme.Color(color, .16f)); if (Visuals.WorldEventVisuals.IsDark(body)) canvas.Ring(at, 7, Theme.Color(Theme.Danger), 1.6f); else if (radius < 5) canvas.Disc(at, body.IsCentre ? 5 : 3.5f, Theme.Color(color));
            if (target) Icons.Draw(canvas, Icon.Target, at, Math.Max(13, radius + 9), Theme.Color(Theme.Target), 1.6f);
            var orbit = body.Orbit; string detail = $"{Format.Distance((world - own).Length)} away" + (orbit is { } e ? $"\nPeriod {calendar.Duration(e.Period)}" : "") + (body.Atmosphere is null ? "" : "\nHas an atmosphere") ;
            _marks.Add(new("body:" + body.Name, at, body.Name, detail, color, Object: body.Name)); if (radius < view.Size.Y) Tag(canvas, radius > 13 ? at + new Vector2(0, radius) : at, body.Name, color, radius > 13);
        }
        foreach (var craft in session.Crafts)
        {
            if (craft.IsDebris) continue;
            var vessel = session.VesselOf(craft); if (!view.TryProject(vessel.AbsolutePosition(now), out var at) || !view.OnScreen(at, 20)) continue;
            bool active = craft == session.Active, target = craft.VesselName == session.Target; var color = active ? Theme.Good : target ? Theme.Target : Theme.Dim; bool hidden = _solids.Any(s => OrbitLines.Hidden(view.ToCamera(vessel.AbsolutePosition(now)), s.Center, s.Radius)); float opacity = hidden ? .35f : 1;
            canvas.Diamond(at, 7.5f, Theme.Color(new Vector4(.01f, .02f, .03f, .8f * opacity))); canvas.Diamond(at, 5.5f, Theme.Color(color, opacity)); if (active) canvas.DiamondOutline(at, 10, Theme.Color(color, opacity * .7f), 1.3f);
            _marks.Add(new("craft:" + craft.VesselName, at, craft.VesselName, active ? "Your craft" : $"{Format.Distance((vessel.AbsolutePosition(now) - own).Length)} away", color, Object: craft.VesselName)); if (active || target) Tag(canvas, at, craft.VesselName, color with { W = opacity }, false);
        }
    }

    /// <summary>Outline of a sphere as the camera sees it: a circle in space, an ellipse towards the edges of the
    /// screen. Keeps the night side of a planet from vanishing into the sky.</summary>
    private static void Limb(Canvas canvas, in MapProjection view, in Vec3d center, double radius, uint color)
    {
        double square = center.LengthSquared, k = 1 - radius * radius / square; if (k <= 0) return;
        Vec3d axis = center.Normalized(), u = Vec3d.Cross(axis, Math.Abs(axis.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized(), v = Vec3d.Cross(axis, u); double size = radius * Math.Sqrt(k); Span<Vector2> points = stackalloc Vector2[97];
        for (int i = 0; i < points.Length; i++) { double a = 2 * Math.PI * i / (points.Length - 1); Vec3d p = center * k + (u * Math.Cos(a) + v * Math.Sin(a)) * size; if (p.Z <= 0) return; points[i] = view.ToScreen(p); }
        canvas.Path(points, color, 1.2f);
    }

    /// <summary>Queues a label beside a point; <see cref="PlaceTags"/> finds room for it.</summary>
    private void Tag(Canvas canvas, Vector2 at, string text, Vector4 color, bool under, bool strong = false) => _tags.Add((at, text, color, under, strong));

    /// <summary>Labels go in last, around whatever handles and earlier labels occupy; those that fit nowhere are dropped.</summary>
    private void PlaceTags(Canvas canvas) { foreach (var (at, text, color, under, strong) in _tags.OrderByDescending(t => t.Strong)) Place(canvas, at, text, color, under, strong); _tags.Clear(); }
    private void Place(Canvas canvas, Vector2 at, string text, Vector4 color, bool under, bool strong)
    {
        var font = strong ? Fonts.Strong : Fonts.Small; float width = font.Width(text), height = font.CapHeight + 6;
        Span<Vector2> places = under ? [new(-width / 2, 9), new(-width / 2, 24)] : [new(12, -height / 2), new(-12 - width, -height / 2), new(-width / 2, 13), new(-width / 2, -13 - height)];
        foreach (var offset in places)
        {
            Vector2 min = at + offset, max = min + new Vector2(width, height), edge = ImGui.GetIO().DisplaySize; bool clash = strong && at.X > 0 && at.X < edge.X && (min.X < 4 || max.X > edge.X - 4); foreach (var (a, b) in _taken) if (min.X < b.X && max.X > a.X && min.Y < b.Y && max.Y > a.Y) { clash = true; break; }
            if (clash) continue;
            _taken.Add((min - new Vector2(3), max + new Vector2(3))); // Dark behind it: a name over sunlit cloud cannot be read by its outline alone.
            canvas.Fill(min - new Vector2(5, 1), max + new Vector2(5, 1), Theme.Color(new Vector4(.012f, .018f, .03f, .55f * color.W)), 5); canvas.TextOver(font, new(min.X, min.Y + height / 2), text, Theme.Color(color), new(0, .5f)); return;
        }
    }
    private FlightHud? _hud;
    internal void Attach(FlightHud hud) => _hud = hud;
}
