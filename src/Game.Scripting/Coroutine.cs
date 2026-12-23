using System;

namespace Game.Scripting;

internal enum CoroutineStatus : byte
{
    /// <summary>Not started, or stopped in <c>yield</c>.</summary>
    Suspended,
    Running,
    /// <summary>It has started another one and waits for that.</summary>
    Normal,
    Dead
}

/// <summary>What happens with the values a call comes back with.</summary>
internal enum After : byte
{
    /// <summary>They go into registers of the caller.</summary>
    Values,
    /// <summary>The first one decides whether the caller jumps: a comparison.</summary>
    Test,
    /// <summary>The first one goes into a register and the instruction, a <see cref="Op.Concat"/>, goes on from there.</summary>
    Concat,
    /// <summary>They go to the marker below, or, if there is nothing below, to whoever resumed this coroutine.</summary>
    Below
}

/// <summary>A frame without a function is a marker. It says what a C# function that called back into the script is waiting for.</summary>
internal enum Marker : byte
{
    None,
    /// <summary><c>pcall</c>: results come after 'true', and an error stops here.</summary>
    Protected,
    /// <summary><c>xpcall</c>: the same, but an error goes to a handler first. The handler is in the stack at <see cref="Frame.Base"/>.</summary>
    Handled,
    /// <summary>The handler of an <c>xpcall</c>: its results come after 'false'.</summary>
    Handler,
    /// <summary><c>coroutine.resume</c>: results come after 'true', an error that ends the coroutine after 'false'.</summary>
    Resume,
    /// <summary>A coroutine from <c>coroutine.wrap</c>: results come as they are, an error goes on.</summary>
    Wrapped,
    /// <summary><c>coroutine.yield</c> or a function of the game that takes time: the values come from outside.</summary>
    Waiting
}

/// <summary>A function that is running, as data. Calling one in a script adds one of these and never a call in C#.</summary>
internal struct Frame
{
    internal const int Size = 56;
    internal Closure? Function;
    /// <summary>Its first register, as a place in the stack.</summary>
    internal int Base;
    /// <summary>The next instruction.</summary>
    internal int Next;
    /// <summary>Where the function itself was in the stack.</summary>
    internal int Slot;
    /// <summary>End of a row of values of which the instructions do not know how many there are, or 0. For a marker: end of what it needs.</summary>
    internal int Top;
    /// <summary>How many arguments there were beyond the parameters. They stand just below the registers.</summary>
    internal int Extra;
    /// <summary>For a <see cref="Op.Concat"/> that is going on after a metamethod: the last value not joined yet. Otherwise 0.</summary>
    internal int Joined;
    // What to do with the results: where to put them, how many (-1 is all), and for a comparison where to jump.
    internal int Return, Wanted, Target;
    internal After After;
    internal Marker Marker;
}

/// <summary>A row of calls with its registers. Everything about it is on the heap and counted.</summary>
internal sealed class Coroutine : HeapObject
{
    private const int FirstStack = 24, FirstFrames = 3;
    internal const int ObjectBytes = 100;
    internal readonly int Id;
    internal ScriptValue[] Stack = []; internal Frame[] Frames = []; internal int Depth;
    internal CoroutineStatus Status;
    /// <summary>Who gets its results. Only while it is running or waiting for one it has resumed.</summary>
    internal Coroutine? Resumer;
    /// <summary>Before the start: the function and its arguments are the first values of the stack.</summary>
    internal int Pending;
    /// <summary>While a C# function runs: the end of its arguments.</summary>
    internal int NativeTop;

    internal Coroutine(int id) => Id = id;

    internal long Bytes => ObjectBytes + (Stack.Length == 0 ? 0 : Table.ArrayBytes + 16L * Stack.Length) + (Frames.Length == 0 ? 0 : Table.ArrayBytes + (long)Frame.Size * Frames.Length);

    internal void Room(int size, Meter meter, int most)
    {
        if (size <= Stack.Length) return;
        if (size > most) throw new ScriptError($"too many values on the stack (more than {Numbers.Grouped(most)}). Look for a function that calls itself without end, or a table.unpack of a very long table");
        int length = Math.Min(most, Math.Max(size, Math.Max(FirstStack, Stack.Length * 2)));
        meter.Allocate(Table.ArrayBytes + 16L * length); Array.Resize(ref Stack, length);
    }

    internal ref Frame Push(Meter meter, int most)
    {
        if (Depth == Frames.Length)
        {
            if (Depth >= most) throw new ScriptError($"too many functions inside each other (more than {Numbers.Grouped(most)}). Look for a function that calls itself without end");
            int length = Math.Min(most, Math.Max(FirstFrames, Depth * 2)); meter.Allocate(Table.ArrayBytes + (long)Frame.Size * length); Array.Resize(ref Frames, length);
        }
        ref Frame f = ref Frames[Depth++]; f = default; return ref f;
    }

    /// <summary>Everything above this is left over from calls that are done.</summary>
    internal int End
    {
        get
        {
            int end = Math.Max(Pending, NativeTop);
            for (int i = 0; i < Depth; i++) end = Math.Max(end, Math.Max(Frames[i].Top, Frames[i].Function is { } f ? Frames[i].Base + f.Code.Registers : 0));
            return Math.Min(end, Stack.Length);
        }
    }

    internal void Die() { Status = CoroutineStatus.Dead; Stack = []; Frames = []; Depth = Pending = NativeTop = 0; Resumer = null; }
}
