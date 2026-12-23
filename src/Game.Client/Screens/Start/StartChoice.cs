using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Engine.Sim;
using Game.Client.Screens.Hangar;
using Game.Client.Ui;
using Ground = Game.Client.Screens.Hangar.Ground;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;

namespace Game.Client.Screens.Start;

/// <summary>A planet and everything that goes round it, or a star by itself.</summary>
/// <param name="Apart">Another sun, after the worlds of the one before it: it begins a row of its own.</param>
internal sealed record WorldGroup(IReadOnlyList<CelestialBody> Worlds, bool Apart = false);
/// <summary>One star system as the list shows it.</summary>
internal sealed record SystemWorlds(WorldDefinition Definition, StarSystem System, IReadOnlyList<WorldGroup> Groups);

/// <summary>Where and how a flight of the sandbox shall begin, as far as it has been chosen, and what there is to say about it. No drawing.</summary>
internal sealed class StartChoice
{
    private readonly ContentDatabase _content;
    private readonly Dictionary<(string, string, StartWay, double?, double?), StartSpot> _spots = [];

    /// <summary>What is going to fly; null when only the worlds are of interest.</summary>
    internal CraftLoadout? Craft { get => _craft; set { if (!ReferenceEquals(_craft, value)) _climbs.Clear(); _craft = value; } }
    private CraftLoadout? _craft;
    /// <summary>Climbs flown on paper with this craft, or on their way.</summary>
    private readonly Dictionary<(string System, string Body, double Ground, double Latitude), Task<Climb?>> _climbs = [];
    internal IReadOnlyList<SystemWorlds> Systems { get; }
    internal SystemWorlds System { get; private set; }
    internal CelestialBody Body { get; private set; }
    /// <summary>The way that was flown last, which stands out a little.</summary>
    internal StartWay Way { get; set; }
    /// <summary>Metres; null for a low orbit.</summary>
    internal double? Altitude { get; set; }
    internal double Inclination { get; set; }
    /// <summary>The spot that was pointed at, good or bad; null for the usual one.</summary>
    internal (double Latitude, double Longitude)? Asked { get; private set; }
    internal StartHour Hour { get; set; }
    internal HashSet<string> Events { get; } = new(StringComparer.Ordinal);

    internal StartChoice(ContentDatabase content, CraftLoadout? craft, FlightStart? last)
    {
        _content = content; Craft = craft;
        Systems = SystemsOf(content);
        System = Systems.FirstOrDefault(s => s.Definition.Id == last?.System) ?? Systems[0];
        Body = System.System.Bodies.FirstOrDefault(b => b.Name == last?.Body && !b.IsBarycentre) ?? MainOf(System); Way = FlightStart.HasGround(Body) ? StartWay.Pad : StartWay.Orbit;
        if (last is null || Body.Name != last.Body || !FlightStart.Allows(Body, last.Way)) return;
        Way = last.Way; Altitude = last.Altitude; Inclination = last.Inclination; Hour = last.Hour; if (last is { Latitude: { } lat, Longitude: { } lon }) Asked = (lat, lon);
    }

    private static readonly ConditionalWeakTable<ContentDatabase, IReadOnlyList<SystemWorlds>> Built = []; private static readonly ConditionalWeakTable<CelestialBody, Lazy<StartSpot>> Usual = [];
    /// <summary>Every star system, the one a new game plays in first. The same ones each time, so that what is found out about them lasts.</summary>
    internal static IReadOnlyList<SystemWorlds> SystemsOf(ContentDatabase content) =>
        Built.GetValue(content, c => c.All<WorldDefinition>("systems").OrderBy(w => w.Id != StartPlan.Home(c).Id).ThenBy(w => w.Name, StringComparer.Ordinal).Select(Worlds).ToArray());
    /// <summary>Where a flight begins on a world when nobody has said. Looking for good ground can take longer than a frame, so it is kept, and may be asked for ahead of time from another thread.</summary>
    internal static StartSpot UsualSpotOn(ContentDatabase content, CelestialBody body) => Usual.GetValue(body, b => new(() => StartSpots.Default(content, b))).Value;

