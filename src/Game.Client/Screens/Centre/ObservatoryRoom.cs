using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Sim;
using Game.Client.Ui;
using Game.Client.Visuals;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>The observatory: what is ours up there, what was there before us, and what is on its way.</summary>
internal sealed class ObservatoryRoom : Room
{
    private const float ListWidth = 262, CardWidth = 330; private int _tab; private string? _craft,
        _body; private double _turn; private bool _dragging; private float _across = .5f, _size = .6f;
    internal override Place Place => Place.Observatory;
    internal override string Host => "halloran";
    internal override string Mood => _tab == 1 ? "deep" : "orbit";
    internal override bool HasScene => _tab == 1;

    internal ObservatoryRoom(SpaceCentreScreen centre) : base(centre)
    {
        _tab = Campaign.State.Vessels.Count + Afar.Length > 0 ? 0 : 1;
        if (News.Of(Career).Any(n => Career.IsNew("news." + n.Id))) _tab = 2;
        _body = Campaign.Content.Rules.HomeBody;
    }
    internal void Show(int tab, string? body = null) { _tab = tab; _body = body ?? _body; }
    internal override void Update(double seconds) => _turn += _dragging ? 0 : seconds * .02;
    internal override void DrawScene(double seconds)
    {
        var world = Shown;
        if (world.Now is { } now)
        {
            // Of a black hole there is only its shadow to see, and the sky bent around that.
            Centre.Scene.DrawGlobe(now, _turn, _across, WorldEventVisuals.IsDark(now) ? _size * .3 : _size,
                WorldEventVisuals.IsDark(now) ? Lensing.HorizonRadius(now.GravitationalParameter) * Lensing.CriticalImpact : 0);
            return;
        }
        var left = Remains(world);
        if (left.Ring > 0) Centre.Scene.DrawGlobe(left.Around, _turn, _across, _size * 1.3, left.Ring);
        else Centre.Scene.DrawGlobe(left.Pieces.FirstOrDefault() ?? left.Around, _turn, _across, _size);
    }

    // ---- what there is ---------------------------------------------------

    /// <summary>A world as it was found, or since when it turned up, and as it is now unless it is gone.</summary>
    private sealed record World(CelestialBody Was, CelestialBody? Now, int Depth, string? Origin) { internal string Name => Was.Name; }
    private World[] _all = []; private (FlightSession? Session, long Generation) _listed;

    /// <summary>Everything that was ever on the list, from the sun outwards, with what has turned up since in its place.</summary>
    private World[] Worlds
    {
        get
        {
            var session = Centre.Scene.Session; if (_listed == (session, session.Bodies.Generation)) return _all;
            _listed = (session, session.Bodies.Generation); var chronicle = EventChronicle.Of(session); chronicle.Update(session);
            var found = Campaign.Content.World.Build().Bodies; var now = session.System.Bodies;
            var every = found.Concat(now.Where(n => found.All(f => f.Name != n.Name))).ToArray(); var list = new List<World>();
            void Add(CelestialBody body, int depth)
            {
                list.Add(new(body, now.FirstOrDefault(n => n.Name == body.Name), depth,
                    chronicle.Breakups.FirstOrDefault(b => b.Fragments.Contains(body.Name))?.Moon));
                foreach (var moon in every.Where(b => b.Parent?.Name == body.Name).OrderBy(b => Math.Abs(b.Orbit?.SemiMajorAxis ?? 0))) Add(moon, depth + 1);
            }
            Add(every[0], 0); return _all = list.ToArray();
        }
    }
    private World Shown => Find(_body) ?? Worlds[0];
    private World? Find(string? name) { foreach (var w in Worlds) if (w.Name == name) return w; return null; }
    private bool Gone(World world) => world.Now is null || Campaign.State.Flags.GetValueOrDefault("lost." + world.Name) == "true";

