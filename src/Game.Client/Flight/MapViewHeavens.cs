using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Client.Flight;

/// <summary>The map pulled out beyond the system: first its suns melt into one star, then the galaxy comes into view, then others.</summary>
internal sealed partial class MapView
{
    /// <summary>Metres at which the worlds are left behind, and the furthest one can go.</summary>
    internal const double Beyond = 3e13; private const double Furthest = 2.6e22;
    /// <summary>Between the last orbit and the first sign of the galaxy there is nothing to stop for.</summary>
    private static double Notch(double distance) => distance is > 2e13 and < 2e19 ? 2.6 : 1.25;

    private (WorldDefinition World, (string Name, Vec3d Way, bool Own)[] Systems, (Galaxy Galaxy, Vec3d Way)[] Galaxies)? _heavens;

    private void DrawHeavens(Canvas canvas, in MapProjection view, FlightSession session)
    {
        var content = session.Content; if (!ReferenceEquals(_heavens?.World, session.World))
        {
            Vec3d here = Heavens.PositionOf(content, session.World);
            // A career has one system to fly in. The names of others would only be promises.
            var systems = content.All<WorldDefinition>("systems").Where(w => w.Id == session.World.Id || Career is null).OrderBy(w => w.Id != session.World.Id).ThenBy(w => w.Id, StringComparer.Ordinal).Select(w => (w.Name, Heavens.PositionOf(content, w) - here, w.Id == session.World.Id));
            _heavens = (session.World, [.. systems], [.. content.All<Galaxy>("galaxies").OrderBy(g => g.Id, StringComparer.Ordinal).Take(Galaxy.Most).Select(g => (g, g.Middle - here))]);
        }
        var known = _heavens!.Value; Vec3d eye = view.Eye / Heavens.LightYear; Vector2? own = null;
        foreach (var (name, way, mine) in known.Systems)
        {
            var c = view.TurnToCamera(way - eye); if (c.Z <= 0) continue; var at = view.ToScreen(c); if (!view.OnScreen(at, 40)) continue;
            // Systems close to each other become one when seen from far away; the one the flight is in stays.
            if (own is { } first && Vector2.Distance(first, at) < 14) continue; own ??= mine ? at : null;
            var color = mine ? Theme.Good : Theme.Text; canvas.Ring(at, mine ? 6 : 4, Theme.Color(color, .9f), 1.4f); if (mine) canvas.Disc(at, 2, Theme.Color(color)); Tag(canvas, at, name, color, false, mine);
        }
        foreach (var (galaxy, way) in known.Galaxies)
        {
            Vec3d to = way - eye; var c = view.TurnToCamera(to); if (c.Z <= 0) continue; var at = view.ToScreen(c); float half = view.Extent(galaxy.Radius, c.Z); if (!view.OnScreen(at, 40) || half > view.Size.Y * .75f) continue;
            float lean = (float)Math.Abs(Vec3d.Dot(to.Normalized(), galaxy.Axis)); Tag(canvas, at + new Vector2(0, half * (galaxy.Kind == "elliptical" ? .5f : Math.Max(.15f, lean))), galaxy.Name, Theme.Dim, true);
        }
    }
}
