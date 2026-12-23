using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;
using ImGuiNET;

namespace Game.Client.Flight;

// Marks in the scene itself: where the craft will come down, other craft, the target and the part under the pointer.
internal sealed partial class FlightHud
{
    private readonly List<Vec3d> _rim = []; private readonly List<Vector2> _flat = [];
    internal bool ShowDebris { get; set; }

    private void DrawWorld(FlightSession session, FlightTelemetry t, TargetReadout? target)
    {
        if (World is not { } view) return;
        var canvas = Canvas.Background; bool free = services.PointerFree; var mouse = ImGui.GetIO().MousePos;
        if (session.Landing is { SecondsToGround: < 150 } landing && t.Condition != HullCondition.Destroyed)
        {
            DrawTouchdown(canvas, view, session, landing.SiteDirection, landing.SiteRadius, SlopeColor(landing), $"{landing.SecondsToGround:0} s");
            // Only when it matters: too steep below, and somewhere better within reach.
            if (t.AirDensity <= 0 && services.Settings.GuideMarks && session.Flatter is { } flat)
                DrawTouchdown(canvas, view, session, flat.Direction, flat.Radius, Theme.Good, $"level, {flat.AwayMeters:0} m off");
        }
        bool taken = false;
        foreach (var craft in session.Crafts) if (craft != session.Active) taken |= DrawCraftMark(canvas, view, session, craft, free, mouse);
        if (target?.Body is { } body) DrawBodyMark(canvas, view, session, body);
        taken |= DrawPorts(canvas, view, session, t, free && !taken, mouse); PickPart(canvas, view, session, free && !taken, mouse);
    }

    // ---- touchdown ------------------------------------------------------

    /// <summary>A ring lying on the ground, tinted by how level it is there: where the craft is heading, and where it had better go.</summary>
    private void DrawTouchdown(Canvas canvas, in MapProjection view, FlightSession session, Vec3d d, double height, Vector4 tint, string text)
    {
        var body = session.Vessel.Parent; double time = FlightView.TimeAt(session, Alpha); Vec3d centre = body.AbsolutePosition(time);
        Vec3d Ground(in Vec3d direction) => centre + (body.Rotation?.ToParentRelative(direction, time) ?? direction) * body.SurfaceRadiusAt(direction);
        Vec3d site = Ground(d), up = (site - centre).Normalized(), sight = view.Eye - site; if (Vec3d.Dot(sight, up) <= 0) return;
        double radius = Math.Max(session.Active.Loadout.RadiusMeters * 3, sight.Length * .02);
        Vec3d east = Vec3d.Cross(Math.Abs(d.Y) < .99 ? Vec3d.UnitY : Vec3d.UnitX, d).Normalized(), north = Vec3d.Cross(d, east);
        const int points = 32; Span<Vector2> ring = stackalloc Vector2[points]; var color = Theme.Color(tint);
        for (int i = 0; i < points; i++)
        {
            double a = i * 2 * Math.PI / points; Vec3d edge = (d * height + (east * Math.Cos(a) + north * Math.Sin(a)) * radius).Normalized();
            if (!view.TryProject(Ground(edge) + up * .2, out ring[i])) return;
        }
        if (!view.TryProject(site + up * .2, out var middle) || !view.OnScreen(middle, 40)) return;
        canvas.Path(ring, Theme.Color(new Vector4(0, 0, 0, .45f)), 4, true); canvas.Path(ring, color, 2, true); canvas.Disc(middle, 2.4f, color);
        float under = middle.Y; foreach (var point in ring) under = Math.Max(under, point.Y);
        canvas.TextOver(Fonts.Small, new(middle.X, under + 11), text, Theme.Color(Theme.Text), new(.5f, .5f));
    }

    // ---- other things out there -----------------------------------------

    /// <summary>Whether something round stands between the eye and a point.</summary>
    private bool Eclipsed(in MapProjection view, FlightSession session, in Vec3d world)
    {
        var body = session.Vessel.Parent; Vec3d toBody = view.ToCamera(body.AbsolutePosition(FlightView.TimeAt(session, Alpha))), point = view.ToCamera(world);
        return (toBody.Length > body.Radius) && OrbitLines.Hidden(point, toBody, body.Radius * .9995);
    }

