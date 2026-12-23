using System;

namespace Game.Scripting;

/// <summary>Counts what a script does and what it keeps. Both counts depend on the script alone, never on the clock, on the
/// computer or on when .NET cleans up, so a script is stopped at the same place everywhere.</summary>
/// <remarks>
/// Work: every instruction costs 1, and whatever takes longer than an instruction is charged by its size. A single operation may
/// overdraw the budget, because it is bounded by the size of the script's memory; the debt is paid first the next time.
/// <para>Memory: the bytes of every new object are added here before the object is made. Nothing is subtracted when something
/// becomes garbage. When the sum reaches <see cref="_next"/>, the machine goes through everything the script can still reach and
/// the sum becomes that. So the sum is never less than what the script really holds, and at most twice the limit exists at once.</para>
/// </remarks>
internal sealed class Meter(long memoryLimit, Func<long>? count = null)
{
    internal long Left;
    internal long Allocated;
    internal int LongestText = 1 << 20;
    private long _next = FirstCount(memoryLimit);
    internal long MemoryLimit => memoryLimit;
    internal long NextCount { get => _next; set => _next = value; }

    // A count costs about as much as making what it finds, so there has to be that much new between two of them.
    private static long FirstCount(long limit) => limit / 4;

    internal void Charge(long work) => Left -= work;

    internal void Allocate(long bytes)
    {
        Left -= bytes >> 5; Allocated += bytes;
        if (Allocated > _next) Full(bytes);
    }

    private void Full(long asked)
    {
        if (count is not null) Allocated = count() + asked; // what is being made cannot be found yet
        if (Allocated > memoryLimit) throw ScriptError.OutOfMemory(memoryLimit);
        _next = count is null ? memoryLimit : Math.Max(FirstCount(memoryLimit), Allocated * 2);
    }

    internal void AllocateText(long length)
    {
        if (length > LongestText) throw new ScriptError($"this text would be {length:N0} bytes long; the most is {LongestText:N0}");
        Allocate(ScriptString.Overhead + length); Charge(length >> 4);
    }
}
