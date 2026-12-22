namespace Game.Rendering;

/// <summary>The most universe events may spend at one quality.</summary>
/// <remarks>These are ceilings, not targets. The shaders are compiled with them, so none of their loops can outrun its number
/// whatever it is handed. A desktop is drawn by the same GPU as the game: a pass that runs long there freezes more than the game.</remarks>
/// <param name="Detail">0 to 2: how many layers of noise and air the shaders bother with.</param>
/// <param name="LensScale">Screen pixels along the side of one pixel of the pass; likewise for the ring and the clouds of an impact.</param>
/// <param name="LensSteps">Steps along a path of light through the gas around a hole.</param>
/// <param name="LensedBodies">Worlds that are still seen behind it.</param>
/// <param name="LensSky">Side of the map of stars it bends.</param>
/// <param name="MapFrames">Frames between two drawings of a ring's map while its pieces move.</param>
/// <param name="MapClouds">Pieces that go into one.</param>
/// <param name="BurstShade">Samples towards the sun from each step through a cloud.</param>
/// <param name="RockCuts">Flat faces broken off a rock.</param>
/// <param name="RockPixels">Radius below which a rock is not worth drawing.</param>
/// <param name="FineSplits">Subdivisions of an icosahedron for rocks close enough to look at.</param>
/// <param name="Portrait">Largest side of the picture of a world that is only seen by way of a hole.</param>
internal readonly record struct EventBudget(int Detail, int LensScale, int LensSteps, int LensedBodies, int LensSky, int RingScale, int RingSteps,
    int MapAngles, int MapRadii, int MapFrames, int MapClouds, int BurstScale, int BurstSteps, int BurstShade, int RockCuts, int Rocks, double RockPixels,
    int FineRocks, int FineSplits, int Ejecta, int Portrait)
{
    internal static EventBudget For(RenderQuality quality) => quality switch
    {
        RenderQuality.Low => new(0, 2, 20, 6, 512, 2, 5, 256, 64, 8, 256, 2, 14, 1, 7, 1024, .35, 12, 3, 500, 128),
        RenderQuality.Medium => new(1, 1, 36, 8, 1024, 2, 12, 512, 128, 4, 512, 2, 28, 2, 10, 2048, .12, 24, 4, 2000, 256),
        _ => new(2, 1, 56, 10, 2048, 1, 24, 1024, 256, 2, 1024, 2, 44, 3, 13, 4096, .04, 64, 5, 5000, 384),
    };

    private int AirSteps => Detail + 2 + Detail / 2;
    private int CrackSizes => Detail == 0 ? 2 : 3;
    private int CrackCells => Detail == 0 ? 8 : 27;

    /// <summary>Most texture reads one pixel of a pass can make, a hash counting as one. Found by counting them in its shader.</summary>
    internal int LensReads => 8 + 3 * LensedBodies + 4 * LensSteps + 4 * AirSteps;
    internal int RingReads => 1 + RingSteps * (Detail == 0 ? 4 : Detail == 1 ? 6 : 7);
    internal int BurstReads => 8 + 4 * BurstSteps * (1 + BurstShade) + 4 * (3 * AirSteps + 1);
    internal int ScarReads => 8 + 4 * AirSteps;
    internal int FractureReads => 9 + CrackSizes * CrackCells;
    internal const int EnlargeReads = 11, FlashReads = 16;

    /// <summary>The limits as the shaders see them.</summary>
    internal string[] Defines =>
    [
        $"DETAIL {Detail}", $"LENS_SCALE {LensScale}", $"LENS_STEPS {LensSteps}", $"LENSED_BODIES {LensedBodies}",
        $"RING_STEPS {RingSteps}", $"BURST_SCALE {BurstScale}", $"BURST_STEPS {BurstSteps}", $"BURST_SHADE {BurstShade}", $"ROCK_CUTS {RockCuts}",
        $"FLASH_STEPS {8 + 4 * Detail}", $"AIR_STEPS {AirSteps}", $"CRACK_SIZES {CrackSizes}", $"CRACK_CELLS {CrackCells}",
    ];
}