    /// <summary>What became of a world that is gone: the body it went round, how far a ring of it reaches there, and its larger pieces.</summary>
    private (CelestialBody Around, double Ring, CelestialBody[] Pieces) Remains(World world)
    {
        var session = Centre.Scene.Session;
        var around = session.System.Bodies.FirstOrDefault(b => b.Name == world.Was.Parent?.Name) ?? session.System.Root;
        return (around, RingOf(around), Worlds.Where(w => w.Origin == world.Name).Select(w => w.Now).OfType<CelestialBody>()
            .OrderByDescending(b => b.Radius).ToArray());
    }
    private readonly Dictionary<string, double> _rings = []; private (FlightSession?, long) _measured;
    /// <summary>Outer edge of the rubble round a body, metres, or 0.</summary>
    private double RingOf(CelestialBody body)
    {
        var session = Centre.Scene.Session; var state = (session, session.Bodies.Generation);
        if (_measured != state)
        {
            _measured = state; _rings.Clear();
            foreach (var field in session.Bodies.DebrisFields) if (field.Particles.Count > 0)
                _rings[field.Parent.Name] = Math.Max(_rings.GetValueOrDefault(field.Parent.Name), field.Particles.Max(p => p.Orbit.ApoapsisRadius));
        }
        return _rings.GetValueOrDefault(body.Name);
    }

    internal override void Draw(Vector2 min, Vector2 size, double seconds)
    {
        (min, size) = WithHost(min, size); var fresh = News.Of(Career);
        var list = Kit.BeginPanel("list", min, new(ListWidth + 12, size.Y));
        int tab = Tabs(list, min + new Vector2(2, 4),
            [("Craft", Campaign.State.Vessels.Count + Afar.Length), ("Worlds", 0), ("News", fresh.Count(n => Career.IsNew("news." + n.Id)))], _tab);
        list.Rule(new(min.X, min.Y + 40), ListWidth + 12, Theme.Color(Theme.Line));
        var inner = (Min: min + new Vector2(8, 48), Size: new Vector2(ListWidth, size.Y - 56));
        if (_tab == 0) ListCraft(inner.Min, inner.Size);
        else if (_tab == 1) ListWorlds(inner.Min, inner.Size); else ListNews(inner.Min, inner.Size, fresh);
        Kit.EndPanel(); min.X += ListWidth + 12 + Gap; size.X -= ListWidth + 12 + Gap;
        if (_tab == 0) DrawCraft(min, size); else if (_tab == 1) DrawWorld(min, size); else DrawNews(min, size, fresh); _tab = tab;
    }

    // ---- ours -----------------------------------------------------------

    /// <summary>Those that have gone to another star, and where. What becomes of them there is only known to whoever turns the page.</summary>
    private (string Name, string Place, double Years)[] Afar => [.. Campaign.State.Places.Where(p => Campaign.CanVisit(p.Key)).SelectMany(p => p.Value.Vessels.Keys.Select(v => (v, Centre.Services.Content.Get<WorldDefinition>("systems", p.Key).Name, p.Value.YearsLater)))];
    private static string Later(string place, double years) => $"{place}, {years.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} years from now";
    private VesselRecord? Craft => Afar.Any(g => g.Name == _craft) ? null : Campaign.State.Vessels.GetValueOrDefault(_craft ?? "") ?? Campaign.State.Vessels.Values.FirstOrDefault();
    private double Clock => Centre.Scene.Session.Clock.CurrentSeconds;
    /// <param name="now">By the clock its orbit is reckoned in.</param>
    internal static string WhereIs(VesselRecord v, double now) =>
        v.DockedTo is { } host ? $"Docked to {host}, {(v.Landed ? "on" : "around")} {v.Body}" : v.Landed ? $"On the ground on {v.Body}" : v.Orbit is { IsHyperbolic: true } o ? $"{(o.MeanAnomalyAt(now) < 0 ? "Approaching" : "Leaving")} {v.Body}" : $"In orbit around {v.Body}";

