using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

// Planned burns on the map and the six handles of the chosen one. They come before every panel: who is under the pointer is settled before any
// panel is drawn, the panels in the way step back, and the burns themselves are drawn last, on top of everything.
internal sealed partial class MapView
{
    /// <summary>A planned burn where it lies on the screen in this frame.</summary>
    /// <param name="Hub">Middle of the handles: the burn itself, or beside it when the window ends too soon for all six.</param>
    /// <param name="Handles">Offsets of the three positive handles from the hub; null unless it is the chosen burn.</param>
    private sealed record Burn(int Index, PlannedManeuver Node, PlannedLeg Leg, double Time, OrbitalState State, Vec3d World, Vector2 At, Vector2 Hub, Vector2[]? Handles);

    /// <summary>Half the space all six handles take, and what one needs round it to be seen and hit.</summary>
    internal const float WheelRadius = ManeuverGizmo.Reach + ManeuverGizmo.HandleRadius + 4; private const float HandleRoom = ManeuverGizmo.HandleRadius + 4, LongestPull = 150;
    private readonly List<Burn> _burns = []; private int _hot = -1, _over = -1; private (string Body, string Title)? _help; private double _still; private (double, double, double) _seenFrom;

    /// <summary>Where the handles of the chosen burn are, in the order prograde, retrograde, normal, anti-normal, radial out and in.</summary>
    internal IReadOnlyList<Vector2> HandleSpots { get; private set; } = [];
    /// <summary>Where the marker of the chosen burn is, while it can be seen.</summary>
    internal Vector2? BurnSpot => _burns.Find(b => b.Index == _node)?.At;
    private bool Dragging => _grab >= 0 || _moving;

