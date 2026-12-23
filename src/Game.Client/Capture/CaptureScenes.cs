using System;
using System.Collections.Generic;
using System.Linq;
using Game.Client.Screens;

namespace Game.Client.Capture;

/// <summary>A scripted, repeatable picture. <paramref name="Create"/> builds the screen and may
/// fast-forward its simulation; <paramref name="Step"/> runs before each frame.</summary>
internal sealed record CaptureScene(string Name, Func<GameServices, IScreen> Create, Action<IScreen, int>? Step = null, int Frames = 40);
internal sealed record CaptureRequest(CaptureScene Scene, string Output, bool Native = false)
{
    /// <summary>Shown to somebody who holds a pad instead of a mouse.</summary>
    internal bool Pad { get; init; }
}

/// <summary>Every scene, gathered from the partial files so features can add theirs independently.
/// To add a group: create CaptureScenes.&lt;Area&gt;.cs with a method marked [CaptureGroup].</summary>
internal static partial class CaptureScenes
{
    [AttributeUsage(AttributeTargets.Method)] private sealed class CaptureGroupAttribute : Attribute;

    internal static readonly IReadOnlyDictionary<string, CaptureScene> All = typeof(CaptureScenes)
        .GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
        .Where(m => m.IsDefined(typeof(CaptureGroupAttribute), false)).OrderBy(m => m.Name, StringComparer.Ordinal)
        .SelectMany(m => (IEnumerable<CaptureScene>)m.Invoke(null, null)!).ToDictionary(s => s.Name, StringComparer.Ordinal);
}
