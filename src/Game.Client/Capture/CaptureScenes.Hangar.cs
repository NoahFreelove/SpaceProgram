using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Screens;
using Game.Client.Screens.Hangar;
using Game.Core.Flight;
using Game.Craft;
using Silk.NET.Input;

namespace Game.Client.Capture;

/// <summary>Works the hangar with a made-up mouse: it moves to cards and joints, presses and lets go, and everything after
/// that takes the same way as a real one.</summary>
internal sealed class HangarRehearsal(GameServices services, HangarScreen hangar)
{
    internal HangarScreen Hangar => hangar;
    /// <summary>What is showing now, which after a launch is no longer the hangar.</summary>
    internal IScreen Current { get; set; } = hangar;
    private HangarBench Bench => hangar.Bench;

    internal IEnumerable<int> Do(Action act, int wait = 2) { act(); yield return wait; }
    internal IEnumerable<int> Wait(int frames) { yield return frames; }
    internal Vector2 Screen => services.Ui.Size;

    /// <summary>Takes a stage by its head and carries it over another without letting go.</summary>
    internal IEnumerable<int> DragStage(int from, int to)
    {
        Vector2 Head(int stage) { var card = hangar.Panel.Cards.First(c => c.Index == stage); return new(Screen.X - 200, card.Top + 14); }
        foreach (int w in Glide(() => Head(from))) yield return w;
        services.Ui.ScriptedPress = true; yield return 2; var target = Head(to) - new Vector2(0, 12);
        foreach (int w in Glide(() => target)) yield return w;
    }

    private IEnumerable<int> Glide(Func<Vector2> to, int frames = 10)
    {
        Vector2 from = services.Ui.ScriptedPointer ?? new(services.Ui.Size.X / 2, services.Ui.Size.Y * .8f);
        for (int i = 1; i <= frames; i++)
        {
            float f = i / (float)frames; services.Ui.ScriptedPointer = Vector2.Lerp(from, to(), f * f * (3 - 2 * f)); yield return 1;
        }
    }
    internal IEnumerable<int> To(Func<Vector2> to, int frames = 10) => Glide(to, frames);
    internal IEnumerable<int> Click(int hold = 2)
    { services.Ui.ScriptedPress = true; yield return hold; services.Ui.ScriptedPress = false; yield return 2; }

    /// <summary>Opens the right shelf, clicks the card and brings the part into the hall.</summary>
    internal IEnumerable<int> Take(string part)
    {
        var definition = services.Parts[part];
        hangar.Shelf.Query = new(PartRules.CategoryOf(definition), PartDimensions.IsSurfacePart(definition) ? null : PartFacts.Size(definition));
        yield return 3;
        if (hangar.Shelf.CardOf(part) is null) { hangar.Shelf.Query = new(Search: definition.Name); yield return 3; }
        foreach (int w in Glide(() => hangar.Shelf.CardOf(part) ?? throw new InvalidOperationException($"No card for {part}"))) yield return w;
        foreach (int w in Click()) yield return w;
        if (Bench.Held is null) throw new InvalidOperationException($"{part} was not picked up");
        foreach (int w in Glide(() => new(services.Ui.Size.X * .42f, services.Ui.Size.Y * .45f), 12)) yield return w;
        // The hoist makes room.
        yield return 24;
    }

    internal Vector2 See(Vec3d hall) => Bench.Lens.TryProject(hall, out var at) ? at : throw new InvalidOperationException("Not in view");
    internal PlacedPart Part(string node, int copy = 0) => Bench.Placed.Where(p => p.Node == node).ElementAt(copy);
    internal IEnumerable<int> ToJoint(string node, DesignSocket socket = DesignSocket.Bottom) =>
        Glide(() => See(Bench.Ports.First(p => p.Node == node && p.Socket == socket).Position));
    /// <summary>Points at the side of a part that faces the viewer.</summary>
    internal IEnumerable<int> ToSide(string node, double height, double across = 0) => Glide(() =>
    {
        var part = Part(node); Vec3d towards = (-Bench.Lens.Forward with { Y = 0 }).Normalized();
        return See(part.Position + Vec3d.UnitY * height + (towards + Bench.Lens.Right * across).Normalized() * PartDimensions.Radius(part.Part));
    });

    /// <summary>Takes a part and clicks it onto a joint.</summary>
    internal IEnumerable<int> Stack(string part, string? onto = null, DesignSocket socket = DesignSocket.Bottom)
    {
        int before = Bench.Placed.Count; foreach (int w in Take(part)) yield return w;
        if (onto is not null) foreach (int w in ToJoint(onto, socket)) yield return w;
        yield return 4; string? why = Bench.Snap.Refusal; foreach (int w in Click()) yield return w;
        yield return 24; if (Bench.Placed.Count <= before) throw new InvalidOperationException($"{part} was not placed: {why ?? "nothing near"}");
    }
}