    private void ListCraft(Vector2 min, Vector2 size)
    {
        var origin = BeginScroll("craft", min, size); var list = Canvas.Window; int n = 0; float width = size.X - 8;
        var afar = Afar; foreach (var g in afar)
        {
            var a = origin + new Vector2(0, n++ * 62); var b = a + new Vector2(width, 58); bool on = g.Name == _craft || Craft is null && g == afar[0] && afar.All(o => o.Name != _craft);
            if (Kit.Pick("v" + g.Name, a, new(width, 58), out float glow)) _craft = g.Name;
            list.Fill(a, b, Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Mix(new(.075f, .108f, .158f, .7f), new(.12f, .17f, .235f, 1), glow)), 4); if (on) list.Outline(a, b, Theme.Color(Theme.Guide, .5f), 4);
            Flight.MapView.Star(list, a + new Vector2(22, 29), Theme.Guide, 8); list.Text(Fonts.Strong, a + new Vector2(44, 20), Fonts.Strong.Fit(g.Name, width - 54), Theme.Color(Theme.Text), new(0, .5f));
            list.Text(Fonts.Small, a + new Vector2(44, 39), Fonts.Small.Fit(Later(g.Place, g.Years), width - 54), Theme.Color(Theme.Dim), new(0, .5f));
        }
        if (Campaign.State.Vessels.Count + n == 0)
        {
            Empty(list, min, size, "Nothing of ours is out there. The sky is exactly as we found it."); EndScroll(origin, 1); return;
        }
        foreach (var v in Campaign.State.Vessels.Values)
        {
            var a = origin + new Vector2(0, n++ * 62); var b = a + new Vector2(width, 58); bool on = v == Craft;
            if (Kit.Pick("v" + v.Name, a, new(width, 58), out float glow)) _craft = v.Name;
            list.Fill(a, b, Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Mix(new(.075f, .108f, .158f, .7f), new(.12f, .17f, .235f, 1), glow)), 4);
            if (on) list.Outline(a, b, Theme.Color(Theme.Orbit, .5f), 4);
            if (v.Landed) Marks.Draw(list, Mark.Flag, a + new Vector2(22, 29), 9, Theme.Color(Theme.Orbit));
            else
            {
                list.Ring(a + new Vector2(22, 29), 9, Theme.Color(Theme.Orbit, .8f), 1.3f);
                list.Disc(a + new Vector2(29, 23), 2.8f, Theme.Color(Theme.Text));
            }
            list.Text(Fonts.Strong, a + new Vector2(44, 20), Fonts.Strong.Fit(v.Name, width - 54), Theme.Color(Theme.Text), new(0, .5f));
            list.Text(Fonts.Small, a + new Vector2(44, 39), Fonts.Small.Fit(WhereIs(v, Clock), width - 54), Theme.Color(Theme.Dim), new(0, .5f));
        }
        EndScroll(origin, n * 62);
    }

    private void DrawCraft(Vector2 min, Vector2 size)
    {
        var canvas = Kit.BeginPanel("tracking", min, size); var gone = Afar;
        if (Craft is null && gone.Length > 0)
        {
            var far = gone.FirstOrDefault(g => g.Name == _craft); if (far.Name is null) far = gone[0]; canvas.Text(Fonts.Big, min + new Vector2(24, 26), Fonts.Big.Fit(far.Name, size.X - 48), Theme.Color(Theme.Text));
            canvas.Text(Fonts.Body, min + new Vector2(24, 64), Later(far.Place, far.Years), Theme.Color(Theme.Guide)); Empty(canvas, min, size, "Nobody in this building can follow it any further. What became of it is on a later page.");
            ImGui.SetCursorScreenPos(new(min.X + size.X - 24 - 200, min.Y + size.Y - 52)); if (Kit.Button("Turn the page", new(200, 38), ButtonKind.Primary)) Centre.GoTo(far.Name);
            Kit.EndPanel(); return;
        }
        if (Craft is not { } v)
        {
            Empty(canvas, min, size,
                "Craft you leave in orbit or on the ground are followed from here, and you can go back to them whenever you like.");
            Kit.EndPanel(); return;
        }
        float x = min.X + 24, y = min.Y + 26, width = size.X - 48, side = 236;
        canvas.Text(Fonts.Big, new(x, y), Fonts.Big.Fit(v.Name, width), Theme.Color(Theme.Text));
        canvas.Text(Fonts.Body, new(x, y + 38), WhereIs(v, Clock), Theme.Color(Theme.Orbit)); y += 74;
        float bottom = min.Y + size.Y - 66; DrawOrbit(canvas, new(x, y), new(x + width - side - 20, bottom), v);
        float fx = x + width - side, fy = y;
        void Fact(string label, string value) { fy = Kit.Row(canvas, new(fx, fy), side, label, value); }
        double now = Campaign.State.TimeSeconds; Fact("Out for", Career.Calendar.Duration(now - v.LaunchedAt));
        if (v.Orbit is { } o && Find(v.Body)?.Was is { } home)
        {
            Fact("Lowest", Ui.Format.Distance(o.PeriapsisRadius - home.Radius));
            if (!o.IsHyperbolic)
            {
                Fact("Highest", Ui.Format.Distance(o.SemiMajorAxis * (1 + o.Eccentricity) - home.Radius));
                Fact("Once round in", Career.Calendar.Duration(o.Period));
            }
            Fact("Tilt", Ui.Format.Degrees(o.Inclination));
        }
        else { Fact("Latitude", $"{v.Latitude:0.0}°"); Fact("Longitude", $"{v.Longitude:0.0}°"); }
        Fact("Cost", Career.Money(v.Cost)); double science = v.Flight.Data.Sum(d => d.Value);
        if (science > 0) Fact("Science aboard", Units.Count(Math.Round(science)));
        fy += 16; canvas.Label(new(fx, fy), v.Crew.Length == 0 ? "Nobody aboard" : "Aboard", Theme.Color(Theme.Dim));
        fy += 20;
        foreach (string id in v.Crew) if (Campaign.State.Crew.TryGetValue(id, out var c))
        {
            Portrait.Draw(canvas, new(fx, fy), 44, c.Character ?? c.Id, new(Expression.Calm, Centre.Clock), 1, c.Role);
            canvas.Text(Fonts.Strong, new(fx + 54, fy + 15), c.Name, Theme.Color(Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, new(fx + 54, fy + 32), CrewRoom.TradeOf(c.Role), Theme.Color(Theme.Dim), new(0, .5f));
            fy += 52;
        }
        ImGui.SetCursorScreenPos(new(min.X + size.X - 24 - 200, bottom + 14));
        if (Kit.Button("Take the controls", new(200, 38), ButtonKind.Primary))
        {
            Centre.GoTo(v.Name);
        }
        Kit.EndPanel();
    }

    /// <summary>The orbit to scale, seen from straight above its own plane.</summary>
    private void DrawOrbit(Canvas canvas, Vector2 min, Vector2 max, VesselRecord v)
    {
        canvas.Fill(min, max, Theme.Color(new Vector4(.018f, .03f, .052f, .8f)), 5); canvas.Clip(min, max);
        var body = Find(v.Body)?.Was; var centre = (min + max) / 2;
        float room = Math.Min(max.X - min.X, max.Y - min.Y) / 2 - 26; room = Math.Min(room, (max.X - min.X) / 2 - 80);
        if (body is null) { canvas.EndClip(); return; }
        var color = Ink.Hex(v.Body == Campaign.Content.Rules.HomeBody ? "#3E7FA6" : "#9A8F80"); if (v.Orbit is not { } o)
        {
            canvas.Disc(centre, room * .8f, Theme.Color(color));
            canvas.Disc(centre + new Vector2(-room * .1f), room * .66f, Theme.Color(Theme.Mix(color, Theme.Text, .12f), .5f));
            var spot = centre + new Vector2((float)(v.Longitude / 180) * room * .6f, (float)(-v.Latitude / 90) * room * .7f);
            Marks.Draw(canvas, Mark.Flag, spot, 11, Theme.Color(Theme.Accent), 2); canvas.EndClip(); return;
        }
        double p = o.SemiLatusRectum, far = o.IsHyperbolic ? o.PeriapsisRadius * 6 : o.SemiMajorAxis * (1 + o.Eccentricity),
            reach = o.IsHyperbolic ? far : (far + o.PeriapsisRadius) / 2;
        float scale = (float)(room / reach);
        var focus = centre + new Vector2(o.IsHyperbolic ? 0 : (float)((far - o.PeriapsisRadius) / 2) * scale, 0);
        canvas.Disc(focus, Math.Max(3, (float)body.Radius * scale), Theme.Color(color));
        if (body.Atmosphere is not null) canvas.Ring(focus, (float)body.AtmosphereTopRadius * scale, Theme.Color(color, .5f), 1);
        double limit = o.IsHyperbolic ? Math.Acos(-1 / o.Eccentricity) * .93 : Math.PI; const int steps = 120;
        Span<Vector2> path = stackalloc Vector2[steps];
        for (int i = 0; i < steps; i++)
        {
            double a = -limit + 2 * limit * i / (o.IsHyperbolic ? steps - 1 : steps), r = p / (1 + o.Eccentricity * Math.Cos(a));
            path[i] = focus + new Vector2((float)(r * Math.Cos(a)), (float)(-r * Math.Sin(a))) * scale;
        }
        canvas.Path(path, Theme.Color(Theme.Orbit), 1.6f, !o.IsHyperbolic);
        canvas.Text(Fonts.Small, focus + new Vector2(0, Math.Max(3, (float)body.Radius * scale) + 14), body.Name, Theme.Color(Theme.Dim),
            new(.5f, .5f));
        void Turn(double radius, string name, float side)
        {
            var at = focus + new Vector2((float)radius * scale * side, 0); canvas.Diamond(at, 4, Theme.Color(Theme.Orbit));
            canvas.Text(Fonts.Small, at + new Vector2(12 * side, 0), name, Theme.Color(Theme.Dim), new(side > 0 ? 0 : 1, .5f));
        }
        if (o.Eccentricity > .02) { Turn(o.PeriapsisRadius, "Lowest", 1); if (!o.IsHyperbolic) Turn(far, "Highest", -1); }
        // Where it is now, from the mean anomaly; a few fixed-point steps are plenty for a dot on a drawing.
        if (!o.IsHyperbolic)
        {
            double mean = o.MeanAnomalyAtEpoch + o.MeanMotion * (Clock - o.EpochSeconds), e = mean;
            for (int i = 0; i < 30; i++) e = mean + o.Eccentricity * Math.Sin(e);
            double a = 2 * Math.Atan2(Math.Sqrt(1 + o.Eccentricity) * Math.Sin(e / 2), Math.Sqrt(1 - o.Eccentricity) * Math.Cos(e / 2)),
                r = p / (1 + o.Eccentricity * Math.Cos(a));
            var at = focus + new Vector2((float)(r * Math.Cos(a)), (float)(-r * Math.Sin(a))) * scale;
            canvas.Disc(at, 5, Theme.Color(Theme.Accent)); canvas.Ring(at, 9, Theme.Color(Theme.Accent, .5f), 1.2f);
        }
        canvas.EndClip();
    }

    // ---- worlds ---------------------------------------------------------

    private void ListWorlds(Vector2 min, Vector2 size)
    {
        var origin = BeginScroll("worlds", min, size); var list = Canvas.Window; float width = size.X - 8, row = 34;
        for (int i = 0; i < Worlds.Length; i++)
        {
            var b = Worlds[i]; var a = origin + new Vector2(0, i * row);
            bool on = b == Shown, been = Campaign.State.Visited.Contains(b.Name) || b.Name == Campaign.Content.Rules.HomeBody;
            if (Kit.Pick("b" + b.Name, a, new(width, row - 2), out float glow) && (_body != b.Name || !Focus.On)) { _body = b.Name; _turn = 0; }
            if (on || glow > 0)
                list.Fill(a, a + new Vector2(width, row - 2), Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Raised, on ? 1 : glow * .8f), 4);
            int depth = Math.Min(2, b.Depth);
            float x = a.X + 12 + Math.Max(0, depth - 1) * 18; float dot = depth == 0 ? 6.5f : depth == 1 ? 5 : 3.4f;
            if (been) list.Disc(new(x + 6, a.Y + 16), dot, Theme.Color(Theme.Accent));
            else list.Ring(new(x + 6, a.Y + 16), dot, Theme.Color(Theme.Dim), 1.3f);
            bool gone = Gone(b);
            float end = list.Text(Fonts.Body, new(x + 22, a.Y + 16), b.Name,
                Theme.Color(gone ? Theme.Faint : on ? Theme.Text : Theme.Mix(Theme.Dim, Theme.Text, .5f)), new(0, .5f));
            if (gone) list.Line(new(x + 20, a.Y + 17), new(end + 2, a.Y + 17), Theme.Color(Theme.Danger, .8f), 1.4f);
            if (been && b.Name != Campaign.Content.Rules.HomeBody)
                list.Text(Fonts.Small, new(a.X + width - 10, a.Y + 16), "Been there", Theme.Color(Theme.Accent), new(1, .5f));
        }
        EndScroll(origin, Worlds.Length * row);
    }

    private void DrawWorld(Vector2 min, Vector2 size)
    {
        // The globe itself is the scene; dragging the open space beside the card walks round it.
        var card = new Vector2(CardWidth, size.Y); var open = new Vector2(size.X - CardWidth - Gap, size.Y);
        var screen = ImGui.GetIO().DisplaySize; _across = (min.X + open.X / 2) / screen.X;
        _size = Math.Min(.66f, open.X * .86f / screen.Y); var area = Kit.BeginArea("globe", min, open);
        ImGui.SetCursorScreenPos(min); ImGui.InvisibleButton("turn", open); _dragging = ImGui.IsItemActive();
        if (_dragging) _turn -= ImGui.GetIO().MouseDelta.X * .006; if (Focus.On) _turn -= Services.Pad.View.X * 2 * ImGui.GetIO().DeltaTime;
        Kit.EndPanel();
        var world = Shown; var b = world.Now ?? world.Was; var info = BodyInfo.For(Services.Content, b);
        bool dark = WorldEventVisuals.IsDark(b), gone = Gone(world);
        min.X += open.X + Gap;
        var canvas = Kit.BeginPanel("world", min, card); float x = min.X + 20, y = min.Y + 24, width = CardWidth - 40;
        canvas.Label(new(x, y), info?.Kind ?? (dark ? "Black hole" : world.Origin is { } from ? $"Piece of {from}" : "World"), Theme.Color(Theme.Accent));
        canvas.Text(Fonts.Big, new(x, y + 16), b.Name, Theme.Color(gone ? Theme.Dim : Theme.Text)); y += 58;
        var origin = BeginScroll("facts" + b.Name, new(x, y), new(width + 14, min.Y + size.Y - y - 14), true);
        var page = Canvas.Window; float at = origin.Y;
        if (gone) at = Paper.Write(page, Fonts.Body, new(x, at), width, Epitaph(world), Theme.Danger, 20) + 8;
        string about = info?.Description ?? (dark ? "Nothing leaves it, light included. What shows is the sky behind it, bent out of its way."
            : world.Origin is { } whole ? $"It was part of {whole}. The old ground is still on it, and nobody has drawn a map of the new." : "");
        if (gone) { page.Label(new(x, at + 4), "While it was there", Theme.Color(Theme.Dim)); at += 22; }
        if (about.Length > 0) at = Paper.Write(page, Fonts.Body, new(x, at), width, about, Theme.Mix(Theme.Dim, Theme.Text, .6f), 20) + 10;
        void Row(string label, string value) => at = Kit.Row(page, new(x, at), width, label, value);
        if (dark)
        {
            var home = Centre.Scene.Session.System[Campaign.Content.Rules.HomeBody];
            Row("Mass", $"{b.GravitationalParameter / home.GravitationalParameter:0.00} × {home.Name}");
        }
        else
        {
            Row("Radius", Ui.Format.Distance(b.Radius)); Row("Pull at the surface", $"{BodyInfo.SurfaceGravity(b):0.00} m/s²");
        }
        if (b.Atmosphere is not null)
        {
            double air = BodyInfo.SurfacePressureAtm(b); Row("Air", air < .01 ? "A trace" : $"{air:0.##} atm");
            Row("Air ends at", Ui.Format.Distance(b.AtmosphereTopRadius - b.Radius));
        }
        if (b.Rotation is { } spin) Row("Turns once in", Career.Calendar.Duration(Math.Abs(spin.SiderealPeriodSeconds)));
        if (b.Orbit is { } o && !o.IsHyperbolic)
        {
            Row($"From {b.Parent!.Name}", Ui.Format.Distance(o.SemiMajorAxis)); Row("Goes round in", Career.Calendar.Duration(o.Period));
        }
        if (world.Now is { Craters.Count: > 0 } struck) Row("Struck in our time", struck.Craters.Count == 1 ? "Once" : $"{struck.Craters.Count} times");
        if (world.Now is not null && RingOf(b) is > 0 and var ring) Row("Ring reaches", Ui.Format.Distance(ring - b.Radius));
        if (info?.Atmosphere is { Length: > 0 } sky)
        {
            at += 8; page.Label(new(x, at), "Air", Theme.Color(Theme.Dim));
            at = Paper.Write(page, Fonts.Small, new(x, at + 18), width, sky, Theme.Mix(Theme.Dim, Theme.Text, .5f), 17) + 8;
        }
        if (!gone && info?.Hazards is { Length: > 0 } hazards)
        {
            page.Label(new(x, at + 4), "Mind the", Theme.Color(Theme.Warning)); at += 24;
            foreach (string h in hazards)
            {
                page.Disc(new(x + 3, at + 5), 2, Theme.Color(Theme.Warning));
                at = Paper.Write(page, Fonts.Small, new(x + 14, at), width - 14, h, Theme.Mix(Theme.Dim, Theme.Text, .5f), 17) + 4;
            }
            at += 6;
        }
        at = DrawStrays(page, x, at, width, b.Name);
        // What was read off the small ones belongs with the one they go round.
        bool Its(string of) => of == b.Name || Campaign.Content.StrayKinds.ContainsKey(of) && Campaign.Strays.Fields.Any(f => f.Family.Around == b.Name && f.Family.Kinds.Any(k => k.Name == of));
        var known = Campaign.State.Collected.Keys.Select(k => k.Split('/')).Where(k => k.Length == 4 && Its(k[1])).ToArray();
        page.Label(new(x, at + 4), "In our notebooks", Theme.Color(Theme.Dim)); at += 24;
        if (known.Length == 0) at = Paper.Write(page, Fonts.Small, new(x, at), width, "Nothing measured yet.", Theme.Dim, 17) + 8;
        else foreach (var group in known.GroupBy(k => k[0]))
        {
            page.Text(Fonts.Small, new(x, at), Campaign.Content.Experiments.GetValueOrDefault(group.Key)?.Name ?? group.Key, Theme.Color(Theme.Text));
            page.Text(Fonts.Small, new(x + width, at), group.Count() == 1 ? "1 reading" : $"{group.Count()} readings", Theme.Color(Theme.Dim),
                new(1, 0));
            at += 18;
        }
        if (!gone && info?.Remark is { Length: > 0 } remark)
        {
            at += 10;
            page.Fill(new(x, at), new(x + 2, at + Paper.Height(Fonts.Body, width - 16, remark, 20)), Theme.Color(Theme.Accent));
            at = Paper.Write(page, Fonts.Body, new(x + 14, at + 3), width - 16, remark, Theme.Accent, 20) + 6;
        }
        EndScroll(origin, at - origin.Y); Kit.EndPanel();
    }

    /// <summary>The shelf: every stray that was gone by, the latest first, and how many were only seen.</summary>
    private float DrawStrays(Canvas page, float x, float at, float width, string around)
    {
        if (Campaign.State.Strays.Count == 0 || !Campaign.Strays.Covers(around)) return at;
        var found = Campaign.State.Strays.Select(s => (It: Campaign.Strays.Find(s.Key), s.Value)).Where(s => s.It?.Family.Around == around).ToArray(); var passed = found.Where(s => s.Value.PassedAt is not null).OrderByDescending(s => s.Value.PassedAt).ToArray();
        if (found.Length == 0) return at; page.Label(new(x, at + 4), "Lost property", Theme.Color(Theme.Dim)); at += 26;
        foreach (var (it, about) in passed)
        {
            page.Diamond(new(x + 5, at + 7), 5, Theme.Color(Theme.Mix(Ink.Hex(it!.Kind.Color), Theme.Text, .12f)));
            page.Text(Fonts.Strong, new(x + 18, at), Fonts.Strong.Fit(about.Name, width - 108), Theme.Color(Theme.Text)); page.Text(Fonts.Small, new(x + width, at + 2), Ui.Format.Distance(about.Distance ?? 0), Theme.Color(Theme.Text), new(1, 0));
            page.Text(Fonts.Small, new(x + 18, at + 18), Fonts.Small.Fit($"{Ui.Format.Distance(2 * it.Radius)} of {it.Kind.About}{(about.By is { } by ? $" · {by}" : "")}, {Career.Calendar.Day(about.PassedAt!.Value)}", width - 18), Theme.Color(Theme.Dim)); at += 40;
        }
        int seen = found.Length - passed.Length; if (seen == 0) return at + 4;
        return Paper.Write(page, Fonts.Small, new(x, at), width, (passed.Length, seen) switch { (0, 1) => "One seen, and not yet called for.", (0, _) => $"{seen} seen, and none called for.", (_, 1) => "One more seen, and not called for.", _ => $"{seen} more seen, and not called for." }, Theme.Dim, 17) + 8;
    }

    private string Epitaph(World world)
    {
        // The campaign may know of a loss that this view of the sky does not show.
        if (world.Now is not null) return "It is not there any more. This is how it looked.";
        var (around, ring, pieces) = Remains(world); string largest = pieces.Length > 0 ? pieces[0].Name : "";
        return "It is not there any more. " + (ring > 0
            ? $"What you see is what is left of it: a ring round {around.Name}" + (largest == "" ? "." : $", and {largest} somewhere in it.")
            : largest == "" ? $"This is {around.Name}, without it." : $"What you see is {largest}, the largest piece of it.");
    }

    // ---- news -----------------------------------------------------------

    private string? _story;
    private void ListNews(Vector2 min, Vector2 size, IReadOnlyList<NewsItem> news)
    {
        var origin = BeginScroll("news", min, size); var list = Canvas.Window; float width = size.X - 8;
        if (news.Count == 0) { Empty(list, min, size, "The sky has kept to the timetable."); EndScroll(origin, 1); return; }
        int n = 0; string? shown = news.Any(i => i.Id == _story) ? _story : news[0].Id;
        foreach (var item in news)
        {
            var a = origin + new Vector2(0, n++ * 62); bool on = item.Id == shown;
            if (Kit.Pick("n" + item.Id, a, new(width, 58), out float glow)) _story = item.Id;
            list.Fill(a, a + new Vector2(width, 58),
                Theme.Color(on ? new(.16f, .22f, .3f, 1) : Theme.Mix(new(.075f, .108f, .158f, .7f), new(.12f, .17f, .235f, 1), glow)), 4);
            list.Label(a + new Vector2(12, 12), item.Kicker, Theme.Color(Career.IsNew("news." + item.Id) ? Theme.Accent : Theme.Dim));
            var lines = Fonts.Small.Wrap(item.Text, width - 24);
            for (int l = 0; l < Math.Min(2, lines.Count); l++)
                list.Text(Fonts.Small, a + new Vector2(12, 28 + l * 15), l == 1 && lines.Count > 2
                    ? Fonts.Small.Fit(lines[1] + " " + lines[2], width - 24) : lines[l], Theme.Color(Theme.Text));
        }
        EndScroll(origin, n * 62);
    }

    private void DrawNews(Vector2 min, Vector2 size, IReadOnlyList<NewsItem> news)
    {
        var area = Kit.BeginArea("page", min, size);
        var item = news.FirstOrDefault(i => i.Id == _story) ?? news.FirstOrDefault();
        float width = Math.Min(size.X - 4, 760); Paper.Leaf(area, min, min + new Vector2(width, size.Y));
        float x = min.X + 34, w = width - 68, y = min.Y + 30;
        area.Text(Fonts.Big, new(min.X + width / 2, y), "The Meridian Observer", Theme.Color(Paper.Ink), new(.5f, 0));
        y += 42; area.Rule(new(x, y), w, Theme.Color(Paper.Ink)); area.Rule(new(x, y + 3), w, Theme.Color(Paper.Ink));
        area.Label(new(x, y + 13), "Pinned up by the kettle", Theme.Color(Paper.Faded));
        area.Label(new(x + w, y + 13), Career.Day(Campaign.State.TimeSeconds), Theme.Color(Paper.Faded), new(1, 0));
        y += 32; area.Rule(new(x, y), w, Theme.Color(Paper.Rule)); y += 28;
        if (item is null)
        {
            foreach (string l in Fonts.Number.Wrap("Nothing out of the ordinary has been reported from the sky. The weather is on the back.", w))
            {
                area.Text(Fonts.Number, new(x, y), l, Theme.Color(Paper.Ink)); y += 29;
            }
            Kit.EndPanel(); return;
        }
        Career.MarkSeen("news." + item.Id); area.Label(new(x, y), item.Kicker, Theme.Color(Paper.Red)); y += 24;
        foreach (string l in Fonts.Number.Wrap(item.Text, w)) { area.Text(Fonts.Number, new(x, y), l, Theme.Color(Paper.Ink)); y += 29; }
        var older = news.Where(n => n != item).Take(6).ToArray(); y += 22;
        if (older.Length > 0)
        {
            area.Rule(new(x, y), w, Theme.Color(Paper.Rule)); area.Label(new(x, y + 14), "Also this season", Theme.Color(Paper.Faded)); y += 38;
        }
        float column = (w - 28) / 2, left = y, right = y;
        for (int i = 0; i < older.Length; i++)
        {
            ref float at = ref (i % 2 == 0 ? ref left : ref right); float cx = x + i % 2 * (column + 28);
            if (at + 24 + Paper.Height(Fonts.Body, column, older[i].Text, 20) > min.Y + size.Y - 24) break;
            area.Label(new(cx, at), older[i].Kicker, Theme.Color(Paper.Red));
            at = Paper.Write(area, Fonts.Body, new(cx, at + 18), column, older[i].Text, Paper.Ink, 20) + 18;
        }
        Kit.EndPanel();
    }
}
