using System;
using System.Collections.Generic;

namespace Game.Scripting;

public sealed partial class ScriptMachine
{
    private const int ErrorCost = 500, MostCallHandlers = 20;

    /// <summary>Starts a coroutine whose function and arguments lie at the bottom of its stack.</summary>
    private void Begin(Coroutine co) { int count = co.Pending - 1; co.Status = CoroutineStatus.Running; co.NativeTop = co.Pending; co.Pending = 0; Invoke(co, 0, count, 0, -1, After.Below, 0); }

    /// <summary>Makes a frame for a function written in Lua. Its arguments follow <paramref name="slot"/> in the stack.</summary>
    private void Enter(Coroutine co, Closure function, int slot, int count, int to, int wanted, After after, int target)
    {
        var code = function.Code; int registers = code.Registers, given = Math.Min(count, code.Parameters), first = slot + 1, extra = 0; co.NativeTop = first + count;
        if (count > 16) Meter.Charge(count >> 3);
        if (registers > 32) Meter.Charge(registers >> 4); // to clear them
        if (code.VarArg)
        {
            // The parameters go above the other arguments, which then lie just below the registers.
            first += count; extra = count - given; co.Room(first + registers + Spare, Meter, Limits.StackValues); var stack = co.Stack;
            stack.AsSpan(slot + 1, given).CopyTo(stack.AsSpan(first));
        }
        else co.Room(first + registers + Spare, Meter, Limits.StackValues);
        // What earlier calls left here must not be found when the memory is counted.
        co.Stack.AsSpan(first + given, registers - given).Clear();
        ref Frame f = ref co.Push(Meter, Limits.Calls);
        f.Function = function; f.Base = first; f.Slot = slot; f.Extra = extra; f.Return = to; f.Wanted = wanted; f.After = after; f.Target = target; co.NativeTop = 0;
    }

    private static ref Frame Mark(Coroutine co, Marker marker, int end, int to, int wanted, After after, int target, Meter meter, int most)
    {
        ref Frame f = ref co.Push(meter, most); f.Marker = marker; f.Top = end; f.Return = to; f.Wanted = wanted; f.After = after; f.Target = target; return ref f;
    }

    /// <summary>The function in C# that runs was reached by '__call', so its arguments are not the ones that the script wrote down.</summary>
    private bool _throughHandler;

