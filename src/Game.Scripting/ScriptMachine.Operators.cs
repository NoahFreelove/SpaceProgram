using System;

namespace Game.Scripting;

public sealed partial class ScriptMachine
{
    private const int LongestChain = 100;
    private const int HopCost = 3; // looks for the key in one table and for '__index' in another, and none of it needs to be near

    internal ScriptValue Metamethod(in ScriptValue of, Meta which)
    {
        var meta = of.Tag is Table t ? t.Metatable : of.Tag is ScriptString ? TextMeta : null; return meta is null ? default : meta.Metamethod(which);
    }

    /// <summary>Calls a metamethod with two or three arguments, in the room above the registers of the running function.</summary>
    private void CallMeta(Coroutine co, in ScriptValue handler, in ScriptValue a, in ScriptValue b, int to, int wanted, After after = After.Values, int target = 0, ScriptValue? c = null)
    {
        ref Frame f = ref co.Frames[co.Depth - 1]; int at = f.Base + f.Function!.Code.Registers; co.Room(at + 4 + Spare, Meter, Limits.StackValues); var stack = co.Stack;
        stack[at] = handler; stack[at + 1] = a; stack[at + 2] = b; if (c is { } third) stack[at + 3] = third;
        Invoke(co, at, c is null ? 2 : 3, to, wanted, after, target);
    }

    /// <summary>stack[to] = target[key]</summary>
    private void Index(Coroutine co, ScriptValue target, ScriptValue key, int to)
    {
        for (int hops = 0; hops < LongestChain; hops++)
        {
            ScriptValue handler;
            if (target.Tag is Table table)
            {
                var value = table.Get(key);
                if (!value.IsNil || table.Metatable is null || (handler = table.Metatable.Metamethod(Meta.Index)).IsNil) { co.Stack[to] = value; return; }
            }
            else if ((handler = Metamethod(target, Meta.Index)).IsNil) throw CannotIndex(co, target, key, false);
            if (handler.Tag is Function) { CallMeta(co, handler, target, key, to, 1); return; }
            target = handler; Meter.Charge(HopCost);
        }
        throw new ScriptError("the '__index' of this table leads round in a circle");
    }

    /// <summary>target[key] = value</summary>
    private void SetIndex(Coroutine co, ScriptValue target, ScriptValue key, ScriptValue value)
    {
        for (int hops = 0; hops < LongestChain; hops++)
        {
            ScriptValue handler;
            if (target.Tag is Table table)
            {
                if (table.Metatable is null || (handler = table.Metatable.Metamethod(Meta.NewIndex)).IsNil || !table.Get(key).IsNil) { table.Set(key, value); return; }
            }
            else if ((handler = Metamethod(target, Meta.NewIndex)).IsNil) throw CannotIndex(co, target, key, true);
            if (handler.Tag is Function) { CallMeta(co, handler, target, key, 0, 0, After.Values, 0, value); return; }
            target = handler; Meter.Charge(HopCost);
        }
        throw new ScriptError("the '__newindex' of this table leads round in a circle");
    }

    /// <summary>What an operator does when it is not given two numbers that suit it.</summary>
    private void Calculate(Coroutine co, Op op, ScriptValue a, ScriptValue b, int register)
    {
        int to = co.Frames[co.Depth - 1].Base + register; var which = MetaNames.Of(op); var handler = Metamethod(a, which); if (handler.IsNil) handler = Metamethod(b, which);
        if (!handler.IsNil) { CallMeta(co, handler, a, b, to, 1); return; }
        // As in Lua, a text that looks like a number will do for sums, but not for bits.
        bool bits = op is >= Op.BitAnd and <= Op.ShiftRight; ScriptValue result = default;
        if (bits && (a.Tag is ScriptString || b.Tag is ScriptString) || !Numbers.Coerce(a, out var x, Meter) || !Numbers.Coerce(b, out var y, Meter) || !Numbers.Calculate(op, x, y, ref result)) throw CannotCalculate(co, op, a, b);
        co.Stack[to] = result;
    }

