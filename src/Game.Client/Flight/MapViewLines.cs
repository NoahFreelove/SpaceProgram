using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

internal sealed partial class MapView
{
    /// <summary>Leg on which a click plans a new burn: the last one that the player can still change.</summary>
    private PlannedLeg? _editable;
    /// <summary>Disc of the body whose own orbit is being drawn; the line stops at its edge.</summary>
    private Vector2 _hole; private float _holeRadius;

    private void DrawBodyOrbit(Canvas canvas, in MapProjection view, FlightSession session, CelestialBody body, in OrbitalElements orbit, CelestialBody parent, double now)
    {
        if (body.IsBarycentre) return;   // the small round of an empty point says nothing
        Vec3d anchor = parent.AbsolutePosition(now); var c = view.ToCamera(anchor); double reach = orbit.IsHyperbolic ? orbit.PeriapsisRadius * 4 : orbit.ApoapsisRadius;
        float size = c.Z > reach ? view.Extent(reach, c.Z) : 1e6f; if (size < 14) return;
        bool target = body.Name == session.Target, near = body.Name == (Focus ?? session.Vessel.Parent.Name); var color = target ? Theme.Target with { W = .75f } : new Vector4(.52f, .64f, .8f, near ? .6f : .42f); color.W *= Math.Clamp((size - 14) / 20, 0, 1);
        // Close to a body its own path is a line through the middle of the picture that helps nobody.
        double away = (view.Eye - body.AbsolutePosition(now)).Length, hold = Math.Min(body.SoiRadius, reach * .2); color.W *= (float)Math.Clamp((away / hold - .5) / 1.5, 0, 1); if (color.W < .01f) return;
        double span = 2 * Math.PI; if (orbit.IsHyperbolic) { span = 2 * (new ConicPath(orbit).AnomalyAtRadius(reach) ?? 1); }
        var disc = view.ToCamera(body.AbsolutePosition(now)); if (disc.Z > 0) { _hole = view.ToScreen(disc); _holeRadius = view.Extent(body.Radius, disc.Z) + 1; }
        DrawLine(canvas, view, new(orbit), anchor, orbit, now, color, target ? 1.8f : 1.35f, span, true); _holeRadius = 0;
    }

    /// <summary>A whole orbit, brightest just behind the object that flies it and fading backwards along its path.</summary>
    private void DrawLine(Canvas canvas, in MapProjection view, in ConicPath path, in Vec3d anchor, in OrbitalElements orbit, double now, Vector4 color, float weight, double span, bool trail)
    {
        double at; try { at = path.AnomalyAt(now); } catch (InvalidOperationException) { return; }
        double from = orbit.IsHyperbolic ? -span / 2 : at - span, to = orbit.IsHyperbolic ? span / 2 : at; OrbitLines.Trace(path, anchor, from, to, view, _scratch); bool fades = trail && !path.IsOpen;
        Stroke(canvas, _scratch, weight, x => color with { W = color.W * (fades ? .28f + .72f * (float)Math.Pow(Math.Clamp((x - from) / (to - from), 0, 1), 1.6) : 1) }, 0);
    }

    /// <summary>Draws a traced line, dimming the parts behind planets.</summary>
    private void Stroke(Canvas canvas, List<LinePoint> line, float weight, Func<double, Vector4> color, float dash)
    {
        int n = 0; if (_points.Length < line.Count) { _points = new Vector2[line.Count * 2]; _tints = new uint[line.Count * 2]; }
        void Flush() { if (n > 1) { if (dash > 0) canvas.Dashes(_points.AsSpan(0, n), _tints.AsSpan(0, n), weight, dash, dash * .75f); else canvas.Strip(_points.AsSpan(0, n), _tints.AsSpan(0, n), weight); } n = 0; }
        foreach (var p in line)
        {
            if (p.Starts) Flush();
            float shade = 1; foreach (var (center, radius) in _solids) if (OrbitLines.Hidden(p.InCamera, center, radius)) { shade = .16f; break; }
            if (_holeRadius > 3 && (p.Screen - _hole).LengthSquared() < _holeRadius * _holeRadius) shade = 0;
            var c = color(p.Anomaly); _points[n] = p.Screen; _tints[n++] = Theme.Color(c with { W = c.W * shade });
        }
        Flush();
    }

    /// <summary>Where a leg's body is drawn. Bodies the craft is already bound to, and the one in focus, are
    /// where they are now; an encounter is drawn where that body will be when the craft arrives.</summary>
    private Vec3d Anchor(FlightSession session, CelestialBody body, double start, double now)
    {
        for (var b = session.Vessel.Parent; b is not null; b = b.Parent) if (b == body) return body.AbsolutePosition(now);
        return body.Name == Focus || body.Parent is null ? body.AbsolutePosition(now) : Anchor(session, body.Parent, start, now) + body.ParentRelativeState(start).Position;
    }

