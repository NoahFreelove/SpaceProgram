using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Core.Flight;

namespace Game.Client.Flight;

/// <summary>Maps world positions to interface units for one camera. Everything up to the final
/// screen coordinate is double precision, so lines hold still at any zoom.</summary>
internal readonly struct MapProjection(CameraState camera, Vector2 size)
{
    private readonly QuatD _toCamera = camera.WorldOrientation.Conjugate();
    private readonly double _focal = size.Y / 2 / Math.Tan(camera.VerticalFovRadians / 2);
    internal Vector2 Size => size;
    internal Vec3d Eye => camera.WorldPosition;

    /// <summary>Camera axes: +X right, +Y up, and +Z here is distance in front of the camera.</summary>
    internal Vec3d ToCamera(in Vec3d world) { var c = _toCamera.Rotate(world - camera.WorldPosition); return new(c.X, c.Y, -c.Z); }
    internal Vec3d TurnToCamera(in Vec3d direction) { var c = _toCamera.Rotate(direction); return new(c.X, c.Y, -c.Z); }
    internal Vector2 ToScreen(in Vec3d inCamera) =>
        new((float)(size.X / 2 + inCamera.X / inCamera.Z * _focal), (float)(size.Y / 2 - inCamera.Y / inCamera.Z * _focal));
    internal bool TryProject(in Vec3d world, out Vector2 screen)
    { var c = ToCamera(world); if (c.Z <= 1e-6) { screen = default; return false; } screen = ToScreen(c); return true; }
    /// <summary>Unit world direction from the eye through a point on the screen.</summary>
    internal Vec3d Ray(Vector2 screen) =>
        camera.WorldOrientation.Rotate(new Vec3d((screen.X - size.X / 2) / _focal, (size.Y / 2 - screen.Y) / _focal, -1)).Normalized();
    /// <summary>Size on screen of a length at a distance in front of the camera.</summary>
    internal float Extent(double metres, double depth) => depth <= 0 ? float.PositiveInfinity : (float)(metres / depth * _focal);
    internal bool OnScreen(Vector2 p, float margin = 0) => p.X >= -margin && p.Y >= -margin && p.X <= size.X + margin && p.Y <= size.Y + margin;
}

internal readonly record struct LinePoint(Vector2 Screen, Vec3d InCamera, double Anomaly, bool Starts);

/// <summary>Turns conics into screen polylines and finds the point of a line under the mouse.</summary>
internal static class OrbitLines
{
    private const float Tolerance = .3f;

    /// <summary>Subdivides until no chord strays a third of a unit from the true curve, wherever it is
    /// visible. A new run starts wherever the curve re-enters the view from behind the camera.</summary>
    internal static void Trace(in ConicPath path, in Vec3d anchor, double from, double to, in MapProjection view, List<LinePoint> into)
    {
        into.Clear(); if (!(to > from)) return;
        int pieces = Math.Clamp((int)Math.Ceiling((to - from) / (2 * Math.PI) * 48), 12, 96); bool broken = true; double near = 1e-6;
        var p = path; var a = anchor; var v = view; Vec3d At(double x) => v.ToCamera(a + p.At(x));
        void Emit(double x, in Vec3d c) { into.Add(new(v.ToScreen(c), c, x, broken)); broken = false; }
        void Split(double x0, in Vec3d c0, double x1, in Vec3d c1, int level)
        {
            double middle = (x0 + x1) / 2; Vec3d c = At(middle); bool behind0 = c0.Z <= near, behind1 = c1.Z <= near, behind = c.Z <= near;
            if (behind0 && behind1 && behind) { broken = true; return; }
            if (behind0 || behind1 || behind)
            {
                if (level >= 22) { broken = true; return; }
                Split(x0, c0, middle, c, level + 1); Split(middle, c, x1, c1, level + 1); return;
            }
            Vector2 s0 = v.ToScreen(c0), s1 = v.ToScreen(c1), s = v.ToScreen(c); float stray = DistanceToSegment(s, s0, s1);
            if (level < 24 && stray > Tolerance && Near(v.Size, s0, s1, s, stray))
            {
                Split(x0, c0, middle, c, level + 1); Split(middle, c, x1, c1, level + 1); return;
            }
            if (broken) Emit(x0, c0); Emit(x1, c1);
        }
        double step = (to - from) / pieces; Vec3d previous = At(from);
        for (int i = 0; i < pieces; i++)
        {
            double x0 = from + step * i, x1 = i == pieces - 1 ? to : from + step * (i + 1); Vec3d next = At(x1);
            Split(x0, previous, x1, next, 0); previous = next;
        }
    }

    private static bool Near(Vector2 size, Vector2 a, Vector2 b, Vector2 c, float slack)
    {
        slack = slack * 2 + 8;
        float left = Math.Min(a.X, Math.Min(b.X, c.X)), right = Math.Max(a.X, Math.Max(b.X, c.X)), top = Math.Min(a.Y, Math.Min(b.Y, c.Y)),
            bottom = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        return right >= -slack && left <= size.X + slack && bottom >= -slack && top <= size.Y + slack;
    }

