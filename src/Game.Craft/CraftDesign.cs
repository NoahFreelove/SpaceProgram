using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Game.Craft;

/// <summary>Where a part sits on its parent.</summary>
public enum DesignSocket { Bottom, Top, Side }

/// <summary>Looks up catalog parts by id. Returns null for a part that is not installed.</summary>
public interface IPartSource { PartDefinition? Find(string id); }

/// <summary>One node of a design.</summary>
/// <param name="Id">Unique within the design; stages refer to it.</param>
/// <param name="Part">Catalog id.</param>
/// <param name="Parent">Node it is attached to; null for the root.</param>
/// <param name="Angle">Side mounts: degrees around the parent from +X towards +Z.</param>
/// <param name="Height">Side mounts: where this part's middle sits above the parent's bottom, metres.</param>
/// <param name="Symmetry">Side mounts: number of evenly spaced copies. Everything attached to this node is
/// copied with it, so a booster is designed once however many there are.</param>
public sealed record DesignPart(string Id, string Part,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] DesignSocket At = DesignSocket.Bottom,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Angle = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Height = 0,
    int Symmetry = 1);

/// <summary>
/// What the hangar edits and what <c>content/*/crafts</c> and player craft files hold: catalog part ids and how
/// they join. Immutable; <see cref="CraftEditor"/> makes changed copies and <see cref="DesignCompiler"/> turns
/// one into something that flies.
/// </summary>
/// <param name="Stages">Node ids fired by each press of the stage key, first press first.
/// Null means automatic staging.</param>
public sealed record CraftDesign(string Id, string Name, IReadOnlyList<DesignPart> Parts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<IReadOnlyList<string>>? Stages = null,
    string Description = "", string Author = "")
{
    /// <summary>The mods its parts are from, to name one that is gone. Null for a craft of the game's own parts.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<UsedMod>? Mods { get; init; }

    public static CraftDesign Empty(string name = "Untitled craft") => new("untitled", name, []);
    [JsonIgnore] public DesignPart? Root => Parts.FirstOrDefault(p => p.Parent is null);
    public DesignPart? Find(string? id) => id is null ? null : Parts.FirstOrDefault(p => p.Id == id);

    /// <summary>A node and everything attached to it, parents first.</summary>
    public IReadOnlyList<DesignPart> Branch(string id)
    {
        var branch = new List<DesignPart>(); if (Find(id) is not { } first) return branch;
        branch.Add(first); var seen = new HashSet<string> { id };
        for (int i = 0; i < branch.Count; i++)
            foreach (var child in Parts) if (child.Parent == branch[i].Id && seen.Add(child.Id)) branch.Add(child);
        return branch;
    }
}

public enum IssueSeverity { Info, Warning, Error }

/// <summary>Something the player should know about a design. Errors stop it from flying.</summary>
/// <param name="Code">Stable identifier for tests, help links and localisation.</param>
/// <param name="PartId">The node to highlight, when there is one.</param>
public sealed record DesignIssue(IssueSeverity Severity, string Code, string Message, string? PartId = null);

/// <summary>A design checked and expanded.</summary>
/// <param name="Blueprint">Null when nothing usable could be built.</param>
/// <param name="Stages">The staging in effect: the design's own, or the automatic one.</param>
/// <param name="NodeOf">Design node behind each expanded instance id.</param>
public sealed record CompiledDesign(CraftBlueprint? Blueprint, CraftAssembly? Assembly, IReadOnlyList<DesignIssue> Issues,
    IReadOnlyList<IReadOnlyList<string>> Stages, IReadOnlyDictionary<string, string> NodeOf)
{
    public bool CanFly => Assembly is not null && Issues.All(i => i.Severity != IssueSeverity.Error);
}