    /// <returns>Whether the pointer is on this mark.</returns>
    private bool DrawCraftMark(Canvas canvas, in MapProjection view, FlightSession session, FlightCraft craft, bool free, Vector2 mouse)
    {
        var vessel = session.VesselOf(craft); bool target = session.Target == craft.VesselName;
        Vec3d at = FlightView.RenderPosition(session, vessel, Alpha), own = FlightView.RenderPosition(session, session.Vessel, Alpha);
        double distance = (at - own).Length;
        if (craft.IsDebris && !target && (!ShowDebris || distance > 20000) || distance < session.Active.Loadout.HeightMeters + 15) return false;
        if (!view.TryProject(at, out var p) || !view.OnScreen(p, 10) || Eclipsed(view, session, at)) return false;
        bool hot = free && (mouse - p).LengthSquared() < 14 * 14; var color = target ? Theme.Target : craft.IsDebris ? Theme.Faint : Theme.Text;
        if (target) Icons.Draw(canvas, Icon.Target, p, 13, Theme.Color(color), 1.7f);
        else if (craft.IsDebris) canvas.Ring(p, 3, Theme.Color(color), 1.2f);
        else canvas.DiamondOutline(p, 7, Theme.Color(color, .85f), 1.5f);
        if (!craft.IsDebris || target || hot)
        {
            canvas.TextOver(Fonts.Small, p + new Vector2(0, 20), craft.VesselName, Theme.Color(color, hot ? 1 : .8f), new(.5f, .5f));
            canvas.TextOver(Fonts.Small, p + new Vector2(0, 34), Format.Distance(distance), Theme.Color(Theme.Dim), new(.5f, .5f));
        }
        if (!hot) return false;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) session.Target = target ? null : craft.VesselName;
        return true;
    }

    private void DrawBodyMark(Canvas canvas, in MapProjection view, FlightSession session, CelestialBody body)
    {
        Vec3d at = body.AbsolutePosition(FlightView.TimeAt(session, Alpha));
        if (body == session.Vessel.Parent || !view.TryProject(at, out var p) || !view.OnScreen(p) || Eclipsed(view, session, at)) return;
        float size = view.Extent(body.Radius, view.ToCamera(at).Z); if (size > 60) return;
        Icons.Draw(canvas, Icon.Target, p, 13 + size, Theme.Color(Theme.Target), 1.7f);
        canvas.TextOver(Fonts.Small, p + new Vector2(0, 20 + size), body.Name, Theme.Color(Theme.Target), new(.5f, .5f));
    }

    // ---- parts ----------------------------------------------------------

    /// <summary>From craft axes, measured from the craft's own origin, to the world.</summary>
    private (Vec3d Origin, QuatD Turn) FrameOf(FlightSession session) => FrameOf(session, session.Active);

    private void PickPart(Canvas canvas, in MapProjection view, FlightSession session, bool free, Vector2 mouse)
    {
        var craft = session.Active; var (origin, turn) = FrameOf(session); InstalledPart? under = null;
        if (free && craft.Condition != HullCondition.Destroyed)
        {
            var back = turn.Conjugate(); under = CraftPicker.Pick(craft.Loadout, back.Rotate(view.Eye - origin), back.Rotate(view.Ray(mouse)));
            if (under is not null) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { if (under is null) ClosePart(); else OpenPart(under.Id, mouse + new Vector2(28, -40)); }
        }
        if (under is not null && under.Id != _part) Outline(canvas, view, craft.Loadout, under, origin, turn, Theme.Text with { W = .45f });
        if (_part is not null && craft.Loadout.Has(_part)) Outline(canvas, view, craft.Loadout, craft.Loadout[_part], origin, turn, Theme.Accent);
    }

    private void Outline(Canvas canvas, in MapProjection view, CraftLoadout craft, InstalledPart part, in Vec3d origin, QuatD turn, Vector4 color)
    {
        CraftPicker.Rim(craft, part, _rim); _flat.Clear();
        foreach (var p in _rim) { if (!view.TryProject(origin + turn.Rotate(p), out var at)) return; _flat.Add(at); }
        var hull = CraftPicker.Hull(_flat); if (hull.Length < 3) return;
        canvas.FillConvex(hull, Theme.Color(color, .08f)); canvas.Path(hull, Theme.Color(color), 1.6f, true);
    }
}
