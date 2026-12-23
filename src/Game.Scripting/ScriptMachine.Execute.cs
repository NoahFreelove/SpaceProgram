using System;

namespace Game.Scripting;

public sealed partial class ScriptMachine
{
    /// <summary>What the last run took more than it had. The next one pays for it. Work for the game in between, such as making a text, costs the script nothing.</summary>
    private long _debt;
    private long _budget; private bool _goesOn;

    /// <summary>A long piece of work inside one instruction asks this now and then. True if the script is to be stopped for good.</summary>
    internal bool IsOverBudget => Meter.Left < 0 && !_goesOn;
    internal ScriptError OutOfBudget() => ScriptError.OutOfBudget(_budget);

    internal void Run(ScriptTask task, long budget, bool goesOn)
    {
        CheckIsStill(); _running = task; Meter.IsStrict = true; _budget = budget; _goesOn = goesOn; Meter.Left = budget - _debt; long before = Meter.Left; ScriptError? error = null;
        try
        {
            while (true)
            {
                try
                {
                    if (error is { } e) { error = null; if (!Unwind(task, e)) return; }
                    else if (task.Current is { Depth: 0, Pending: > 0 } fresh) Begin(fresh);
                    if (task.Status == ScriptStatus.Ready) Execute(task);
                    return;
                }
                catch (ScriptError e) { error = e; _inHost = false; }
                catch (Exception e) when (!_inHost) { error = ScriptError.Internal(e); }
            }
        }
        finally
        {
            // Only a mistake in the game's own function gets here with this set. It is the game's to report; the script is over.
            if (_inHost) { _inHost = false; Fail(task, new("the game made a mistake in a function this script called")); }
            task.Used = before - Meter.Left; _debt = Math.Max(0, -Meter.Left); _running = null; Meter.IsStrict = false;
        }
    }