    internal static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b) => (p - Nearest(p, a, b, out _)).Length();
    private static Vector2 Nearest(Vector2 p, Vector2 a, Vector2 b, out float t)
    { Vector2 d = b - a; float square = d.LengthSquared(); t = square < 1e-12f ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / square, 0, 1); return a + d * t; }

    /// <summary>Closest place on a traced line; the anomaly is interpolated between its vertices.</summary>
    internal static (double Anomaly, float Distance, Vector2 Screen) Pick(IReadOnlyList<LinePoint> line, Vector2 mouse)
    {
        double anomaly = 0; float best = float.PositiveInfinity; Vector2 at = default;
        for (int i = 1; i < line.Count; i++)
        {
            if (line[i].Starts) continue;
            Vector2 near = Nearest(mouse, line[i - 1].Screen, line[i].Screen, out float t); float distance = (near - mouse).Length();
            if (distance < best) { best = distance; at = near; anomaly = line[i - 1].Anomaly + (line[i].Anomaly - line[i - 1].Anomaly) * t; }
        }
        return (anomaly, best, at);
    }

    /// <summary>Whether a sphere hides a point; both in camera axes.</summary>
    internal static bool Hidden(in Vec3d point, in Vec3d center, double radius)
    {
        double u = Vec3d.Dot(center, point) / point.LengthSquared; return u is > 0 and < 1 && (center - point * u).LengthSquared < radius * radius;
    }
}

/// <summary>Placement and feel of the six maneuver handles.</summary>
internal static class ManeuverGizmo
{
    internal const float Reach = 56, HandleRadius = 12;
    private const float MinimumAngle = 45 * MathF.PI / 180;

    /// <summary>Screen offset of the positive prograde, normal and radial handles; the negative ones mirror
    /// them. Directions follow the 3D axes but are kept long enough and far enough apart to grab.</summary>
    internal static Vector2[] Handles(in MapProjection view, in Vec3d prograde, in Vec3d normal, in Vec3d radial)
    {
        Span<Vec3d> axes = [prograde, normal, radial]; Span<float> angle = stackalloc float[3], length = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            var c = view.TurnToCamera(axes[i]); float x = (float)c.X, y = (float)-c.Y, flat = MathF.Sqrt(x * x + y * y);
            angle[i] = flat < .02f ? -MathF.PI / 2 : MathF.Atan2(y, x); length[i] = Reach * Math.Clamp(flat, .72f, 1);
        }
        // Axes are lines, so separation is measured modulo half a turn.
        for (int pass = 0; pass < 24; pass++)
            for (int i = 0; i < 3; i++)
                for (int j = i + 1; j < 3; j++)
                {
                    float gap = MathF.IEEERemainder(angle[j] - angle[i], MathF.PI), missing = MinimumAngle - Math.Abs(gap); if (missing <= 0) continue;
                    float push = missing / 2 * (gap < 0 ? -1 : 1); angle[i] -= push; angle[j] += push;
                }
        var result = new Vector2[3]; for (int i = 0; i < 3; i++) result[i] = new Vector2(MathF.Cos(angle[i]), MathF.Sin(angle[i])) * length[i]; return result;
    }

    /// <summary>Index 0..5 of the handle under the mouse (axis × 2, +1 when negative), or -1.</summary>
    internal static int Hit(Vector2 mouse, Vector2 node, ReadOnlySpan<Vector2> handles)
    {
        int best = -1; float distance = HandleRadius + 3;
        for (int i = 0; i < 6; i++)
        {
            float d = (mouse - node - handles[i / 2] * (i % 2 == 0 ? 1 : -1)).Length(); if (d < distance) { distance = d; best = i; }
        }
        return best;
    }

    /// <summary>How far a grabbed handle is pulled outward beyond its rest position; negative when pushed in.</summary>
    internal static float Pull(Vector2 mouse, Vector2 node, Vector2 handle) => Vector2.Dot(mouse - node, Vector2.Normalize(handle)) - handle.Length();

    /// <summary>Metres per second added each second. A small pull trims, a long one covers transfers.</summary>
    internal static double Rate(float pull)
    {
        double beyond = Math.Abs(pull) - 3; return beyond <= 0 ? 0 : Math.Sign(pull) * .5 * Math.Pow(Math.Min(beyond, 260) / 10, 2.3);
    }

    /// <summary>Applies a change along handle 0..5 to a burn.</summary>
    internal static Vec3d Adjust(in Vec3d deltaVPnr, int handle, double amount)
    {
        double signed = handle % 2 == 0 ? amount : -amount;
        return (handle / 2) switch { 0 => deltaVPnr with { X = deltaVPnr.X + signed }, 1 => deltaVPnr with { Y = deltaVPnr.Y + signed },
            _ => deltaVPnr with { Z = deltaVPnr.Z + signed } };
    }

    /// <summary>Tick for a node dragged to an anomaly: the pass nearest to where it was, never in the past.</summary>
    internal static long TickAt(in ConicPath path, double anomaly, long previousTick, long firstTick, long? lastTick, SimClock clock)
    {
        double before = clock.ToSeconds(new(previousTick)), time = path.TimeAt(anomaly);
        if (!path.IsOpen)
        {
            double period = path.Elements.Period; time += Math.Round((before - time) / period) * period;
            if (time < clock.ToSeconds(new(firstTick))) time += period;
        }
        long tick = (long)Math.Round((time - clock.EpochSeconds) / clock.FixedDeltaTime);
        return Math.Clamp(tick, firstTick, Math.Max(firstTick, lastTick ?? long.MaxValue));
    }
}