    private void DrawTrajectory(Canvas canvas, MapProjection view, FlightSession session, double now)
    {
        _line.Clear(); _editable = null; if (_plan is not { } plan) return;
        var calendar = _hud!.CalendarOf(session); int lastGroup = plan.Legs[^1].AfterNode, order = 0, group = -2;
        for (int i = 0; i < plan.Legs.Count; i++)
        {
            var leg = plan.Legs[i]; if (leg.AfterNode != group) { group = leg.AfterNode; order = 0; } else order++;
            bool planned = leg.AfterNode >= 0; var orbit = i == 0 ? session.Telemetry.Orbit!.Elements : leg.Leg.Elements; var path = new ConicPath(orbit); double start = Math.Max(session.Clock.ToSeconds(new(leg.StartTick)), i == 0 ? now : double.NegativeInfinity);
            Vec3d anchor = Anchor(session, leg.Body, start, now); double from, to;
            try
            {
                from = path.AnomalyAt(start); double? end = leg.EndTick is { } tick ? path.AnomalyAt(session.Clock.ToSeconds(new(tick))) : null;
                to = path.IsOpen ? end ?? path.AnomalyAtRadius(Math.Max(orbit.PeriapsisRadius * 30, session.System.Bodies.Max(b => b.Orbit?.SemiMajorAxis ?? 0) * 1.5)) ?? from + 1 : Math.Min(end ?? double.PositiveInfinity, from + 2 * Math.PI);
            }
            catch (InvalidOperationException) { continue; }
            var color = order == 0 ? planned ? Theme.Plan : Theme.Orbit : order == 1 ? Theme.Encounter : order == 2 ? Theme.Good : Theme.Radial; float strength = (planned && leg.AfterNode < lastGroup ? .5f : 1) * (order >= 2 ? .55f : 1);
            OrbitLines.Trace(path, anchor, from, to, view, _scratch); double length = to - from; bool whole = !path.IsOpen && leg.EndTick is null;
            Stroke(canvas, _scratch, planned ? 1.9f : 2.2f, x => color with { W = strength * (whole ? 1 - .62f * (float)((x - from) / length) : .95f) }, planned ? 9 : 0);
            // New burns go on the last leg group: before any plan that is the current orbit.
            if (leg.AfterNode == lastGroup && (_editable is null || Focus == leg.Body.Name)) { _editable = leg; _line.Clear(); _line.AddRange(_scratch); }
            if (whole) Chevrons(canvas, view, path, anchor, from, color with { W = strength * .8f });
            Moments(canvas, view, session, leg, path, anchor, start, order, color, calendar, now);
        }
        // Where there is no plan yet the encounter legs are still worth planning on; pick whichever is under the mouse.
        if (_plan.Legs.Count > 1 && _editable is { } chosen) PreferHovered(view, session, now, chosen);
    }

    private void PreferHovered(MapProjection view, FlightSession session, double now, PlannedLeg chosen)
    {
        var mouse = ImGuiNET.ImGui.GetIO().MousePos; float best = OrbitLines.Pick(_line, mouse).Distance; if (best < PickDistance) return;
        foreach (var leg in _plan!.Legs.Where(l => l.AfterNode == chosen.AfterNode && l != chosen))
        {
            var path = new ConicPath(leg.Leg.Elements); double start = session.Clock.ToSeconds(new(leg.StartTick)); if (leg.EndTick is not { } end) continue;
            try { OrbitLines.Trace(path, Anchor(session, leg.Body, start, now), path.AnomalyAt(start), path.AnomalyAt(session.Clock.ToSeconds(new(end))), view, _scratch); } catch (InvalidOperationException) { continue; }
            float distance = OrbitLines.Pick(_scratch, mouse).Distance; if (distance < best) { best = distance; _editable = leg; _line.Clear(); _line.AddRange(_scratch); }
        }
    }

    /// <summary>Arrowheads along the line show which way the craft goes round.</summary>
    private void Chevrons(Canvas canvas, in MapProjection view, in ConicPath path, in Vec3d anchor, double from, Vector4 color)
    {
        for (int k = 1; k <= 4; k++)
        {
            double x = from + 2 * Math.PI * k / 5; Vec3d a = view.ToCamera(anchor + path.At(x)), b = view.ToCamera(anchor + path.At(x + .01)); if (a.Z <= 0 || b.Z <= 0) continue;
            Vec3d at = a; if (_solids.Any(s => OrbitLines.Hidden(at, s.Center, s.Radius))) continue;
            Vector2 p = view.ToScreen(a), d = view.ToScreen(b) - p; if (d.LengthSquared() < 1e-8f || !view.OnScreen(p) || view.Extent(path.Elements.SemiMajorAxis, a.Z) < 40) continue;
            d = Vector2.Normalize(d); var side = new Vector2(-d.Y, d.X); canvas.Triangle(p + d * 5, p - d * 4 + side * 4.2f, p - d * 4 - side * 4.2f, Theme.Color(color));
        }
    }