internal static partial class CaptureScenes
{
    private static CaptureScene InHangar(string name, int frames, Func<GameServices, HangarScreen> create, Func<HangarRehearsal,
        IEnumerable<int>[]>? script = null)
    {
        IEnumerator<int>? steps = null; HangarRehearsal? hand = null; int wait = 0;
        return new("hangar-" + name, s =>
        {
            s.Ui.ScriptedPointer = new(s.Ui.Size.X * .5f, s.Ui.Size.Y * .86f); var hangar = create(s); hand = new(s, hangar);
            steps = (script?.Invoke(hand) ?? []).SelectMany(x => x).GetEnumerator(); return hangar;
        },
        (screen, frame) =>
        {
            hand!.Current = screen;
            if (wait > 0) { wait--; return; }
            if (steps is not null)
            {
                if (steps.MoveNext()) wait = steps.Current - 1;
                else { Console.WriteLine($"hangar-{name}: script done at frame {frame} of {frames}"); steps = null; }
            }
        }, frames);
    }

    /// <summary>A small rocket whose sides are still free.</summary>
    private static CraftDesign Bare(GameServices services, string id, string name) => Stock(services, id) is var design
        ? design with { Name = name, Parts = design.Parts.Where(p => !p.Part.StartsWith("fin-", StringComparison.Ordinal)).ToArray() } : design;
    private static CraftDesign Stock(GameServices s, string id) => s.Content.Get<CraftDesign>("crafts", id);
    private static HangarScreen OpenHangar(GameServices s, string? craft = null) => new(s, new HangarRequest(), craft is null ? null : new(Stock(s, craft)));

    /// <summary>The first rocket anybody builds, from nothing.</summary>
    private static IEnumerable<int>[] FirstRocket(HangarRehearsal r) =>
    [
        r.Stack("command-S"), r.Stack("chute-S", "command-S", DesignSocket.Top), r.Stack("decoupler-S", "command-S"),
            r.Stack("tank-S-long", "decoupler-S"), r.Stack("starter-S", "tank-S-long"),
    ];

    private static string Core(HangarRehearsal r) => r.Hangar.Bench.Placed
        .Where(p => p.Part.Kind == PartKind.Tank && p.Part.Bottom >= PartSize.S).MinBy(p => p.Position.Y).Node;

    private static string Fin(HangarRehearsal r) => r.Hangar.Bench.Placed.First(p => p.Part.Kind == PartKind.Fins).Node;

    /// <summary>Everything a first attempt gets wrong.</summary>
    private static readonly CraftDesign Troubled = new("troubled", "Optimist",
    [
        new("pod", "command-M"), new("tank", "tank-M-long", "pod"), new("engine", "vacuum-M", "tank"), new("pack", "tank-M", "pod", DesignSocket.Top),
        new("spare", "decoupler-M", "pack", DesignSocket.Top),
    ], [["engine"], [], ["spare"]]);

    /// <summary>A ship that carries its lander on the nose, port to port.</summary>
    private static readonly CraftDesign Pickaback = new("pickaback", "Pickaback", [
        new("pod", "command-S"), new("door", "dock-S", "pod", DesignSocket.Top), new("hatch", "dock-S", "door", DesignSocket.Top), new("cabin", "command-S", "hatch", DesignSocket.Top),
        new("larder", "tank-S-short", "cabin", DesignSocket.Top), new("tank", "tank-S", "pod"), new("engine", "vacuum-S", "tank"), new("split", "decoupler-S", "engine"), new("booster", "tank-S-long", "split"),
        new("motor", "starter-S", "booster"), new("fins", "fin-S", "booster", DesignSocket.Side, 0, .3, 4)]);