    private static SystemWorlds Worlds(WorldDefinition world)
    {
        var system = world.Build(); var groups = new List<WorldGroup>(); Add(system.Root); return new(world, system, groups);
        // Nearest the star first. What goes round a planet stands beside it, and so does what goes round that.
        IEnumerable<CelestialBody> Outwards(CelestialBody body) => body.Children.OrderBy(c => c.Orbit!.Value.SemiMajorAxis);
        IEnumerable<CelestialBody> With(CelestialBody body) => Outwards(body).SelectMany(With).Prepend(body);
        void Add(CelestialBody body)
        {
            if (!body.IsCentre) { groups.Add(new([.. With(body)])); return; }
            // The point between two suns is no place to go to. The suns come first, then what goes round both.
            if (!body.IsBarycentre) groups.Add(new([body], groups.Count > 0 && !FlightStart.IsStar(groups[^1].Worlds[0]))); var children = body.IsBarycentre ? body.Children.Take(2).Concat(Outwards(body).Where(c => !body.Children.Take(2).Contains(c))) : Outwards(body);
            foreach (var child in children) Add(child);
        }
    }

    /// <summary>The world of a system that one gets to see first: the one with a launch site, or else one to stand on.</summary>
    internal static CelestialBody MainOf(SystemWorlds system) => system.System.Bodies.FirstOrDefault(b => StartPlan.Site(system.Definition, b.Name) is not null) ?? system.System.Bodies.FirstOrDefault(FlightStart.HasGround) ?? system.Groups[0].Worlds[0];

    internal void Pick(SystemWorlds system, CelestialBody body)
    {
        if (Body == body) return;
        if (System != system) Events.RemoveWhere(id => !Sets(system).Any(s => s.Id == id)); System = system; Body = body; Altitude = null; Asked = null;
    }
    internal void PointAt(double latitude, double longitude) => Asked = (latitude, longitude);
    internal void UsualSpot() => Asked = null;

    internal bool Allows(StartWay way) => FlightStart.Allows(Body, way);
    /// <summary>Why there is only the orbit, or null.</summary>
    internal string? WhyOnlyOrbit => FlightStart.HasGround(Body) ? null : FlightStart.IsStar(Body) ? "A star has no ground, and nothing that lands on one comes back." : "There is no ground here, only gas that gets thicker all the way down.";

    internal FlightStart For(StartWay way)
    {
        var start = new FlightStart(System.Definition.Id, Body.Name, way) { Hour = way == StartWay.Orbit ? StartHour.Daylight : Hour };
        return way == StartWay.Orbit ? start with { Altitude = Altitude, Inclination = Inclination } : Asked is { } at ? start.At(at.Latitude, at.Longitude) : start;
    }
    /// <summary>The ground a way comes down to or stands on.</summary>
    internal StartSpot SpotFor(StartWay way)
    {
        var key = (System.Definition.Id, Body.Name, way == StartWay.Pad ? way : StartWay.Ground, Asked?.Latitude, Asked?.Longitude);
        return _spots.TryGetValue(key, out var known) ? known : _spots[key] = Asked is null && (way != StartWay.Pad || StartPlan.Site(System.Definition, Body.Name) is null) ? UsualSpotOn(_content, Body) : StartPlan.Settle(_content, System.Definition, System.System, For(way)).Spot!;
    }
    /// <summary>Name of the place a spot is in, or its coordinates.</summary>
    internal string NameOf(StartSpot spot) => StartPlan.Site(System.Definition, Body.Name) is { } site && Geography.Direction(site.Latitude, site.Longitude) is var there && (there - spot.Direction).Length * Body.Radius < 3000 ? site.Name
        : Place.At(_content, Body, spot.Direction)?.Name ?? Coordinates(spot.Latitude, spot.Longitude);
    internal string? NamedPlace(StartSpot spot) => NameOf(spot) is var name && name != Coordinates(spot.Latitude, spot.Longitude) ? name : null;
    internal static string Coordinates(double latitude, double longitude) => $"{Math.Abs(latitude):0.0}° {(latitude < 0 ? 'S' : 'N')}, {Math.Abs(longitude):0.0}° {(longitude < 0 ? 'W' : 'E')}";
    /// <summary>The longitude to show a world from at first: over its launch site or a place that somebody has named.</summary>
    internal static double BestSide(ContentDatabase content, CelestialBody body) => FlightStart.HasGround(body) ? UsualSpotOn(content, body).Longitude : 0;
    internal IReadOnlyList<Place> Places => Place.On(_content, Body).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();

    /// <summary>What was wrong with the spot that was asked for, and where the craft goes instead; null when nothing was.</summary>
    internal string? AboutSpot(StartWay way)
    {
        var spot = SpotFor(way); if (Asked is null || spot.Trouble == SpotTrouble.None) return null;
        string wrong = spot.Trouble == SpotTrouble.Water ? "That is water." : "That ground is too steep.";
        return spot.Level ? $"{wrong} The nearest good ground is {Format.Distance(spot.MovedMeters)} away." : $"{wrong} Nothing here is level, so this is the best of it.";
    }