    /// <summary>Calls whatever is in the stack at <paramref name="slot"/>. Functions in C# are done when this returns; one in Lua has a frame.</summary>
    /// <param name="to">Where the results go, and the rest: see <see cref="Frame"/>.</param>
    private void Invoke(Coroutine co, int slot, int count, int to, int wanted, After after, int target)
    {
        // A loop, because pcall(pcall, pcall, ...) or a row of __call handlers would otherwise go deeper and deeper in C#.
        for (int handlers = 0; ;)
        {
            co.NativeTop = slot + 1 + count; var callee = co.Stack[slot];
            if (callee.Tag is Closure closure) { Enter(co, closure, slot, count, to, wanted, after, target); return; }
            if (callee.Tag is not Native native)
            {
                var handler = Metamethod(callee, Meta.Call); if (handler.IsNil || ++handlers > MostCallHandlers) throw CannotCall(co, slot, callee);
                co.Room(slot + count + 2 + Spare, Meter, Limits.StackValues); Array.Copy(co.Stack, slot, co.Stack, slot + 1, count + 1); co.Stack[slot] = handler; count++; continue;
            }
            _throughHandler = handlers > 0; Meter.Charge(native.Cost); if (count > 16) Meter.Charge(count >> 3);
            switch (native.Special)
            {
                case Special.Pcall:
                    if (count == 0) throw Bad(native, 1, "a function to call", default, false);
                    Mark(co, Marker.Protected, slot + 1 + count, to, wanted, after, target, Meter, Limits.Calls); slot++; count--; to = slot; wanted = -1; after = After.Below; target = 0; continue;
                case Special.Xpcall:
                {
                    if (count < 2) throw Bad(native, 2, "a function that is given the error", default, false);
                    // f, handler, arguments become handler, -, f, arguments.
                    var stack = co.Stack; var handler = stack[slot + 2]; stack[slot + 2] = stack[slot + 1]; stack[slot + 1] = default; stack[slot] = handler;
                    Mark(co, Marker.Handled, slot + 1 + count, to, wanted, after, target, Meter, Limits.Calls).Base = slot; slot += 2; count -= 2; to = slot; wanted = -1; after = After.Below; target = 0; continue;
                }
                case Special.Resume or Special.Wrapped:
                {
                    if (count == 0 || co.Stack[slot + 1].Tag is not Coroutine other) throw Bad(native, 1, "a coroutine", count == 0 ? default : co.Stack[slot + 1], count > 0);
                    if (other.Status != CoroutineStatus.Suspended)
                    {
                        string why = other.Status == CoroutineStatus.Dead ? "this coroutine has already finished" : "this coroutine is already running"; if (native.Special == Special.Wrapped) throw new ScriptError(why);
                        Call.Returned = 0; Call.Return(false); Call.Return(why); Deliver(co, Call.Results.AsSpan(0, 2), to, wanted, after, target); Call.Clear(); return;
                    }
                    Mark(co, native.Special == Special.Resume ? Marker.Resume : Marker.Wrapped, slot + 1 + count, to, wanted, after, target, Meter, Limits.Calls);
                    var values = co.Stack.AsSpan(slot + 2, count - 1); other.Resumer = co; int pending = other.Pending;
                    if (pending > 0) other.Room(pending + values.Length, Meter, Limits.StackValues);
                    co.NativeTop = 0; co.Status = CoroutineStatus.Normal; other.Status = CoroutineStatus.Running; _running!.Current = other;
                    if (pending == 0) { Deliver(other, values, 0, 0, After.Below, 0); return; }
                    // Its first run. What is in its stack is the function; the arguments come after it.
                    values.CopyTo(other.Stack.AsSpan(pending)); other.Pending = 0; co = other; slot = 0; count = pending - 1 + values.Length; to = 0; wanted = -1; after = After.Below; target = 0; continue;
                }
                case Special.Yield:
                {
                    var resumer = co.Resumer ?? throw new ScriptError("coroutine.yield can only be used inside a coroutine; this is not one");
                    Mark(co, Marker.Waiting, slot + 1 + count, to, wanted, after, target, Meter, Limits.Calls); var values = co.Stack.AsSpan(slot + 1, count);
                    co.Status = CoroutineStatus.Suspended; co.Resumer = null; co.NativeTop = 0; resumer.Status = CoroutineStatus.Running; _running!.Current = resumer;
                    Deliver(resumer, values, 0, 0, After.Below, 0); return;
                }
            }
            Call.Stack = co.Stack; Call.FirstArgument = slot + 1; Call.Count = count; Call.Function = native; Call.Returned = 0; Call.Instead = null; Call.IsWaiting = false;
            if (native.IsHost) { CheckArguments(native); _inHost = true; native.Body(Call); _inHost = false; } else native.Body(Call);
            if (Call.Instead is { } instead) { co.Stack[slot] = new(instead); Call.Returned = 0; continue; }
            if (Call.IsWaiting)
            {
                Mark(co, Marker.Waiting, slot + 1 + count, to, wanted, after, target, Meter, Limits.Calls);
                var task = _running!; task.Status = ScriptStatus.Waiting; task.WaitingFor = native.Name; task.WaitNote = Call.WaitNote; task.Keep(co.Stack.AsSpan(slot + 1, count)); co.NativeTop = 0;
            }
            else Deliver(co, Call.Results.AsSpan(0, Call.Returned), to, wanted, after, target);
            Call.Clear(); return;
        }
    }

    /// <summary>Hands on the values a call came back with, through any markers, until a function in Lua has them or the task is done.</summary>
    /// <param name="values">May lie in the stack of <paramref name="co"/>, above the place they go to.</param>
    private void Deliver(Coroutine co, ReadOnlySpan<ScriptValue> values, int to, int wanted, After after, int target)
    {
        while (true)
        {
            if (after == After.Values)
            {
                int kept = wanted < 0 ? values.Length : Math.Min(values.Length, wanted), end = to + Math.Max(kept, wanted);
                if (end + Spare > co.Stack.Length) co.Room(end + Spare, Meter, Limits.StackValues);
                values[..kept].CopyTo(co.Stack.AsSpan(to)); if (wanted > kept) co.Stack.AsSpan(to + kept, wanted - kept).Clear();
                if (wanted < 0) co.Frames[co.Depth - 1].Top = end;
                if (kept > 16) Meter.Charge(kept >> 3);
                break;
            }
            var first = values.Length > 0 ? values[0] : default;
            if (after == After.Test) { if (first.IsTrue == target >= 0) co.Frames[co.Depth - 1].Next = target >= 0 ? target : ~target; break; }
            if (after == After.Concat)
            {
                // The instruction runs once more and finds where it was.
                co.Stack[to] = first; ref Frame f = ref co.Frames[co.Depth - 1]; f.Joined = to; f.Next--; break;
            }
            if (co.Depth == 0)
            {
                var resumer = co.Resumer;
                if (resumer is null) { var task = _running!; task.Keep(values); task.Status = ScriptStatus.Finished; task.Current = null; co.Status = CoroutineStatus.Dead; break; }
                values = Carry(values, null); co.Die(); co = resumer; co.Status = CoroutineStatus.Running; _running!.Current = co;
            }
            ref Frame m = ref co.Frames[co.Depth - 1]; if (m.Marker == Marker.None) throw ScriptError.Damaged();
            if (m.Marker == Marker.Handler) values = Carry(values.Length > 0 ? values[..1] : new ScriptValue[1], false);
            else if (m.Marker is not (Marker.Wrapped or Marker.Waiting)) values = Carry(values, true);
            co.NativeTop = Math.Max(co.NativeTop, m.Top); co.Depth--; to = m.Return; wanted = m.Wanted; after = m.After; target = m.Target;
        }
        ClearCarried(); co.NativeTop = 0;
    }
    private void ClearCarried() { _carriedCount = 0; if (_carried.Length > ScriptCall.FirstResults) _carried = new ScriptValue[ScriptCall.FirstResults]; }