    private static HangarScreen WithOwnCraft(GameServices s)
    {
        string folder = Path.Combine(Path.GetTempPath(), "space-program-capture", "load-scene"); if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var library = new CraftLibrary(folder, s.Content);
        library.Save(Stock(s, "postcard") with { Name = "Postcard, but taller", Description = "Same trip, more window." });
        library.Save(Stock(s, "charabanc") with { Name = "Sunday Charabanc", Description = "For when the whole department wants to come." });
        library.Save(Troubled);
        File.WriteAllText(Path.Combine(folder, "half-a-rocket.json"), "{ \"name\": "); return new(s, new(), new(Stock(s, "lunar-ferry")), library);
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> HangarScenes()
    {
        yield return InHangar("empty", 30, s => OpenHangar(s));
        yield return InHangar("stock", 40, s => OpenHangar(s, "lunar-ferry"));
        yield return InHangar("small", 40, s => OpenHangar(s, "firefly"));
        yield return InHangar("build", 680, s => OpenHangar(s), r =>
        [
            .. FirstRocket(r), r.Do(() => r.Hangar.Bench.PickUp("starter-S")), r.Do(() => r.Hangar.Bench.Discard()), r.Take("vacuum-S"),
                r.ToJoint("tank-S-long"), r.Wait(30),
        ]);
        yield return InHangar("refused", 560, s => OpenHangar(s), r => [.. FirstRocket(r), r.Take("tank-S"), r.ToJoint("starter-S"), r.Wait(30)]);
        yield return InHangar("radial", 330, s => new(s, new(), new(Bare(s, "postcard", "Postcard, but more"))), r =>
        [
            r.Do(() => r.Hangar.Bench.SetSymmetry(4)), r.Take("radial-S"), r.ToSide(Core(r), 1.5, -.5), r.Wait(4), r.Click(), r.Wait(30),
            r.Take("solid-S"), r.ToJoint("radial-S", DesignSocket.Side), r.Wait(30),
        ]);
        yield return InHangar("fins", 200, s => new(s, new(), new(Bare(s, "first-light", "Daymark, unfinished"))), r =>
            [r.Do(() => r.Hangar.Bench.SetSymmetry(4)), r.Take("fin-M"), r.ToSide(Core(r), 1.3, .4), r.Wait(30)]);
        yield return InHangar("details", 90, s => OpenHangar(s, "firefly"), r =>
            [r.Do(() => r.Hangar.Shelf.Query = new(PartCategory.Engines)), r.Wait(3), r.To(() => r.Hangar.Shelf.CardOf("starter-M")!.Value),
            r.Wait(30)]);
        yield return InHangar("search", 60, s => OpenHangar(s, "firefly"), r => [r.Do(() => r.Hangar.Shelf.Query = new(Search: "lander leg"))]);
        yield return InHangar("balance", 60, s => OpenHangar(s, "charabanc"), r =>
            [r.Do(() => r.Hangar.ShowMass = r.Hangar.ShowPressure = r.Hangar.ShowThrust = true)]);
        yield return InHangar("staging", 160, s => OpenHangar(s, "charabanc"), r => [r.Wait(4), r.DragStage(0, 2), r.Wait(40)]);
        yield return InHangar("ports", 90, s => new(s, new(), new(Pickaback)));
        yield return InHangar("problems", 90, s => new(s, new(), new(Troubled)), r =>
            [r.Wait(4), r.To(() => new(r.Screen.X - 160, r.Screen.Y - 130)), r.Wait(30)]);
        yield return InHangar("preflight", 60, s => new(s, new(), new(Troubled with { Parts = Troubled.Parts.Take(3).ToArray(), Stages = null })),
            r => [r.Wait(4), r.Do(() => r.Hangar.Launch())]);
        yield return InHangar("load", 60, s => WithOwnCraft(s), r => [r.Wait(4), r.Do(() => r.Hangar.Open())]);
        yield return InHangar("stock-list", 60, s => OpenHangar(s, "firefly"), r => [r.Wait(4), r.Do(() => r.Hangar.Open())]);
        yield return InHangar("menu", 60, s => OpenHangar(s, "dray-horse"), r =>
            [r.Wait(4), r.To(() => r.See(r.Part(Fin(r)).Middle)), r.Wait(30), r.Do(() => r.Hangar.OpenMenu(Fin(r))), r.Wait(20)]);
        yield return InHangar("pause", 60, s => OpenHangar(s, "charabanc"), r =>
            [r.Wait(4), r.Do(() => r.Hangar.Launch(), 6), r.Do(() => (r.Current as Screens.Start.StartScreen)?.Go(StartWay.Pad), 6), r.Do(() => r.Current.KeyDown(Key.Escape))]);
        // There and back: what comes home is what left.
        yield return InHangar("return", 120, s => OpenHangar(s, "charabanc"), r =>
        [
            r.Wait(4), r.Do(() => r.Hangar.Bench.Remove(Fin(r)), 40), r.Do(() => r.Hangar.Launch()), r.Do(() => (r.Current as HangarScreen)?.Overlays.Clear()),
            r.Do(() => r.Hangar.RollOut(), 6), r.Do(() => ((Screens.Start.StartScreen)r.Current).Go(StartWay.Pad), 6), r.Do(() => ((FlightScreen)r.Current).ReturnToHangar!(), 6),
            r.Do(() => Console.WriteLine($"returned with {((HangarScreen)r.Current).Bench.Placed.Count} parts, changed: {((HangarScreen)r.Current).Changed}")),
        ]);
        yield return InHangar("esc", 60, s => OpenHangar(s, "charabanc"), r => [r.Wait(4), r.Do(() => r.Current.KeyDown(Key.Escape))]);
        yield return InHangar("help", 60, s => OpenHangar(s, "charabanc"), r => [r.Wait(4), r.Do(() => r.Hangar.Overlays.Push(new HangarHelpOverlay()))]);
        yield return InHangar("hover", 60, s => OpenHangar(s, "postcard"), r => [r.Wait(4), r.To(() => r.See(r.Part(Core(r)).Middle)), r.Wait(30)]);
        yield return InHangar("campaign", 90, s => new(s, new()
        {
            Title = "Daymark", Design = Stock(s, "first-light"), Funds = 12500,
            Availability = p => p.Bottom >= PartSize.M || p.Top >= PartSize.M ? (false, "The larger tooling arrives once somebody has been to orbit.")
                : (true, null),
        }), r => [r.Do(() => r.Hangar.Shelf.Query = new(PartCategory.Engines)), r.Wait(3), r.To(() => r.Hangar.Shelf.CardOf("starter-M")!.Value), r.Wait(30)]);
    }
}
