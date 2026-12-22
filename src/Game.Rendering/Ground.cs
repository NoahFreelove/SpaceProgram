using System;
using System.Collections.Generic;
using Engine.Core;

namespace Game.Rendering;

/// <summary>The ground at one point. Shares run from 0 to 1.</summary>
/// <param name="Height">Solid ground in metres above the datum radius, sea floor included.</param>
public readonly record struct GroundSample(double Height)
{
    /// <summary>How much grows here on a world with a climate: 0 desert, .5 grassland, 1 rainforest.</summary>
    public float Moisture { get; init; } = .5f;
    /// <summary>Degrees Celsius. Below about -4 the ground is under permanent snow or ice.</summary>
    public float Temperature { get; init; } = 20;
    /// <summary>Share of the ground under trees.</summary>
    public float Wood { get; init; }
    /// <summary>How freely plants and stones may lie here; 0 on built-up ground.</summary>
    public float Wild { get; init; } = 1;
    /// <summary>Loose sand: dune fields and canyon floors.</summary>
    public float Sand { get; init; }
    /// <summary>Lava plain or mare.</summary>
    public float Plain { get; init; }
    public float Cracks { get; init; }
    public float Volcano { get; init; }
}

/// <summary>The ground of one body as the renderer samples it. An instance never changes: when the
/// ground does, submit a new one.</summary>
/// <remarks>Called from several threads at once, and long after the frame that submitted it, so an
/// implementation must not read simulation state that can still move.</remarks>
public interface IGround
{
    /// <summary>Hard bound on |<see cref="GroundSample.Height"/>|.</summary>
    double Amplitude { get; }
    /// <param name="direction">Unit body-fixed direction.</param>
    /// <param name="smallestMeters">Features smaller than this may be left out; 0 for the exact ground.</param>
    GroundSample Sample(in Vec3d direction, double smallestMeters);
    /// <summary>Where this ground differs from an earlier one: circles in metres along the surface. Null when it may differ anywhere.</summary>
    IReadOnlyList<(Vec3d Direction, double RadiusMeters)>? ChangesSince(IGround earlier) => null;
}

/// <summary>Adapts a plain height function.</summary>
internal sealed class FunctionGround(Func<Vec3d, double> height, double amplitude, long generation) : IGround
{
    public double Amplitude => amplitude;
    public GroundSample Sample(in Vec3d direction, double smallestMeters) => new(height(direction));
    public IReadOnlyList<(Vec3d, double)>? ChangesSince(IGround earlier) => earlier is FunctionGround f && f.Generation == generation && f.Amplitude == amplitude ? [] : null;
    private long Generation => generation;
}