    /// <summary>Finds every burn on the screen and lets the pointer take hold of one. Returns true while the pointer belongs to a burn.</summary>
    /// <param name="covered">A menu lies over the map.</param>
    private bool SteerBurns(MapProjection view, FlightSession session, double now, bool covered)
    {
        var io = ImGui.GetIO(); var mouse = io.MousePos; OnHandle = false; _burns.Clear(); _help = null; _hot = _over = -1; HandleSpots = [];
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) { _grab = -1; _moving = false; }
        var from = (Math.Round(Camera.Yaw, 4), Math.Round(Camera.Pitch, 4), Math.Round(Math.Log(Camera.Distance), 3)); _still = Dragging || from != _seenFrom ? 0 : _still + io.DeltaTime; _seenFrom = from;
        if (_plan is null) return false;
        for (int i = 0; i < Math.Min(session.Plan.Nodes.Count, _plan.NodeLegs.Count); i++)
        {
            var node = session.Plan.Nodes[i]; var leg = _plan.NodeLegs[i]; double time = session.Clock.ToSeconds(new(node.Tick)); var state = OrbitalMechanics.ToStateVectors(leg.Leg.Elements, time);
            Vec3d world = Anchor(session, leg.Body, session.Clock.ToSeconds(new(leg.StartTick)), now) + state.Position;
            if (node.Burn is { } fixedTo && fixedTo.Body == leg.Body.Name) world += fixedTo.Position - state.Position;
            if (!view.TryProject(world, out var at) || !view.OnScreen(at, 12)) continue;
            Vector2 hub = at; Vector2[]? handles = null;
            if (i == _node)
                try
                {
                    var (prograde, normal, radial) = ManeuverFrame.FromState(state); handles = ManeuverGizmo.Handles(view, prograde, normal, radial);
                    var room = new Vector2(WheelRadius); hub = Vector2.Clamp(at, room, Vector2.Max(room, view.Size - room));
                }
                catch (ArgumentException) { }
            _burns.Add(new(i, node, leg, time, state, world, at, hub, handles));
            GiveWay.Keep(at, 13); _taken.Add((at - new Vector2(16), at + new Vector2(16)));
        }
        var chosen = _burns.Find(b => b.Handles is not null);
        // It takes the pointer before any panel does, but not out of the hand of somebody who is busy with one.
        bool free = !Dragging && !covered && !ImGui.IsAnyItemActive() && !ImGui.IsMouseDown(ImGuiMouseButton.Right);
        if (_grab >= 0) _hot = _grab; else if (_moving) _over = _node;
        else if (free)
        {
            float nearest = 13; foreach (var b in _burns) if (Vector2.Distance(mouse, b.At) is var d && d < nearest) { nearest = d; _over = b.Index; }
            // Where a handle and a burn lie on each other, the one whose middle is closer.
            if (chosen is { Handles: { } around } && ManeuverGizmo.Hit(mouse, chosen.Hub, around) is var hit and >= 0
                && (_over < 0 || Vector2.Distance(mouse, chosen.Hub + Offset(around, hit)) < nearest + (_over == _node ? 0 : 3))) { _hot = hit; _over = -1; }
        }
        if (chosen is { Handles: { } spots })
        {
            var all = new Vector2[6];
            for (int h = 0; h < 6; h++)
            {
                all[h] = chosen.Hub + Offset(spots, h); GiveWay.Keep(all[h], HandleRoom); _taken.Add((all[h] - new Vector2(13), all[h] + new Vector2(13)));
                // As far as it can be pulled, at once, so that nothing has to move out of its way later.
                if (h == _grab) for (float far = 20; far <= LongestPull; far += 26) GiveWay.Keep(chosen.Hub + Vector2.Normalize(Offset(spots, h)) * far, HandleRoom);
            }
            HandleSpots = all; if (_hot >= 0) SteerHandle(session, chosen, spots, mouse);
        }
        if (_over >= 0 && _burns.Find(b => b.Index == _over) is { } under) SteerMarker(view, session, under, now);
        GiveWay.Held = Dragging; bool busy = _hot >= 0 || _over >= 0; if (busy) { ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); ImGui.SetNextFrameWantCaptureMouse(true); Shield(mouse); }
        return busy;
    }

    private static Vector2 Offset(Vector2[] handles, int handle) => handles[handle / 2] * (handle % 2 == 0 ? 1 : -1);
    /// <summary>Where a handle is that is being pulled.</summary>
    private static Vector2 Pulled(Vector2[] handles, int handle, Vector2 mouse, Vector2 hub)
    { var rest = Offset(handles, handle); return Vector2.Normalize(rest) * Math.Clamp(rest.Length() + ManeuverGizmo.Pull(mouse, hub, rest), 20, LongestPull); }

    /// <summary>A small window under the pointer and before all others, so that no button of a panel feels it too.</summary>
    private static void Shield(Vector2 at)
    {
        ImGui.SetNextWindowPos(at - new Vector2(20)); ImGui.SetNextWindowSize(new(40)); ImGui.SetNextWindowFocus(); ImGui.Begin("##burn-shield",
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoNav); ImGui.End();
    }

    private void SteerHandle(FlightSession session, Burn burn, Vector2[] handles, Vector2 mouse)
    {
        var io = ImGui.GetIO(); OnHandle = true;
        if (_grab < 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _grab = _hot; GiveWay.Held = true; services.Audio.PlayUi(UiSound.Click); }
        double change = Math.Sign(io.MouseWheel + _notch) * Steps[_step]; _notch = 0;
        if (_grab >= 0) change += ManeuverGizmo.Rate(ManeuverGizmo.Pull(mouse, burn.Hub, Offset(handles, _grab))) * io.DeltaTime;
        if (change != 0) Edit(session, burn.Node with { DeltaVPnr = ManeuverGizmo.Adjust(burn.Node.DeltaVPnr, _hot, change) });
        if (_grab < 0) _help = (services.Keys.Expand("{Hold} to change, or {notch} for ") + $"{Steps[_step]:0.#} m/s steps", HandleNames[_hot]);
    }

    private void SteerMarker(MapProjection view, FlightSession session, Burn burn, double now)
    {
        var io = ImGui.GetIO(); var orbit = burn.Leg.Leg.Elements;
        if (!_moving && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _node = burn.Index; _moving = true; _picked = null; services.Audio.PlayUi(UiSound.Click); }
        if (_moving && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4))
        {
            var path = new ConicPath(orbit); double start = path.AnomalyAt(burn.Time), half = path.IsOpen ? 1.5 : Math.PI;
            OrbitLines.Trace(path, burn.World - burn.State.Position, start - half, start + half, view, _scratch); var (anomaly, distance, _) = OrbitLines.Pick(_scratch, io.MousePos);
            if (distance < 400) Edit(session, burn.Node with { Tick = ManeuverGizmo.TickAt(path, anomaly, burn.Node.Tick, Math.Max(session.Clock.TickCount + 1, burn.Leg.StartTick + 1), burn.Leg.EndTick - 1, session.Clock) });
        }
        else if (io.MouseWheel != 0 && burn.Index == _node)
            Edit(session, burn.Node with { Tick = Math.Max(session.Clock.TickCount + 1, burn.Node.Tick + Math.Sign(io.MouseWheel) * (long)(Math.Max(1, orbit.IsHyperbolic ? 10 : orbit.Period / 720) / session.Clock.FixedDeltaTime)) });
        if (!_moving) _help = ($"{Format.DeltaV(burn.Node.DeltaVPnr.Length)}, in {_hud!.CalendarOf(session).Duration(burn.Time - now)}\nDrag along the orbit to change when it happens", $"Planned burn {burn.Index + 1}");
    }

    // ---- drawing --------------------------------------------------------

    private static readonly Vector4 Hollow = new(.03f, .045f, .07f, .92f);

    /// <summary>Draws the burns over whatever else is on the screen. Call after everything but the menus.</summary>
    /// <param name="covered">A menu lies over the map, and over this.</param>
    internal void DrawBurns(bool covered)
    {
        var canvas = covered ? Canvas.Background : Canvas.Foreground; var mouse = ImGui.GetIO().MousePos;
        foreach (var b in _burns) if (b.Handles is null) DrawMarker(canvas, b);
        if (_burns.Find(b => b.Handles is not null) is not { Handles: { } handles } burn) { Explain(); return; }
        if (burn.Hub != burn.At) { canvas.Line(burn.At, burn.Hub, Theme.Color(Theme.Plan, .7f), 1.4f); canvas.Disc(burn.Hub, 4, Theme.Color(Theme.Plan)); } else DrawMarker(canvas, burn);
        for (int i = 0; i < 6; i++)
        {
            // The one in the hand last, over the others.
            int h = _grab < 0 ? i : (_grab + 1 + i) % 6; var offset = h == _grab ? Pulled(handles, h, mouse, burn.Hub) : Offset(handles, h); var d = Vector2.Normalize(offset); bool active = h == _hot;
            var color = Icons.ColorOf(HandleIcons[h]); var p = burn.Hub + offset; float edge = burn.Hub == burn.At ? 13 : 5;
            if (offset.Length() > edge + ManeuverGizmo.HandleRadius) canvas.Line(burn.Hub + d * edge, p - d * ManeuverGizmo.HandleRadius, Theme.Color(color, active ? 1 : .6f), active ? 2.4f : 1.7f);
            canvas.Disc(p, ManeuverGizmo.HandleRadius, Theme.Color(Hollow)); canvas.Ring(p, ManeuverGizmo.HandleRadius, Theme.Color(color, active ? 1 : .55f), active ? 2 : 1.2f);
            Icons.Draw(canvas, HandleIcons[h], p, 7.5f, Theme.Color(color), 1.4f);
        }
        if (burn.Hub != burn.At) DrawMarker(canvas, burn);
        if (_grab >= 0)
        {
            var dv = burn.Node.DeltaVPnr; string value = Format.SignedSpeed((_grab / 2) switch { 0 => dv.X, 1 => dv.Y, _ => dv.Z }) + " m/s"; float width = Fonts.Strong.Width(value);
            bool left = mouse.X + 24 + width > ImGui.GetIO().DisplaySize.X; canvas.TextOver(Fonts.Strong, mouse + new Vector2(left ? -20 : 20, 0), value, Theme.Color(Icons.ColorOf(HandleIcons[_grab])), new(left ? 1 : 0, .5f));
        }
        Explain();

        void Explain()
        {
            if (_help is not { } help || covered) return; var about = _hot >= 0 || _over == _node ? _burns.Find(b => b.Index == _node) : _burns.Find(b => b.Index == _over);
            if (about is not null) Kit.TooltipBeside(about.Hub, about.Handles is null ? 24 : WheelRadius + 8, help.Body, help.Title);
        }
    }

    private void DrawMarker(Canvas canvas, Burn burn)
    {
        bool chosen = burn.Index == _node; canvas.Disc(burn.At, 12, Theme.Color(Hollow)); canvas.Ring(burn.At, 12, Theme.Color(Theme.Plan, chosen || burn.Index == _over ? 1 : .7f), chosen ? 2 : 1.4f);
        Icons.Draw(canvas, Icon.Maneuver, burn.At, 7.5f, Theme.Color(Theme.Plan), 1.5f);
    }

    // ---- the panel beside them ------------------------------------------

    private bool _editLeft; private int _edited = -1; private double _under;
    /// <summary>Which side the numbers of the chosen burn stand on: right, unless the burn is there and there is room on the left. Changes sides only
    /// when the burn has come to lie under it, and only once the view and the hands are still.</summary>
    private bool EditorOnTheLeft(Vector2 right, Vector2? left, Vector2 size, bool walked)
    {
        var burn = _burns.Find(b => b.Index == _node); bool Hit(Vector2 min) => burn is not null && Vector2.Distance(burn.Hub, Vector2.Clamp(burn.Hub, min, min + size)) < WheelRadius + 6;
        if (left is not { } other) { _edited = _node; return _editLeft = false; }
        if (_edited != _node) { _edited = _node; _under = 0; if (Hit(_editLeft ? other : right) && !Hit(_editLeft ? right : other)) _editLeft = !_editLeft; return _editLeft; }
        _under = Hit(_editLeft ? other : right) && !Hit(_editLeft ? right : other) && !walked && _still > 0 ? _under + ImGui.GetIO().DeltaTime : 0;
        if (_under > .35) { _under = 0; _editLeft = !_editLeft; } return _editLeft;
    }
}