    private void CalculateOne(Coroutine co, Op op, ScriptValue a, int register)
    {
        int to = co.Frames[co.Depth - 1].Base + register;
        if (op == Op.Length && a.Tag is ScriptString text) { co.Stack[to] = text.Length; return; }
        var handler = Metamethod(a, op == Op.Negate ? Meta.Negate : op == Op.BitNot ? Meta.BitNot : Meta.Length); if (!handler.IsNil) { CallMeta(co, handler, a, a, to, 1); return; }
        if (op == Op.Length) { co.Stack[to] = a.Tag is Table t ? t.Count : throw CannotCalculate(co, op, a, default); return; }
        if (!Numbers.Coerce(a, out var x, Meter) || op == Op.BitNot && a.AsWhole is null) throw CannotCalculate(co, op, a, default);
        if (op == Op.BitNot) co.Stack[to] = ~x.AsWhole!.Value; else if (x.IsWhole) co.Stack[to] = unchecked(-x.Bits); else co.Stack[to] = -x.Double;
    }

    /// <summary>Jumps to <paramref name="target"/> if a &lt; b (or a &lt;= b) is <paramref name="when"/>.</summary>
    private void Compare(Coroutine co, bool orSame, ScriptValue a, ScriptValue b, bool when, int target)
    {
        if (a.AsNumber is not null && b.AsNumber is not null)
        {
            if ((orSame ? Numbers.LessOrSame(a, b) : Numbers.Less(a, b)) == when) co.Frames[co.Depth - 1].Next = target;
            return;
        }
        if (a.Tag is ScriptString s && b.Tag is ScriptString t)
        {
            int order = ScriptString.Compare(s, t, Meter); if ((orSame ? order <= 0 : order < 0) == when) co.Frames[co.Depth - 1].Next = target;
            return;
        }
        var which = orSame ? Meta.LessOrSame : Meta.Less; var handler = Metamethod(a, which); if (handler.IsNil) handler = Metamethod(b, which);
        if (handler.IsNil) throw CannotCompare(co, a, b);
        CallMeta(co, handler, a, b, 0, 1, After.Test, when ? target : ~target);
    }

    private void AreEqual(Coroutine co, Table a, Table b, bool when, int target)
    {
        var handler = a.Metatable?.Metamethod(Meta.Equal) ?? default; if (handler.IsNil) handler = b.Metatable?.Metamethod(Meta.Equal) ?? default;
        if (!handler.IsNil) CallMeta(co, handler, ScriptValue.Of(a), ScriptValue.Of(b), 0, 1, After.Test, when ? target : ~target); else if (!when) co.Frames[co.Depth - 1].Next = target;
    }

    /// <summary>The instruction Concat. It joins from the right, as much as possible at once. A metamethod interrupts it: its result takes the
    /// place of the two values it was given, and the instruction starts again from there.</summary>
    private void Join(Coroutine co, in Instruction i)
    {
        ref Frame f = ref co.Frames[co.Depth - 1]; int first = f.Base + i.B, last = f.Joined > 0 ? f.Joined : first + i.C - 1; f.Joined = 0; var stack = co.Stack;
        while (last > first)
        {
            long length = 0; int from = last + 1;
            while (from > first && (stack[from - 1].Tag is ScriptString || stack[from - 1].AsNumber is not null))
            {
                ref var part = ref stack[--from]; if (part.Tag is not ScriptString) part = ScriptValue.Of(Numbers.ToText(part, Meter));
                length += ((ScriptString)part.Tag!).Length;
            }
            if (from >= last)
            {
                // The last one or the one before it is not a text.
                ref var a = ref stack[last - 1]; ref var b = ref stack[last]; var handler = Metamethod(a, Meta.Concat); if (handler.IsNil) handler = Metamethod(b, Meta.Concat);
                if (handler.IsNil) throw CannotJoin(co, from == last ? a : b, from == last ? last - first : last - first + 1);
                CallMeta(co, handler, a, b, last - 1, 1, After.Concat); return;
            }
            Meter.AllocateText(length); var bytes = new byte[length]; int at = 0; Meter.Charge(last - from);
            for (int n = from; n <= last; n++) { var part = ((ScriptString)stack[n].Tag!).Bytes; part.CopyTo(bytes, at); at += part.Length; }
            stack[from] = ScriptValue.Of(ScriptString.Adopt(bytes)); last = from;
        }
        stack[f.Base + i.A] = stack[first];
    }
}