    // ---- in words ---------------------------------------------------------

    internal static string Name(StartWay way) => way switch { StartWay.Orbit => "In orbit", StartWay.Descent => "Coming down", StartWay.Ground => "On the ground", _ => "On a launch pad" };
    /// <summary>For a button that goes there at once.</summary>
    internal static string Say(FlightStart start) => start.Way switch { StartWay.Orbit => $"in orbit round {start.Body}", StartWay.Descent => $"coming down on {start.Body}", StartWay.Ground => $"on the ground on {start.Body}", _ => $"on a launch pad on {start.Body}" };
    internal double OrbitAltitude => Math.Clamp(Altitude ?? FlightStart.LowestAltitude(Body), FlightStart.LowestAltitude(Body), FlightStart.HighestAltitude(Body));
    internal string About(StartWay way)
    {
        if (way == StartWay.Orbit)
        {
            double radius = Body.Radius + OrbitAltitude, period = 2 * Math.PI * Math.Sqrt(radius * radius * radius / Body.GravitationalParameter); return $"{Format.Distance(OrbitAltitude)} up, once round in {Span(period)}";
        }
        var spot = SpotFor(way); string where = NameOf(spot); if (Asked is null && Hour != StartHour.Daylight) where += $", {InWords(Hour)}";
        if (way == StartWay.Descent && Craft is { } craft) return $"{Format.Distance(StartPlan.ApproachTo(Body, Body.SurfaceRadiusAt(spot.Direction) - Body.Radius, craft.MassKg, craft.DragArea).Height)} above {where}";
        return where;
    }
    internal static string InWords(StartHour hour) => hour switch { StartHour.Dawn => "at dawn", StartHour.Noon => "at noon", StartHour.Dusk => "at dusk", StartHour.Night => "at night", _ => "by day" };
    internal static string Span(double seconds) => seconds < 5400 ? $"{seconds / 60:0} minutes" : seconds < 48 * 3600 ? $"{seconds / 3600:0.0} hours" : $"{seconds / 86400:0} days";