    /// <summary>Apsides, plane crossings, impacts and sphere-of-influence changes on one leg.</summary>
    private void Moments(Canvas canvas, MapProjection view, FlightSession session, PlannedLeg leg, ConicPath path, Vec3d anchor, double start, int order, Vector4 color, Calendar calendar, double now)
    {
        double end = leg.EndTick is { } tick ? session.Clock.ToSeconds(new(tick)) : double.PositiveInfinity; string prefix = $"{leg.AfterNode}:{order}:"; var body = leg.Body; string when(double t) => t >= now ? "in " + calendar.Duration(t - now) : calendar.Duration(now - t) + " ago";
        void Moment(string key, double anomaly, string tag, string title, string detail, Vector4 tint, bool label)
        {
            if (path.NextTimeAt(anomaly, start - 1e-3) is not { } time || time > end || !view.TryProject(anchor + path.At(anomaly), out var at) || !view.OnScreen(at, 30)) return;
            var c = view.ToCamera(anchor + path.At(anomaly)); bool hidden = _solids.Any(s => OrbitLines.Hidden(c, s.Center, s.Radius)); tint.W = hidden ? .5f : 1;
            canvas.Disc(at, 4.6f, Theme.Color(new Vector4(.01f, .02f, .03f, .8f * tint.W))); canvas.Disc(at, 3.2f, Theme.Color(tint)); _marks.Add(new(prefix + key, at, title, $"{detail}\n{Capital(when(time))}", tint with { W = 1 }, time, Leg: leg)); if (label && order < 2) Tag(canvas, at, tag, tint, false, true);
        }
        var orbit = path.Elements; double radius = body.Radius; float extent = view.ToCamera(anchor) is { Z: > 0 } c0 ? view.Extent(orbit.PeriapsisRadius, c0.Z) : 1000; if (extent < 9) goto transitions;
        bool round = orbit.Eccentricity < 3e-4, crash = orbit.PeriapsisRadius < radius;
        if (!round && !crash) Moment("Pe", path.IsOpen ? 0 : Turns(path, start, 0), $"Pe {Format.Distance(orbit.PeriapsisRadius - radius)}", $"{body.Name} periapsis", $"{Format.Distance(orbit.PeriapsisRadius - radius)} up\n{Format.Speed(Math.Sqrt(orbit.GravitationalParameter * (2 / orbit.PeriapsisRadius - 1 / orbit.SemiMajorAxis)))} m/s", color, !IsRinged(body));
        if (!round && !path.IsOpen) Moment("Ap", Turns(path, start, Math.PI), $"Ap {Format.Distance(orbit.ApoapsisRadius - radius)}", $"{body.Name} apoapsis", $"{Format.Distance(orbit.ApoapsisRadius - radius)} up\n{Format.Speed(Math.Sqrt(orbit.GravitationalParameter * (2 / orbit.ApoapsisRadius - 1 / orbit.SemiMajorAxis)))} m/s", color, true);
        if (crash && path.AnomalyAtRadius(radius) is { } surface) Moment("Impact", path.IsOpen ? -surface : Turns(path, start, -surface), "Impact", "Reaches the surface", "At sea level, ignoring air and terrain", Theme.Danger, true);
        if (body.Atmosphere is not null && !crash && orbit.PeriapsisRadius < body.AtmosphereTopRadius && path.AnomalyAtRadius(body.AtmosphereTopRadius) is { } air) Moment("Entry", path.IsOpen ? -air : Turns(path, start, -air), "Entry", "Enters the atmosphere", $"{Format.Distance(body.AtmosphereTopRadius - radius)} up", Theme.Warning, true);

        var target = session.TargetInfo; bool shared = target?.Orbit is not null && target.Parent == body; Vec3d plane = shared ? Normal(target!.Orbit!.Value) : body.Rotation?.SpinAxis ?? Vec3d.UnitY; double tilt = Math.Acos(Math.Clamp(Vec3d.Dot(Normal(orbit), plane), -1, 1));
        if (order == 0 && tilt > .003 && tilt < Math.PI - .003 && leg.AfterNode == _plan!.Legs[^1].AfterNode)
        {
            var (up, down) = path.PlaneCrossings(plane); string against = shared ? $"the orbit of {target!.Name}" : "the equator"; var green = new Vector4(.55f, .85f, .72f, 1);
            if (up is { } a) Moment("AN", path.IsOpen ? a : Turns(path, start, a), $"AN {Format.Degrees(tilt)}", "Ascending node", $"Climbs through {against} at {Format.Degrees(tilt)}\nBurn normal or anti-normal here to change the tilt", green, shared); if (down is { } d) Moment("DN", path.IsOpen ? d : Turns(path, start, d), $"DN {Format.Degrees(tilt)}", "Descending node", $"Drops through {against} at {Format.Degrees(tilt)}\nBurn normal or anti-normal here to change the tilt", green, shared);
        }
        transitions:
        if (leg.EndTick is { } last && leg.Leg.NextBody is { } next)
        {
            double t = session.Clock.ToSeconds(new(last)); bool enters = leg.Leg.Transition == TrajectoryTransition.SoiEntry; var tint = enters ? Theme.Encounter : Theme.Dim; Vec3d world = anchor + path.At(path.AnomalyAt(t));
            if (view.TryProject(world, out var at) && view.OnScreen(at, 30))
            {
                canvas.DiamondOutline(at, 7, Theme.Color(tint), 1.8f); _marks.Add(new(prefix + "Soi", at, enters ? $"{next.Name} encounter" : $"Leaves {body.Name}", $"{(enters ? $"Enters the influence of {next.Name}" : $"Continues around {next.Name}")}\n{Capital(when(t))}", tint, t, Leg: leg)); if (enters) Tag(canvas, at, Meeting(leg, next), tint, false, true);
            }
            if (enters && next.Name != Focus)
            {
                Vec3d ghost = anchor + next.ParentRelativeState(t).Position; var g = view.ToCamera(ghost);
                if (g.Z > 0) { var at2 = view.ToScreen(g); float soi = view.Extent(next.SoiRadius, g.Z); if (view.OnScreen(at2, soi) && soi < 3000) { canvas.Ring(at2, soi, Theme.Color(Theme.Encounter, .28f), 1.2f); canvas.Ring(at2, Math.Max(4, view.Extent(next.Radius, g.Z)), Theme.Color(Theme.Encounter, .75f), 1.4f); } }
            }
        }
        static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    }
    /// <summary>The same place on the ellipse, on the first pass after a time.</summary>
    private static double Turns(in ConicPath path, double after, double anomaly) { double now = path.AnomalyAt(after); return anomaly + Math.Ceiling((now - anomaly) / (2 * Math.PI)) * 2 * Math.PI; }
    internal static Vec3d Normal(in OrbitalElements orbit) { var path = new ConicPath(orbit); Vec3d n = Vec3d.Cross(path.A, path.B); return (orbit.IsHyperbolic ? -n : n).Normalized(); }

