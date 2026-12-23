using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>Panels step back where something more important lies under them. Whoever draws that, the map with its burns, says where it is with
/// <see cref="Keep"/>; every panel of the <see cref="Kit"/> drawn after that asks <see cref="Strength"/> how clearly it may show itself.</summary>
/// <remarks>A panel stays where it is and turns to a breath of glass, so that nothing jumps while somebody aims. It comes back once the place has
/// been free for a moment, never while something is being dragged, and at once for whoever rests the pointer on it or walks into it with a pad.</remarks>
internal static class GiveWay
{
    /// <summary>What is left of a panel that has stepped back.</summary>
    internal const float Ghost = .1f;
    private const float Near = 4, Clear = 26, Aim = 28, Ahead = 48; private const double Settled = .35, Asked = .3;
    private sealed class Pane { internal bool Aside, Wanted; internal double Free, Rest; internal float Strength = 1; internal long Seen; }

    private static readonly Dictionary<string, Pane> Panes = []; private static readonly List<(Vector2 At, float Radius)> Spots = []; private static long _frame;

    /// <summary>Something is being dragged. Nothing that has stepped back returns before it is let go of.</summary>
    internal static bool Held { get; set; }
    internal static void FrameStarted() { Spots.Clear(); Held = false; _frame++; }
    /// <summary>Asks for a round place to be left free in this frame.</summary>
    internal static void Keep(Vector2 at, float radius) => Spots.Add((at, radius));

    /// <summary>Whether a rectangle comes within <paramref name="margin"/> of anything that wants to be free.</summary>
    internal static bool Meets(Vector2 min, Vector2 max, float margin = 0)
    {
        foreach (var (at, radius) in Spots) { float reach = radius + margin; if (Vector2.DistanceSquared(at, Vector2.Clamp(at, min, max)) < reach * reach) return true; }
        return false;
    }
    /// <summary>Whether the pointer is so close to one of them that it must be meant for it.</summary>
    internal static bool Aiming(Vector2 pointer) { foreach (var (at, radius) in Spots) if (Vector2.Distance(at, pointer) < radius + Aim) return true; return false; }

    /// <summary>How clearly a panel shows itself, from <see cref="Ghost"/> to 1. Ask once a frame.</summary>
    internal static float Strength(string id, Vector2 min, Vector2 size)
    {
        if (!Panes.TryGetValue(id, out var pane)) { if (Spots.Count == 0) return 1; Panes[id] = pane = new(); }
        var io = ImGui.GetIO(); double dt = io.DeltaTime; var max = min + size; bool fresh = pane.Seen < _frame - 1; pane.Seen = _frame;
        if (fresh) { pane.Aside = Held; pane.Wanted = false; pane.Rest = pane.Free = 0; }
        if (Meets(min, max, pane.Aside ? Clear : Held ? Ahead : Near)) { pane.Aside = true; pane.Free = 0; }
        else if (pane.Aside && !Held && (pane.Free += dt) >= Settled) pane.Aside = false;
        if (!pane.Aside) pane.Wanted = false;
        else
        {
            bool inside = Kit.Inside(io.MousePos, min, max), walked = Focus.Where is { } on && Kit.Inside(on.Min + on.Size / 2, min, max);
            pane.Rest = inside && !Held && !Aiming(io.MousePos) ? pane.Rest + dt : 0;
            pane.Wanted = walked || pane.Rest >= Asked || pane.Wanted && !Held && (pane.Rest > 0 || ImGui.IsAnyItemActive());
        }
        float target = pane.Aside && !pane.Wanted ? Ghost : 1; if (Held && target > pane.Strength && !fresh) return pane.Strength; pane.Strength = fresh ? target : pane.Strength + (target - pane.Strength) * (1 - MathF.Exp(-(float)dt * (Held ? 60 : 16)));
        if (Math.Abs(target - pane.Strength) < .01f) pane.Strength = target; return pane.Strength;
    }
    /// <summary>The strength a panel had when it was drawn last.</summary>
    internal static float Last(string id) => Panes.TryGetValue(id, out var pane) ? pane.Strength : 1;
}