    internal string Kind => FlightStart.IsStar(Body) ? "Star" : !FlightStart.HasGround(Body) ? "Gas giant" : Body.Parent!.IsCentre ? "Planet" : $"Moon of {Body.Parent!.Name}";
    /// <summary>The first thing the planetarium says about the world, and what one ought to know before starting there. "Home." alone would be a little short.</summary>
    internal string Sentence
    {
        get
        {
            if (BodyInfo.For(_content, Body) is not { Description: { Length: > 0 } text } info) return "Nobody has written anything about this world yet.";
            for (int end = text.IndexOf(". ", StringComparison.Ordinal); end > 0; end = text.IndexOf(". ", end + 1, StringComparison.Ordinal)) if (end >= 40) { text = text[..(end + 1)]; break; }
            return info.StartNote is { Length: > 0 } note ? $"{text} {note}" : text;
        }
    }
    internal IReadOnlyList<(string Label, string Value)> Figures
    {
        get
        {
            double air = BodyInfo.SurfacePressureAtm(Body); var list = new List<(string, string)> { ("Gravity", $"{BodyInfo.SurfaceGravity(Body) / 9.80665:0.00} g"), ("Air", air <= 0 ? "None" : !FlightStart.HasGround(Body) ? "Bottomless" : $"{air.ToString(air < 10 ? "0.##" : "0", global::System.Globalization.CultureInfo.InvariantCulture)} atm") };
            list.Add(("Across", $"{Body.Radius / 500:N0} km")); return list;
        }
    }

    // ---- will it fly? -------------------------------------------------------

    /// <summary>What there is to say about a craft and a world.</summary>
    /// <param name="Bad">It will not leave the ground, or not come down in one piece.</param>
    /// <param name="Hint">Nothing is wrong. It is good to know.</param>
    internal readonly record struct Word(string Text, bool Bad = false, bool Hint = false);
    /// <summary>m/s left in orbit below which a climb is a near thing.</summary>
    private const double Near = 300;
    /// <summary>Metres that a craft may have to go straight up before that is worth a word.</summary>
    private const double High = 5000;

    /// <summary>What the craft can do here: thrust against its weight from the hangar's own figures, and the way up flown on paper where there is air.</summary>
    /// <param name="wait">Whether to wait for the climb on paper. Without it there is nothing to say until that is done.</param>
    internal Word? Verdict(StartWay way, bool wait = false)
    {
        if (Craft is null || way == StartWay.Orbit || !FlightStart.HasGround(Body)) return null; var here = Ground.Of(System.System, Body.Name)[0]; var figures = CraftFigures.Of(Craft.Assembly, here, false); double lift = figures.LaunchTwr;
        if (way == StartWay.Descent)
        {
            bool chute = Craft.Parts.Any(p => p.Definition.Parachute is not null) && Body.Atmosphere is not null;
            return lift >= 1.05 || chute ? null : lift <= 0 ? new("Nothing aboard can slow it down.", true) : new($"Its engines push with {lift * 100:0}% of its weight here. That will not stop it.", true);
        }
        if (lift <= 0) return new("It has no engine to leave with.", true);
        if (lift < 1.02) return new($"It cannot lift off here. Its engines push with {Math.Min(99, lift * 100):0}% of its weight.", true);
        if (Body.Atmosphere is not null) return WayUp(way, wait) is { } climb ? About(climb) : null;
        double has = CraftFigures.Of(Craft.Assembly, here, true).Stages.Sum(s => s.DeltaV), takes = StartPlan.WayUp(Body);
        return has < takes ? new($"It can lift off, but not reach orbit. That takes about {Round(takes):N0} m/s, and it has {Round(has):N0}.") : null;
    }
    private static Word? About(Climb climb) => climb switch
    {
        { Reaches: false, SpareDeltaV: > 0, Burned: { } part } => new($"It has the fuel to reach orbit, but the heat on the way takes its {part.Name}."),
        { Reaches: false, Lost: true } => new("It can lift off, but not reach orbit. In air this thick it cannot keep its nose ahead."),
        { Reaches: false } => new($"It can lift off, but not reach orbit. About {Math.Max(50, Round(-climb.SpareDeltaV)):N0} m/s are missing."),
        { SpareDeltaV: < Near } => new("It can only just reach orbit, if it is flown well."),
        { Profile.TurnStart: > High } => new($"The air is thick. Climb straight up at low throttle until {climb.Profile.TurnStart / 1000:0} km, then lean over.", Hint: true),
        _ => null,
    };
    /// <summary>The climb through the air of this world, flown on paper on another thread and kept until the craft changes; null until it is done.</summary>
    private Climb? WayUp(StartWay way, bool wait)
    {
        var spot = SpotFor(way); double ground = Math.Max(0, Body.SurfaceRadiusAt(spot.Direction) - Body.Radius), latitude = spot.Latitude; var key = (System.Definition.Id, Body.Name, ground, latitude);
        if (!_climbs.TryGetValue(key, out var climb)) { var craft = Craft!.Assembly; var body = Body; _climbs[key] = climb = Task.Run(() => Climb.Of(craft, body, ground, latitude)); }
        return wait || climb.IsCompletedSuccessfully ? climb.GetAwaiter().GetResult() : null;
    }
    /// <summary>Whether something has to come off before the craft can stand on its legs.</summary>
    internal bool LegsAreHigherUp => Craft is { HasLandingGear: true } craft && craft.Parts.Where(p => p.Definition.Kind == PartKind.LandingLeg).Select(p => p.Pose.Position.Y).DefaultIfEmpty(0).Min() is var legs && craft.Parts.Any(p => p.Definition.Kind == PartKind.Decoupler && p.Pose.Position.Y < legs);
    private static double Round(double speed) => Math.Round(speed / 50) * 50;

    // ---- what else happens ---------------------------------------------------

    /// <summary>Events that can happen in this system.</summary>
    /// <summary>Worlds that collide are worked out but not drawn yet. Take this away together with the first picture of it.</summary>
    private static readonly string[] NotYetToBeSeen = ["luna-falls", "pebble-falls", "moons-meet"];
    internal IReadOnlyList<WorldEventSet> Sets() => Sets(System);
    private readonly Dictionary<string, IReadOnlyList<WorldEventSet>> _sets = new(StringComparer.Ordinal);
    private IReadOnlyList<WorldEventSet> Sets(SystemWorlds system)
    {
        if (_sets.TryGetValue(system.Definition.Id, out var known)) return known;
        return _sets[system.Definition.Id] = _content.All<WorldEventSet>("events").Where(s => s.World is null || s.World == system.Definition.Id).Where(s => !NotYetToBeSeen.Contains(s.Id)).Where(Fits).OrderBy(s => s.Name, StringComparer.Ordinal).ToArray();
        // One without a world of its own may still be about a planet that is not here.
        bool Fits(WorldEventSet set) { try { set.Build(system.System); return true; } catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or KeyNotFoundException) { return false; } }
    }
}
