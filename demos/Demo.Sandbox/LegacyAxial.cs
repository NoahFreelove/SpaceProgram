using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;

namespace Demo.Sandbox;

// An axial attachment tree: each part's top port joins the previous bottom.
// Instance identities survive save/load and separation, including repeated tanks.
internal sealed record PartInstance(string Id, PartDefinition Definition);
internal sealed class LegacyAxial
{
    internal IReadOnlyList<PartDefinition> Parts { get; }
    internal IReadOnlyList<PartInstance> Instances { get; }
    internal double DryMassKg { get; }
    internal double FuelKg { get; }
    internal double ReservedFuelKg { get; }
    internal double Height { get; }
    private readonly double[] _bottomOffsets;
    internal double DragArea { get; }
    internal int SplitIndex { get; }
    internal bool CanSeparate => SplitIndex > 0;
    internal PartDefinition Engine => Parts[^1];
    internal LegacyAxial(PartDefinition[] parts) : this(parts?.Select((p, i) => new PartInstance($"part-{i:D3}", p)).ToArray()!, false) { }
    internal LegacyAxial(PartInstance[] instances, bool detached = false)
    {
        if (instances is null || instances.Length is < 3 or > 64 || instances.Any(p => p is null || string.IsNullOrWhiteSpace(p.Id)) ||
            instances.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != instances.Length)
            throw new InvalidDataException("A stack needs 3–64 uniquely identified parts.");
        var parts = instances.Select(p => p.Definition).ToArray();
        foreach (var p in parts) PartCatalog.Validate(p);
        for (int i = 1; i < parts.Length; i++)
            if (parts[i - 1].Bottom != parts[i].Top) throw new InvalidDataException("Mismatched attachment sizes; insert an adapter.");
        if (parts.Any(p => p.Kind == PartKind.LandingGear)) throw new InvalidDataException("Landing gear deployment is not implemented yet.");
        if ((!detached && (parts[0].Kind != PartKind.Command || parts.Count(p => p.Kind == PartKind.Command) != 1)) ||
            (detached && (parts[0].Kind != PartKind.Decoupler || parts.Any(p => p.Kind == PartKind.Command))))
            throw new InvalidDataException("A command tops a craft; a separator tops a detached booster.");
        int tanks = 0, engines = 0;
        for (int i = 1; i < parts.Length; i++)
        {
            switch (parts[i].Kind)
            {
                case PartKind.Tank: if (engines != 0) throw new InvalidDataException("Tanks must be above their stage engine."); tanks++; break;
                case PartKind.Adapter: if (engines != 0) throw new InvalidDataException("Adapters must be above their stage engine."); break;
                case PartKind.Engine: if (tanks == 0 || engines != 0) throw new InvalidDataException("Each stage needs tanks and one engine."); engines++; break;
                case PartKind.Decoupler:
                    if (engines != 1 || detached || parts.Take(i).Any(p => p.Kind == PartKind.Decoupler)) throw new InvalidDataException("A two-stage stack separates below its upper engine.");
                    tanks = engines = 0; break;
                default: throw new InvalidDataException("Unsupported axial attachment.");
            }
        }
        if (parts[^1].Kind != PartKind.Engine || engines != 1) throw new InvalidDataException("Each stack must end in an engine.");
        Instances = Array.AsReadOnly((PartInstance[])instances.Clone());
        Parts = Array.AsReadOnly(parts);
        SplitIndex = Array.FindLastIndex(parts, p => p.Kind == PartKind.Decoupler);
        DryMassKg = parts.Sum(p => p.DryMassKg); FuelKg = parts.Sum(p => p.FuelKg);
        ReservedFuelKg = CanSeparate ? parts.Take(SplitIndex).Sum(p => p.FuelKg) : 0;
        Height = parts.Sum(PartDimensions.Height);
        _bottomOffsets = new double[parts.Length]; double offset = 0;
        for (int i = parts.Length - 1; i >= 0; i--) { _bottomOffsets[i] = offset; offset += PartDimensions.Height(parts[i]); }
        DragArea = Math.PI * Math.Pow(parts.Max(p => Math.Max(PartCatalog.Diameter(p.Top), PartCatalog.Diameter(p.Bottom))) / 2, 2);
        if (!double.IsFinite(DryMassKg + FuelKg)) throw new InvalidDataException("Craft mass overflow.");
    }
    internal double ActiveFuel(double mass) => Math.Max(0, mass - DryMassKg - ReservedFuelKg);
    internal double[] TankFuel(double mass)
    {
        double remaining = Math.Clamp(mass - DryMassKg, 0, FuelKg);
        var fuel = new double[Parts.Count];
        // Fill top to bottom = drain the bottom tank of the active stage first.
        for (int i = 0; i < fuel.Length; i++) { fuel[i] = Math.Min(Parts[i].FuelKg, remaining); remaining -= fuel[i]; }
        return fuel;
    }
    internal IReadOnlyList<double> BottomOffsets => _bottomOffsets;
    internal MassProperties MassAt(double mass)
    {
        double[] fuel = TankFuel(mass);
        var offsets = BottomOffsets;
        var properties = new MassProperties[Parts.Count];
        for (int i = 0; i < properties.Length; i++)
        {
            var part = Parts[i]; double m = part.DryMassKg + fuel[i], h = PartDimensions.Height(part);
            double r = Math.Max(PartCatalog.Diameter(part.Top), PartCatalog.Diameter(part.Bottom)) / 2;
            double side = m * (3 * r * r + h * h) / 12;
            properties[i] = new(m, new Vec3d(0, offsets[i] + h / 2, 0), InertiaTensor.FromPrincipalMoments(side, m * r * r / 2, side));
        }
        // Keep authoritative integrated mass bits; the fold can round differently.
        return MassProperties.Combine(properties) with { MassKg = mass };
    }
    internal (LegacyAxial Upper, LegacyAxial Booster) Split()
    {
        if (!CanSeparate) throw new InvalidOperationException("No separator remains.");
        return (new(Instances.Take(SplitIndex).ToArray()), new(Instances.Skip(SplitIndex).ToArray(), true));
    }
    internal string SaveBlueprint() => JsonSerializer.Serialize(new Blueprint(1, Instances.ToArray()));
    internal static LegacyAxial LoadBlueprint(string json)
    {
        var data = JsonSerializer.Deserialize<Blueprint>(json);
        if (data is null || data.Version != 1) throw new InvalidDataException("Unsupported craft blueprint.");
        return new(data.Parts);
    }
    private sealed record Blueprint(int Version, PartInstance[] Parts);
}