    private void DrawApproach(Canvas canvas, MapProjection view, FlightSession session, double now)
    {
        if (_approach is not { } a || session.TargetInfo is not { } target) return;
        Vec3d anchor = Anchor(session, a.Body, a.TimeSeconds, now); if (!view.TryProject(anchor + a.Self, out var self) || !view.TryProject(anchor + a.Other, out var other)) return;
        string detail = $"{Format.Distance(a.Distance)} apart\n{Format.Speed(a.RelativeSpeed)} m/s relative\nIn {_hud!.CalendarOf(session).Duration(a.TimeSeconds - now)}"; if ((self - other).Length() is > 14 and < 4000) canvas.Dashes([self, other], [Theme.Color(Theme.Target, .55f), Theme.Color(Theme.Target, .55f)], 1.2f, 4, 4);
        canvas.Diamond(self, 5.5f, Theme.Color(Theme.Target)); canvas.DiamondOutline(other, 6.5f, Theme.Color(Theme.Target), 1.6f); _marks.Add(new("approach", self, $"Closest approach to {target.Name}", detail, Theme.Target, a.TimeSeconds)); _marks.Add(new("approach-target", other, $"{target.Name} at closest approach", detail, Theme.Target, a.TimeSeconds));
        Tag(canvas, self, $"{Format.Distance(a.Distance)} from {target.Name}, in {_hud!.CalendarOf(session).Duration(a.TimeSeconds - now)}", Theme.Target, false, true);
    }

    /// <summary>What comes of meeting a world, told at the edge of its reach, because from afar the pass itself is too small to label.</summary>
    private string Meeting(PlannedLeg leg, CelestialBody next)
    {
        var there = _plan!.Legs.SkipWhile(l => l != leg).Skip(1).FirstOrDefault(); if (there?.Body != next) return $"{next.Name} encounter";
        double low = there.Leg.Elements.PeriapsisRadius - next.Radius; return low < 0 ? $"Hits {next.Name}" : $"Passes {next.Name} {Format.Distance(low)} up";
    }
}