    /// <summary>Runs instructions until the task is no longer ready or its budget is spent. No instruction calls this method again: functions,
    /// metamethods and coroutines are entered by changing the frames and starting over at the top.</summary>
    private void Execute(ScriptTask task)
    {
        var meter = Meter;
    enter:
        if (task.Status != ScriptStatus.Ready) return;
        var co = task.Current!; ref Frame frame = ref co.Frames[co.Depth - 1]; var function = frame.Function!; var proto = function.Code;
        var code = proto.Code; var k = proto.Constants; int next = frame.Next; var r = co.Stack.AsSpan(frame.Base, proto.Registers);
        while (true)
        {
            if (--meter.Left < 0)
            {
                // The next instruction has not been started, so this is exactly where to go on.
                if (_goesOn) { meter.Left++; frame.Next = next; return; }
                frame.Next = next + 1; throw OutOfBudget();
            }
            ref readonly Instruction i = ref code[next++]; frame.Next = next;
            switch (i.Op)
            {
                case Op.Move: r[i.A] = r[i.B]; break;
                case Op.Constant: r[i.A] = k[i.C]; break;
                case Op.Nil: r.Slice(i.A, i.B).Clear(); break;
                case Op.True: r[i.A] = true; break;
                case Op.False: r[i.A] = false; break;
                case Op.NewCell: r[i.A] = new(NewCell(r[i.A])); break;
                case Op.GetCell: r[i.A] = r[i.B].Tag is Cell cell ? cell.Value : throw ScriptError.Damaged(); break;
                case Op.SetCell: if (r[i.A].Tag is Cell to) to.Value = r[i.B]; else throw ScriptError.Damaged(); break;
                case Op.GetOuter: r[i.A] = function.Outer[i.B].Value; break;
                case Op.SetOuter: function.Outer[i.B].Value = r[i.A]; break;
                case Op.GetGlobal:
                    r[i.A] = Globals.Get((ScriptString)k[i.C].Tag!);
                    if (r[i.A].Tag is null && Globals.Metatable is not null) { Index(co, ScriptValue.Of(Globals), k[i.C], frame.Base + i.A); goto enter; }
                    break;
                case Op.SetGlobal:
                    if (Globals.Metatable is null) { Globals.Set(k[i.C], r[i.A]); break; }
                    SetIndex(co, ScriptValue.Of(Globals), k[i.C], r[i.A]); goto enter;
                case Op.GetField:
                    if (r[i.B].Tag is Table inTable)
                    {
                        var value = inTable.Get((ScriptString)k[i.C].Tag!);
                        if (value.Tag is not null || inTable.Metatable is null) { r[i.A] = value; break; }
                    }
                    Index(co, r[i.B], k[i.C], frame.Base + i.A); goto enter;
                case Op.GetIndex:
                    if (r[i.B].Tag is Table inList)
                    {
                        ref readonly var key = ref r[i.C]; var value = key.Tag == ScriptValue.Whole ? inList.Get(key.Bits) : inList.Get(key);
                        if (value.Tag is not null || inList.Metatable is null) { r[i.A] = value; break; }
                    }
                    Index(co, r[i.B], r[i.C], frame.Base + i.A); goto enter;
                case Op.SetField:
                    if (r[i.A].Tag is Table { Metatable: null } toTable) { toTable.Set(k[i.C], r[i.B]); break; }
                    SetIndex(co, r[i.A], k[i.C], r[i.B]); goto enter;
                case Op.SetIndex:
                    if (r[i.A].Tag is Table { Metatable: null } toList) { toList.Set(r[i.B], r[i.C]); break; }
                    SetIndex(co, r[i.A], r[i.B], r[i.C]); goto enter;
                case Op.Method: { var self = r[i.B]; r[i.A + 1] = self; Index(co, self, k[i.C], frame.Base + i.A); goto enter; }

                case Op.Add:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double + y.Double);
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits + y.Bits));
                    else if (x.ToDouble(out double p) && y.ToDouble(out double q)) r[i.A].SetReal(p + q);
                    else { Calculate(co, i.Op, x, y, i.A); goto enter; }
                    break;
                }
                case Op.Subtract:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double - y.Double);
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits - y.Bits));
                    else if (x.ToDouble(out double p) && y.ToDouble(out double q)) r[i.A].SetReal(p - q);
                    else { Calculate(co, i.Op, x, y, i.A); goto enter; }
                    break;
                }
                case Op.Multiply:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double * y.Double);
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits * y.Bits));
                    else if (x.ToDouble(out double p) && y.ToDouble(out double q)) r[i.A].SetReal(p * q);
                    else { Calculate(co, i.Op, x, y, i.A); goto enter; }
                    break;
                }
                case Op.Divide:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.ToDouble(out double p) && y.ToDouble(out double q)) { r[i.A].SetReal(p / q); break; }
                    Calculate(co, i.Op, x, y, i.A); goto enter;
                }
                case Op.FloorDivide or Op.Modulo or Op.Power or Op.BitAnd or Op.BitOr or Op.BitXor or Op.ShiftLeft or Op.ShiftRight:
                    if (Numbers.Calculate(i.Op, r[i.B], r[i.C], out var result)) { r[i.A] = result; break; }
                    Calculate(co, i.Op, r[i.B], r[i.C], i.A); goto enter;
                case Op.AddK:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref k[i.C];
                    if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits + y.Bits));
                    else if (x.ToDouble(out double p) && y.ToDouble(out double q)) r[i.A].SetReal(p + q);
                    else { Calculate(co, Op.Add, x, y, i.A); goto enter; }
                    break;
                }
                case Op.SubtractK:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref k[i.C];
                    if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits - y.Bits));
                    else if (x.ToDouble(out double p) && y.ToDouble(out double q)) r[i.A].SetReal(p - q);
                    else { Calculate(co, Op.Subtract, x, y, i.A); goto enter; }
                    break;
                }
                case Op.MultiplyK:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref k[i.C];
                    if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits * y.Bits));
                    else if (x.ToDouble(out double p) && y.ToDouble(out double q)) r[i.A].SetReal(p * q);
                    else { Calculate(co, Op.Multiply, x, y, i.A); goto enter; }
                    break;
                }
                case Op.DivideK or Op.FloorDivideK or Op.ModuloK or Op.PowerK:
                    if (Numbers.Calculate(i.Op - Op.AddK + Op.Add, r[i.B], k[i.C], out var resultK)) { r[i.A] = resultK; break; }
                    Calculate(co, i.Op - Op.AddK + Op.Add, r[i.B], k[i.C], i.A); goto enter;
                case Op.Negate:
                    if (r[i.B].Tag == ScriptValue.Real) { r[i.A].SetReal(-r[i.B].Double); break; }
                    if (r[i.B].Tag == ScriptValue.Whole) { r[i.A].SetWhole(unchecked(-r[i.B].Bits)); break; }
                    CalculateOne(co, i.Op, r[i.B], i.A); goto enter;
                case Op.BitNot: if (r[i.B].AsWhole is { } bits) { r[i.A] = ~bits; break; } CalculateOne(co, i.Op, r[i.B], i.A); goto enter;
                case Op.Not: r[i.A] = !r[i.B].IsTrue; break;
                case Op.Length:
                    if (r[i.B].Tag is Table { Metatable: null } counted) { r[i.A].SetWhole(counted.Count); break; }
                    CalculateOne(co, i.Op, r[i.B], i.A); goto enter;
                case Op.Concat: Join(co, i); goto enter;

                case Op.Jump: next = i.C; break;
                case Op.JumpTrue: if (r[i.A].IsTrue) next = i.C; break;
                case Op.JumpFalse: if (!r[i.A].IsTrue) next = i.C; break;
                case Op.JumpLess or Op.JumpNotLess or Op.JumpLessOrSame or Op.JumpNotLessOrSame:
                {
                    ref readonly var x = ref r[i.A]; ref readonly var y = ref r[i.B]; bool yes, orSame = i.Op >= Op.JumpLessOrSame;
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) yes = orSame ? x.Double <= y.Double : x.Double < y.Double;
                    else if (x.AsNumber is not null && y.AsNumber is not null) yes = orSame ? Numbers.LessOrSame(x, y) : Numbers.Less(x, y);
                    else { Compare(co, orSame, x, y, i.Op is Op.JumpLess or Op.JumpLessOrSame, i.C); goto enter; }
                    if (yes == i.Op is Op.JumpLess or Op.JumpLessOrSame) next = i.C;
                    break;
                }
                case Op.JumpLessK or Op.JumpNotLessK or Op.JumpLessOrSameK or Op.JumpNotLessOrSameK or Op.JumpMoreK or Op.JumpNotMoreK or Op.JumpMoreOrSameK or Op.JumpNotMoreOrSameK:
                {
                    ref readonly var x = ref r[i.A]; ref readonly var y = ref k[i.B]; int which = i.Op - Op.JumpLessK; bool yes;
                    if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole)
                        yes = (which >> 1) switch { 0 => x.Bits < y.Bits, 1 => x.Bits <= y.Bits, 2 => x.Bits > y.Bits, _ => x.Bits >= y.Bits };
                    else if (x.AsNumber is not null)
                        yes = (which >> 1) switch { 0 => Numbers.Less(x, y), 1 => Numbers.LessOrSame(x, y), 2 => Numbers.Less(y, x), _ => Numbers.LessOrSame(y, x) };
                    else if (which < 4) { Compare(co, which >= 2, x, y, (which & 1) == 0, i.C); goto enter; }
                    else { Compare(co, which >= 6, y, x, (which & 1) == 0, i.C); goto enter; }
                    if (yes == ((which & 1) == 0)) next = i.C;
                    break;
                }
                case Op.JumpEqual or Op.JumpNotEqual:
                {
                    ref readonly var x = ref r[i.A]; ref readonly var y = ref r[i.B];
                    if (x.Tag is Table first && y.Tag is Table second && first != second && (first.Metatable ?? second.Metatable) is not null) { AreEqual(co, first, second, i.Op == Op.JumpEqual, i.C); goto enter; }
                    if (ScriptValue.Same(x, y, meter) == (i.Op == Op.JumpEqual)) next = i.C;
                    break;
                }
                case Op.JumpEqualK: if (ScriptValue.Same(r[i.A], k[i.B], meter)) next = i.C; break;
                case Op.JumpNotEqualK: if (!ScriptValue.Same(r[i.A], k[i.B], meter)) next = i.C; break;

                case Op.Call:
                {
                    int slot = frame.Base + i.A, count = i.B != 0 ? i.B - 1 : frame.Top - slot - 1;
                    frame.Top = 0;
                    if (co.Stack[slot].Tag is Closure callee) Enter(co, callee, slot, count, slot, i.C - 1, After.Values, 0); else Invoke(co, slot, count, slot, i.C - 1, After.Values, 0);
                    goto enter;
                }
                case Op.TailCall:
                {
                    // The function that is called takes the place of this one, so that calling on in this way never fills the stack.
                    int slot = frame.Base + i.A, count = i.B != 0 ? i.B - 1 : frame.Top - slot - 1; var stack = co.Stack; var f = frame;
                    stack.AsSpan(slot, count + 1).CopyTo(stack.AsSpan(f.Slot)); co.Depth--; Invoke(co, f.Slot, count, f.Return, f.Wanted, f.After, f.Target); goto enter;
                }
                case Op.Return:
                {
                    int first = frame.Base + i.A, count = i.B != 0 ? i.B - 1 : frame.Top - first; var f = frame; co.NativeTop = first + count; co.Depth--;
                    Deliver(co, co.Stack.AsSpan(first, count), f.Return, f.Wanted, f.After, f.Target); goto enter;
                }
                case Op.ReturnNone:
                    co.Depth--; if (frame.After == After.Values && frame.Wanted == 0) goto enter;
                    Deliver(co, [], frame.Return, frame.Wanted, frame.After, frame.Target); goto enter;
                case Op.ReturnOne:
                {
                    if (frame.After == After.Values && frame.Wanted == 1) { co.Stack[frame.Return] = r[i.A]; co.Depth--; goto enter; }
                    var f = frame; co.NativeTop = f.Base + i.A + 1; co.Depth--; Deliver(co, r.Slice(i.A, 1), f.Return, f.Wanted, f.After, f.Target); goto enter;
                }

                case Op.ForPrepare: if (PrepareLoop(r.Slice(i.A, 4))) break; next = i.C; break;
                case Op.ForLoop:
                    if (r[i.A + 2].Tag == ScriptValue.Whole)
                    {
                        ref var left = ref r[i.A + 1]; if (left.Bits == 0) break;
                        left.Bits--; long number = unchecked(r[i.A].Bits + r[i.A + 2].Bits); r[i.A].SetWhole(number); r[i.A + 3].SetWhole(number); next = i.C;
                    }
                    else
                    {
                        double step = r[i.A + 2].Double, number = r[i.A].Double + step, last = r[i.A + 1].Double; if (!(step > 0 ? number <= last : number >= last)) break;
                        r[i.A].SetReal(number); r[i.A + 3].SetReal(number); next = i.C;
                    }
                    break;
                case Op.ForCall:
                    if (r[i.A].Tag == Library.Next && r[i.A + 1].Tag is Table all)
                    {
                        all.Next(r[i.A + 2], out r[i.A + 3], out var value); if (i.B > 1) { r[i.A + 4] = value; if (i.B > 2) r.Slice(i.A + 5, i.B - 2).Clear(); }
                        break;
                    }
                    if (r[i.A].Tag == Library.NextItem && r[i.A + 1].Tag is Table { Metatable: null } list && r[i.A + 2].Tag == ScriptValue.Whole)
                    {
                        long place = r[i.A + 2].Bits + 1; var item = list.Get(place); if (item.Tag is null) r[i.A + 3] = default; else r[i.A + 3] = place;
                        if (i.B > 1) { r[i.A + 4] = item; if (i.B > 2) r.Slice(i.A + 5, i.B - 2).Clear(); }
                        break;
                    }
                    r.Slice(i.A, 3).CopyTo(r[(i.A + 3)..]); Invoke(co, frame.Base + i.A + 3, 2, frame.Base + i.A + 3, i.B, After.Values, 0); goto enter;
                case Op.ForNext: if (r[i.A + 3].Tag is not null) { r[i.A + 2] = r[i.A + 3]; next = i.C; } break;

                case Op.NewTable: r[i.A] = ScriptValue.Of(NewTable(i.B, i.C)); break;
                case Op.SetList:
                {
                    int first = frame.Base + i.A + 1, count = i.B != 0 ? i.B - 1 : frame.Top - first;
                    if (r[i.A].Tag is not Table filled) throw ScriptError.Damaged();
                    meter.Charge(count >> 2); filled.SetList(co.Stack.AsSpan(first, count), i.C); frame.Top = 0; break;
                }
                case Op.Closure:
                {
                    var inner = proto.Inner[i.C]; var outer = new Cell[inner.Outer.Length];
                    for (int n = 0; n < outer.Length; n++)
                        outer[n] = inner.Outer[n].InRegister ? r[inner.Outer[n].Index].Tag as Cell ?? throw ScriptError.Damaged() : function.Outer[inner.Outer[n].Index];
                    meter.Charge(outer.Length >> 2); r[i.A] = new(NewClosure(inner, outer)); break;
                }
                case Op.VarArg:
                {
                    int extra = frame.Extra, wanted = i.B != 0 ? i.B - 1 : extra, copied = Math.Min(extra, wanted), at = frame.Base + i.A; meter.Charge(wanted >> 2);
                    co.Room(at + wanted + Spare, meter, Limits.StackValues); var stack = co.Stack;
                    stack.AsSpan(frame.Base - extra, copied).CopyTo(stack.AsSpan(at)); stack.AsSpan(at + copied, wanted - copied).Clear(); if (i.B == 0) frame.Top = at + wanted;
                    goto enter;
                }
                default: throw ScriptError.Damaged();
            }
        }
    }

    /// <summary>Checks the numbers of a 'for' and turns the last one into how often the loop goes round. False if it does not at all.</summary>
    private bool PrepareLoop(Span<ScriptValue> r)
    {
        // As in Lua, a text that looks like a number will do, but it makes this a loop with fractions.
        for (int n = 0; n < 3; n++) if (r[n].Tag is ScriptString && Numbers.Coerce(r[n], out var number, Meter)) { r[n] = number.AsNumber!.Value; }
        for (int n = 0; n < 3; n++) if (r[n].AsNumber is null) throw new ScriptError($"the {(n == 0 ? "first number" : n == 1 ? "last number" : "step")} of a 'for' has to be a number, but it is {r[n]}");
        if (r[2].AsNumber == 0) throw new ScriptError("the step of this 'for' is 0, so it would never end");
        if (r[0].IsWhole && r[2].IsWhole)
        {
            long first = r[0].Bits, step = r[2].Bits, last = r[1].Bits;
            if (r[1].IsReal)
            {
                double end = r[1].Double; if (double.IsNaN(end)) return false;
                if (!Numbers.ToWhole(step > 0 ? Math.Floor(end) : Math.Ceiling(end), out last)) { if (end > 0 != step > 0) return false; last = step > 0 ? long.MaxValue : long.MinValue; }
            }
            if (step > 0 ? first > last : first < last) return false;
            ulong times = step > 0 ? unchecked((ulong)last - (ulong)first) / (ulong)step : unchecked((ulong)first - (ulong)last) / (unchecked((ulong)-(step + 1)) + 1);
            r[1] = unchecked((long)times); r[3] = first; return true;
        }
        for (int n = 0; n < 3; n++) r[n] = r[n].AsNumber!.Value;
        if (r[2].Double > 0 ? r[1].Double < r[0].Double : r[0].Double < r[1].Double) return false;
        r[3] = r[0]; return true;
    }
}
