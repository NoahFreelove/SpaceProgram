using System;
using System.Numerics;
using Engine.Core;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// Two worlds that are going to meet, on the map.
internal sealed partial class MapView
{
    /// <summary>Marks the one that falls, with the time that is left, and points from it to where it is going.</summary>
    private void DrawFalling(Canvas canvas, in MapProjection view, FlightSession session, double now)
    {
        if (session.ComingCollision is not { } next || next.TimeSeconds <= now) return; Vec3d from = next.Smaller.AbsolutePosition(now), to = next.Larger.AbsolutePosition(now);
        if (!view.TryProject(from, out var a) || !view.TryProject(to, out var b)) return; float gap = Vector2.Distance(a, b); var color = Theme.Warning; string text = $"Meets {next.Larger.Name} in {_hud!.CalendarOf(session).Duration(next.TimeSeconds - now)}";
        // An arrow would claim to know the way; short strokes that thin out only say where to.
        if (gap > 40) { Vector2 step = (b - a) / gap; float first = Math.Max(16, view.Extent(next.Smaller.Radius, view.ToCamera(from).Z) + 8), last = gap - Math.Max(14, view.Extent(next.Larger.Radius, view.ToCamera(to).Z) + 8); for (float d = first; d < last; d += 11) canvas.Line(a + step * d, a + step * Math.Min(last, d + 5), Theme.Color(color, .75f - .5f * d / gap), 1.4f); }
        canvas.Ring(a, Math.Max(9, view.Extent(next.Smaller.Radius, view.ToCamera(from).Z) + 5), Theme.Color(color, .9f), 1.5f);
        _marks.Add(new("meets", a, $"{next.Smaller.Name} is falling on {next.Larger.Name}", $"{text}, at {next.Speed / 1000:0.0} km/s", color, Object: next.Larger.Name)); Tag(canvas, a + new Vector2(0, -4), text, color, false, true);
    }
}
