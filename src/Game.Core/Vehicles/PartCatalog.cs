using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Game.Craft;

namespace Game.Core.Vehicles;

/// <summary>Every buildable part, merged from the <c>parts</c> category of all packs.</summary>
public sealed class PartCatalog : IPartSource
{
    private readonly Dictionary<string, PartDefinition> _byId = new(StringComparer.Ordinal);
    public IReadOnlyList<PartDefinition> Parts { get; }

    public PartCatalog(ContentDatabase content)
    {
        var parts = new List<PartDefinition>();
        foreach (var part in content.All<PartDefinition>("parts"))
            try { PartRules.Validate(part); parts.Add(part); _byId.Add(part.Id, part); }
            catch (InvalidDataException ex) { content.ReportIssue(content.Find("parts", part.Id)!, ex.Message); }
        Parts = parts;
    }

    public PartDefinition this[string id] => _byId.TryGetValue(id, out var part) ? part : throw new InvalidDataException($"Unknown part: {id}.");
    public bool TryGet(string id, out PartDefinition? part) => _byId.TryGetValue(id, out part);
    public PartDefinition? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>Turns a design into a vehicle. Throws with the player-readable reasons when it cannot fly;
    /// check <see cref="DesignCompiler.Compile"/> first to show them instead.</summary>
    public CraftLoadout Build(CraftDesign design)
    {
        var compiled = DesignCompiler.Compile(design, this);
        return compiled.CanFly ? new(compiled.Blueprint!)
            : throw new InvalidDataException($"{design.Name} cannot fly: " + string.Join(" ", compiled.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message)));
    }

    /// <summary>Ready-made craft from the <c>crafts</c> category of all packs.</summary>
    public static IReadOnlyList<CraftDesign> StockCrafts(ContentDatabase content) => content.All<CraftDesign>("crafts");

    /// <summary>A command pod over a stack of tanks and an engine, with an optional wider booster stage.</summary>
    public CraftLoadout Assemble(PartSize upperSize, string upperEngine, int upperTanks, bool landingGear = false,
        PartSize? boosterSize = null, string boosterEngine = "heavy", int boosterTanks = 1)
    {
        var parts = new List<PartDefinition> { this[$"command-{upperSize}"] };
        for (int i = 0; i < upperTanks; i++) parts.Add(this[$"tank-{upperSize}"]);
        if (landingGear) parts.Add(this[$"gear-{upperSize}"]);
        parts.Add(this[$"{upperEngine}-{upperSize}"]);
        if (boosterSize is { } booster)
        {
            if (booster < upperSize) throw new InvalidDataException("The booster must be at least as wide as the upper stage.");
            parts.Add(this[$"decoupler-{upperSize}"]);
            for (var size = upperSize; size < booster; size++) parts.Add(this[$"adapter-{size}-{size + 1}"]);
            for (int i = 0; i < boosterTanks; i++) parts.Add(this[$"tank-{booster}"]);
            parts.Add(this[$"{boosterEngine}-{booster}"]);
        }
        return CraftLoadout.FromStack(parts);
    }
}