    /// <summary>Copies values to where no stack is reused, with true or false before them if asked.</summary>
    private ReadOnlySpan<ScriptValue> Carry(ReadOnlySpan<ScriptValue> values, bool? before)
    {
        int shift = before is null ? 0 : 1, count = values.Length + shift; Meter.Charge(count >> 3);
        if (count > _carried.Length) { Meter.Allocate(16L * count * 2); var larger = new ScriptValue[count * 2]; values.CopyTo(larger.AsSpan(shift)); _carried = larger; }
        else values.CopyTo(_carried.AsSpan(shift));
        if (before is { } truth) _carried[0] = truth;
        _carriedCount = count; return _carried.AsSpan(0, count);
    }

    internal void Answer(ScriptTask task, ReadOnlySpan<ScriptValue> values)
    {
        _running = task; Meter.IsStrict = true;
        try { Deliver(task.Current!, values, 0, 0, After.Below, 0); }
        catch (ScriptError e) { Fail(task, e); }
        catch (Exception e) { Fail(task, ScriptError.Internal(e)); }
        finally { _running = null; Meter.IsStrict = false; }
    }

    // ---- errors

    /// <summary>Takes an error to whoever catches it. False if nobody does; the task has failed then.</summary>
    private bool Unwind(ScriptTask task, ScriptError error)
    {
        Meter.Charge(ErrorCost); ClearCarried(); Call.Clear(); var co = task.Current!; co.NativeTop = 0;
        if (error.Kind != ScriptErrorKind.Runtime || !IsCaught(co)) { Fail(task, error); return false; }
        ScriptValue value = error.Value is { } given ? Placed(co, given, error.Level) : ScriptValue.Of(ScriptString.Create(Place(co, error.Level) + error.Message, Meter));
        while (true)
        {
            while (co.Depth > 0)
            {
                ref Frame f = ref co.Frames[co.Depth - 1];
                if (f.Marker is Marker.Protected or Marker.Handler)
                {
                    // Deliver would put 'true' before the values of a protected call.
                    f.Marker = Marker.Handler; Deliver(co, new(in value), 0, 0, After.Below, 0); return true;
                }
                if (f.Marker == Marker.Handled)
                {
                    int slot = f.Base; f.Marker = Marker.Handler; f.Top = slot + 3; co.Room(slot + 3 + Spare, Meter, Limits.StackValues);
                    co.Stack[slot + 1] = co.Stack[slot]; co.Stack[slot + 2] = value; Invoke(co, slot + 1, 1, slot + 1, -1, After.Below, 0); return true;
                }
                co.Depth--;
            }
            var resumer = co.Resumer ?? throw ScriptError.Damaged(); co.Die(); co = resumer; co.Status = CoroutineStatus.Running; task.Current = co;
            ref Frame m = ref co.Frames[co.Depth - 1]; if (m.Marker == Marker.Wrapped) { co.Depth--; continue; }
            m.Marker = Marker.Handler; Deliver(co, new(in value), 0, 0, After.Below, 0); return true;
        }
    }

    private static bool IsCaught(Coroutine? co)
    {
        for (; co is not null; co = co.Resumer)
            for (int i = co.Depth - 1; i >= 0; i--) if (co.Frames[i].Marker is Marker.Protected or Marker.Handled or Marker.Handler or Marker.Resume) return true;
        return false;
    }

    private void Fail(ScriptTask task, ScriptError error)
    {
        ScriptProblem problem; try { problem = Describe(task, error); } catch (Exception e) { problem = new(ScriptErrorKind.Internal, ScriptError.Internal(e).Message, null, 0, null, []); }
        Stop(task); task.Keep([]); task.Problem = problem; task.Status = ScriptStatus.Failed;
    }

    internal void Stop(ScriptTask task)
    {
        for (var co = task.Current; co is not null;) { var resumer = co.Resumer; if (co == task.Root) break; co.Die(); co = resumer; }
        task.Current = null; var root = task.Root; root.Status = CoroutineStatus.Dead; root.Depth = root.Pending = root.NativeTop = 0;
    }
}
