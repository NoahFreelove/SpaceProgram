using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;

namespace Game.Core.World;

/// <summary>One sort of small body, and what an instrument gets out of it.</summary>
/// <param name="Name">What a reading of one is filed under, in the singular: "Iron stray".</param>
/// <param name="Share">How common it is beside the others of its family.</param>
/// <param name="Science">Worth of a reading, like a world's own multiplier.</param>
/// <param name="Favours">The experiment that gets twice as much out of this kind as out of any other.</param>
/// <param name="Tail">Length of what the Sun blows off it, metres at the distance of the home world. Zero for anything that does not melt.</param>
public sealed record StrayKind(string Id, string Name, string About, double Share = 1, double Science = 5, string? Favours = null, string Color = "#8E867C", double Tail = 0);

/// <summary>A ring of space with small bodies strewn over it. Lengths in metres, the angle in degrees.</summary>
/// <param name="Eccentricity">The longest and thinnest orbit any of them has; the rest lie between that and a circle.</param>
/// <param name="Smallest">Radius of the most common ones. Twice the size is a quarter as many.</param>
public sealed record StrayBelt(int Count, double From, double To, double Eccentricity = .15, double Inclination = 1.5, double Smallest = 300, double Largest = 6000);

/// <summary>Small bodies that go their own way round a star or a planet (category <c>strays</c>). Where each of them is follows
/// from this and the career's seed, so none is ever saved.</summary>
/// <param name="Sight">How far off one is noticed: metres for each metre of its radius, in the sunlight there is at the home world.</param>
/// <param name="Watch">The experiment whose instrument a craft needs to notice them.</param>
/// <param name="Pass">Close enough to measure, metres.</param>
/// <param name="Limit">Detours dearer than this are not worth mentioning, m/s.</param>
/// <param name="Names">Given out in an order of the career's own as they are found.</param>
public sealed record StrayFamily(string Id, string Name, string Around, StrayBelt[] Belts, StrayKind[] Kinds, string[] Names, double Sight = 5e6, string? Watch = "imaging",
    double Pass = 5e6, double Limit = 250);

/// <summary>One of them.</summary>
public sealed record Stray(string Id, StrayFamily Family, StrayKind Kind, double Radius, OrbitalElements Orbit)
{
    public OrbitalState At(double seconds) => OrbitalMechanics.ToStateVectors(Orbit, seconds);
}

/// <summary>Every stray of one family, dealt from a seed. The same seed and the same content always give the same sky.</summary>
public sealed class StrayField
{
    private readonly (OrbitalElements Orbit, double Radius, int Kind)[] _all; private readonly ulong _seed;
    public StrayFamily Family { get; }
    public int Count => _all.Length;
    /// <summary>Distance from the star at which <see cref="StrayFamily.Sight"/> holds.</summary>
    public double Daylight { get; }

    /// <param name="mu">Of the body they go round.</param>
    /// <param name="daylight">How far the home world is from its star.</param>
    public StrayField(StrayFamily family, double mu, double daylight, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(family); Family = family; Daylight = daylight; _seed = seed; foreach (char c in family.Id) _seed = Mixed(_seed ^ c);
        _all = new (OrbitalElements, double, int)[family.Belts.Sum(b => b.Count)]; int n = 0; double shares = family.Kinds.Sum(k => k.Share);
        foreach (var belt in family.Belts)
            for (int i = 0; i < belt.Count; i++, n++)
            {
                double Roll(int k) => (Mixed(_seed + (ulong)n * 16 + (ulong)k) >> 11) * (1.0 / (1UL << 53)); const double turn = 2 * Math.PI;
                double size = Math.Sqrt(belt.From * belt.From + (belt.To * belt.To - belt.From * belt.From) * Roll(0)), least = belt.Smallest / belt.Largest;
                double radius = belt.Smallest / Math.Sqrt(1 - Roll(1) * (1 - least * least)), pick = Roll(7) * shares; int kind = 0;
                while (kind < family.Kinds.Length - 1 && (pick -= family.Kinds[kind].Share) >= 0) kind++;
                _all[n] = (new(size, belt.Eccentricity * Roll(2), belt.Inclination * Math.PI / 180 * Math.Sqrt(Roll(3)), turn * Roll(4), turn * Roll(5), turn * Roll(6), 0, mu), radius, kind);
            }
    }

    public Stray this[int index] { get { var (orbit, radius, kind) = _all[index]; return new($"{Family.Id}/{index}", Family, Family.Kinds[kind], radius, orbit); } }
    internal ref readonly OrbitalElements OrbitOf(int index) => ref _all[index].Orbit;
    /// <summary>How far off this one can be made out where a certain amount of sunlight falls on it.</summary>
    internal double SightOf(int index, double fromStar) => Family.Sight * _all[index].Radius * Daylight / fromStar;

    /// <summary>The one an id belongs to, or null when the family has changed since and it is gone.</summary>
    public Stray? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id); int slash = id.LastIndexOf('/');
        return slash > 0 && id[..slash] == Family.Id && int.TryParse(id[(slash + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n < Count ? this[n] : null;
    }

    /// <summary>What the next one to be found is called.</summary>
    /// <param name="found">How many of the family already have a name.</param>
    public string NameFor(int found)
    {
        var names = Family.Names; if (names.Length == 0) return $"{Family.Name} {found + 1}";
        int[] order = Enumerable.Range(0, names.Length).ToArray();
        for (int i = order.Length - 1; i > 0; i--) { int j = (int)(Mixed(_seed ^ (ulong)i * 977) % (ulong)(i + 1)); (order[i], order[j]) = (order[j], order[i]); }
        string name = names[order[found % names.Length]]; int again = found / names.Length; return again == 0 ? name : $"{name} {again + 1}";
    }

    /// <summary>SplitMix64, once: neighbouring numbers in, unrelated numbers out.</summary>
    private static ulong Mixed(ulong z)
    {
        z = unchecked(z + 0x9E3779B97F4A7C15UL); z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL); z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL); return z ^ (z >> 31);
    }

    /// <summary>All families of the installed content that have something to go round in this system.</summary>
    public static IReadOnlyList<StrayField> All(ContentDatabase content, StarSystem system, string home, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(system);
        double daylight = 0; for (var b = system.Bodies.FirstOrDefault(b => b.Name == home); b?.Orbit is { } orbit; b = b.Parent) daylight = Math.Abs(orbit.SemiMajorAxis);
        return content.All<StrayFamily>("strays").Select(f => system.Bodies.FirstOrDefault(b => b.Name == f.Around) is { } centre
            ? new StrayField(f, centre.GravitationalParameter, daylight > 0 ? daylight : 1, seed) : null).OfType<StrayField>().ToArray();
    }
}
