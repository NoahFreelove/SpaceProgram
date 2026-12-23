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
    /// <summary>While a script runs or is compiled. When the game makes something for it in between, that is counted and never refused: the game
    /// cannot be expected to catch it. The script finds out at its next step.</summary>
    internal bool IsStrict = true;
    internal int LongestText = 1 << 20;
    /// <summary>Bytes of a program that is being compiled, which nobody can find yet.</summary>
    internal long Unfinished;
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

    /// <summary>Before a script runs: what the game made for it in between may have been too much.</summary>
    internal void Check() { if (Allocated > _next) Full(0); }

    private void Full(long asked)
    {
        // Going through everything takes time that nobody pays for while the script does not run, and it would come to nothing: the game is not refused anything.
        // So it is left for the next step of the script, and one byte too many is as good as a million to remember that.
        if (!IsStrict) { Allocated = _next + 1; return; }
        // What is being made cannot be found yet. If it is refused, it is never made.
        Allocated = count is not null ? count() + Unfinished : Allocated - asked;
        // Other counts are paid for by what was made since the last one. This one may come again at the very next step.
        if (Allocated + asked > memoryLimit) { Left -= Allocated >> 6; throw ScriptError.OutOfMemory(memoryLimit); }
        Allocated += asked;
        _next = count is null ? memoryLimit : Math.Max(FirstCount(memoryLimit), Allocated * 2);
    }

    internal void AllocateText(long length)
    {
        if (length > LongestText && !IsStrict) throw new ArgumentException($"A script cannot take a text of {Numbers.Grouped(length)} bytes.");
        if (length > LongestText) throw new ScriptError($"this text would be {Numbers.Grouped(length)} bytes long; the most is {Numbers.Grouped(LongestText)}");
        Allocate(ScriptString.Overhead + length); Charge(length >> 4);
    }
}
