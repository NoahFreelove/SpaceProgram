using System;
using System.Runtime.CompilerServices;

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
        CheckIsStill(); RuntimeHelpers.EnsureSufficientExecutionStack(); _running = task; Meter.IsStrict = true; _budget = budget; _goesOn = goesOn; Meter.Left = Math.Max(budget, 0) - _debt; long before = Meter.Left; ScriptError? error = null;
        try
        {
            // Whoever still owes as much as this does nothing at all: even entering the function could mean going through all of the memory once more.
            if (Meter.Left < 0) { if (goesOn) return; error = OutOfBudget(); } else try { Meter.Check(); } catch (ScriptError e) { error = e; }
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
                // Whether there is enough depends on who called us and not on the script, so the script is not told.
                catch (InsufficientExecutionStackException) { Fail(task, new("the game had too little stack left when it called this script")); throw; }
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
        var co = task.Current!; ref Frame frame = ref co.Frames[co.Depth - 1]; var function = frame.Function!; var proto = function.Code; var k = proto.Constants; var r = co.Stack.AsSpan(frame.Base, proto.Registers);
        while (true)
        {
            if (!NoShortWays) RunSimple(ref frame, r, Globals, meter);
            int next = frame.Next;
            if (--meter.Left < 0)
            {
                // The next instruction has not been started, so this is exactly where to go on.
                if (_goesOn) { meter.Left++; return; }
                frame.Next = next + 1; throw OutOfBudget();
            }
            var i = proto.Code[next]; frame.Next = next + 1;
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
                case Op.GetOuter or Op.GetOuterFor: r[i.A] = function.Outer[i.B].Value; break;
                case Op.SetOuter: function.Outer[i.B].Value = r[i.A]; break;
                case Op.GetGlobal: Index(co, ScriptValue.Of(Globals), k[i.C], frame.Base + i.A); goto enter;
                case Op.GetGlobalFor: Index(co, ScriptValue.Of(Globals), k[i.B], frame.Base + i.A); goto enter;
                case Op.SetGlobal: SetIndex(co, ScriptValue.Of(Globals), k[i.C], r[i.A]); goto enter;
                case Op.GetField: Index(co, r[i.B], k[i.C], frame.Base + i.A); goto enter;
                case Op.GetIndex: Index(co, r[i.B], r[i.C], frame.Base + i.A); goto enter;
                case Op.SetField: SetIndex(co, r[i.A], k[i.C], r[i.B]); goto enter;
                case Op.SetIndex: SetIndex(co, r[i.A], r[i.B], r[i.C]); goto enter;
                case Op.Method: { var self = r[i.B]; r[i.A + 1] = self; Index(co, self, k[i.C], frame.Base + i.A); goto enter; }

                case >= Op.Add and <= Op.ShiftRight: if (i.Op == Op.Modulo) ChargeModulo(r[i.B], r[i.C]); if (Numbers.Calculate(i.Op, r[i.B], r[i.C], ref r[i.A])) break; Calculate(co, i.Op, r[i.B], r[i.C], i.A); goto enter;
                case >= Op.AddK and <= Op.PowerK: { var op = i.Op - Op.AddK + Op.Add; if (op == Op.Modulo) ChargeModulo(r[i.B], k[i.C]); if (Numbers.Calculate(op, r[i.B], k[i.C], ref r[i.A])) break; Calculate(co, op, r[i.B], k[i.C], i.A); goto enter; }
                case Op.Negate or Op.BitNot or Op.Length: CalculateOne(co, i.Op, r[i.B], i.A); goto enter;
                case Op.Not: r[i.A] = !r[i.B].IsTrue; break;
                case Op.Concat: Join(co, i); goto enter;

                case Op.Jump: frame.Next = i.C; break;
                case Op.JumpTrue: if (r[i.A].IsTrue) frame.Next = i.C; break;
                case Op.JumpFalse: if (!r[i.A].IsTrue) frame.Next = i.C; break;
                case >= Op.JumpLess and <= Op.JumpNotLessOrSame: { int which = i.Op - Op.JumpLess; Compare(co, which >= 2, r[i.A], r[i.B], (which & 1) == 0, i.C); goto enter; }
                case >= Op.JumpLessK and <= Op.JumpNotMoreOrSameK:
                {
                    // 'x > 5' is '5 < x'.
                    int which = i.Op - Op.JumpLessK; if (which < 4) Compare(co, which >= 2, r[i.A], k[i.B], (which & 1) == 0, i.C); else Compare(co, which >= 6, k[i.B], r[i.A], (which & 1) == 0, i.C);
                    goto enter;
                }
                case Op.JumpEqual or Op.JumpNotEqual:
                    if (r[i.A].Tag is Table one && r[i.B].Tag is Table other && one != other && (one.Metatable ?? other.Metatable) is not null) { AreEqual(co, one, other, i.Op == Op.JumpEqual, i.C); goto enter; }
                    if (ScriptValue.Same(r[i.A], r[i.B], meter) == (i.Op == Op.JumpEqual)) frame.Next = i.C;
                    break;
                case Op.JumpEqualK or Op.JumpNotEqualK: if (ScriptValue.Same(r[i.A], k[i.B], meter) == (i.Op == Op.JumpEqualK)) frame.Next = i.C; break;

                case Op.Call:
                {
                    int slot = frame.Base + i.A, count = i.B != 0 ? i.B - 1 : frame.Top - slot - 1;
                    frame.Top = 0;
                    if (co.Stack[slot].Tag is Closure callee) Enter(co, callee, slot, count, slot, i.C - 1, After.Values, 0); else Invoke(co, slot, count, slot, i.C - 1, After.Values, 0);
                    goto enter;
                }
                case Op.TailCall:
                {
                    // The function that is called takes the place of this one, so that calling on in this way never fills the stack. One in C# is
                    // finished at once and needs no place, and if there is anything to complain about, this one has the line and the names for it.
                    int slot = frame.Base + i.A, count = i.B != 0 ? i.B - 1 : frame.Top - slot - 1; var stack = co.Stack; var f = frame; ref readonly var called = ref stack[slot];
                    if (called.Tag is not Closure && (called.Tag is Native || Metamethod(called, Meta.Call).IsNil)) { frame.Top = 0; Invoke(co, slot, count, slot, -1, After.Values, 0); goto enter; }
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

                case Op.ForPrepare: if (!PrepareLoop(r.Slice(i.A, 4))) frame.Next = i.C; break;
                case Op.ForLoop: if (GoRound(r.Slice(i.A, 4))) frame.Next = i.C; break;
                case Op.ForCall:
                    if (GoThrough(r.Slice(i.A, i.B + 3))) break;
                    r.Slice(i.A, 3).CopyTo(r[(i.A + 3)..]); Invoke(co, frame.Base + i.A + 3, 2, frame.Base + i.A + 3, i.B, After.Values, 0); goto enter;
                case Op.ForNext: if (r[i.A + 3].Tag is not null) { r[i.A + 2] = r[i.A + 3]; frame.Next = i.C; } break;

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

    private void ChargeModulo(in ScriptValue a, in ScriptValue b) { if ((a.IsReal || b.IsReal) && a.ToDouble(out double x) && b.ToDouble(out double y)) Meter.Charge(Numbers.ModuloCost(x, y)); }

    /// <summary>For tests: everything is done by <see cref="Execute"/>, which has to come to the same.</summary>
    internal bool NoShortWays;

    /// <summary>The short way for what scripts do all the time: sums, jumps and fields that are there. It stops before the first instruction that it
    /// has no short way for, or when the budget is spent; <see cref="Execute"/> knows what to do then. So nothing here decides anything: whatever is
    /// not plain is left alone.</summary>
    /// <remarks>It is a method of its own, and has so few variables, because the processor's registers have to hold them all. It counts in one of them:
    /// whatever else might charge the meter gets the true count first.
    /// The constants of the sums and comparisons here are always numbers. Below 2^53 a whole number loses nothing by becoming another kind of number.</remarks>
    private static void RunSimple(ref Frame frame, Span<ScriptValue> r, Table globals, Meter meter)
    {
        var code = frame.Function!.Code.Code; var k = frame.Function.Code.Constants; int next = frame.Next; long left = meter.Left;
        while (left > 0 && (uint)next < (uint)code.Length)
        {
            var i = code[next];
            switch (i.Op)
            {
                case Op.Move: r[i.A].Take(r[i.B]); break;
                case Op.Constant: r[i.A].Take(k[i.C]); break;
                case Op.GetOuter: r[i.A].Take(frame.Function.Outer[i.B].Value); break;
                case Op.GetGlobal: meter.Left = left; if (!globals.Find((ScriptString)k[i.C].Tag!, ref r[i.A])) goto stop; left = meter.Left; break;
                case Op.GetOuterFor:
                {
                    ref readonly var outer = ref frame.Function.Outer[i.B].Value;
                    if (left > 1 && outer.Tag is Table from && from.Guess((ScriptString)k[i.C].Tag!, ref r[i.A])) { next += 2; left -= 2; continue; }
                    r[i.A].Take(outer); break;
                }
                case Op.GetGlobalFor:
                {
                    meter.Left = left; var global = globals.Get((ScriptString)k[i.B].Tag!); if (global.Tag is null) goto stop; left = meter.Left;
                    if (left > 1 && global.Tag is Table from)
                    {
                        var name = (ScriptString)k[i.C].Tag!; if (from.Guess(name, ref r[i.A])) { next += 2; left -= 2; continue; }
                        if (from.Find(name, ref r[i.A])) { left = meter.Left - 2; next += 2; continue; }
                    }
                    r[i.A].Take(global); break;
                }
                case Op.GetField:
                {
                    if (r[i.B].Tag is not Table from) goto stop; var name = (ScriptString)k[i.C].Tag!; if (from.Guess(name, ref r[i.A])) break;
                    meter.Left = left; if (!from.Find(name, ref r[i.A])) goto stop; left = meter.Left; break;
                }
                case Op.SetField:
                {
                    if (r[i.A].Tag is not Table to) goto stop; var name = (ScriptString)k[i.C].Tag!; if (to.GuessReplace(name, r[i.B])) break;
                    meter.Left = left; if (!to.Replace(name, r[i.B])) goto stop; left = meter.Left; break;
                }
                case Op.GetIndex: if (r[i.C].Tag != ScriptValue.Whole || r[i.B].Tag is not Table list || !list.Find(r[i.C].Bits, ref r[i.A])) goto stop; break;
                case Op.SetIndex: if (r[i.B].Tag != ScriptValue.Whole || r[i.A].Tag is not Table changed || !changed.Replace(r[i.B].Bits, r[i.C])) goto stop; break;

                case Op.Add:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double + y.Double);
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits + y.Bits)); else goto mixed;
                    break;
                }
                case Op.Subtract:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double - y.Double);
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits - y.Bits)); else goto mixed;
                    break;
                }
                case Op.Multiply:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double * y.Double);
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits * y.Bits)); else goto mixed;
                    break;
                }
                case Op.Divide:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref r[i.C];
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double / y.Double); else goto mixed;
                    break;
                }
                case Op.Power:
                mixed:
                    // Such as a whole number and another.
                    if (!Numbers.Calculate(i.Op, r[i.B], r[i.C], ref r[i.A])) goto stop;
                    break;
                case Op.AddK:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref k[i.C];
                    if (x.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double + (y.Tag == ScriptValue.Real ? y.Double : y.Bits));
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits + y.Bits)); else goto mixedWithConstant;
                    break;
                }
                case Op.SubtractK:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref k[i.C];
                    if (x.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double - (y.Tag == ScriptValue.Real ? y.Double : y.Bits));
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits - y.Bits)); else goto mixedWithConstant;
                    break;
                }
                case Op.MultiplyK:
                {
                    ref readonly var x = ref r[i.B]; ref readonly var y = ref k[i.C];
                    if (x.Tag == ScriptValue.Real) r[i.A].SetReal(x.Double * (y.Tag == ScriptValue.Real ? y.Double : y.Bits));
                    else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) r[i.A].SetWhole(unchecked(x.Bits * y.Bits)); else goto mixedWithConstant;
                    break;
                }
                case Op.DivideK: if (r[i.B].Tag != ScriptValue.Real) goto mixedWithConstant; r[i.A].SetReal(r[i.B].Double / (k[i.C].Tag == ScriptValue.Real ? k[i.C].Double : k[i.C].Bits)); break;
                case Op.PowerK:
                    if (r[i.B].Tag == ScriptValue.Real) { r[i.A].SetReal(Elementary.Pow(r[i.B].Double, k[i.C].Tag == ScriptValue.Real ? k[i.C].Double : k[i.C].Bits)); break; }
                mixedWithConstant:
                    if (!Numbers.Calculate(i.Op - Op.AddK + Op.Add, r[i.B], k[i.C], ref r[i.A])) goto stop;
                    break;
                case Op.Negate: if (r[i.B].Tag != ScriptValue.Real) goto stop; r[i.A].SetReal(-r[i.B].Double); break;
                case Op.Not: r[i.A] = !r[i.B].IsTrue; break;
                case Op.True: r[i.A] = true; break;
                case Op.False: r[i.A] = false; break;
                case Op.Length: if (r[i.B].Tag is not Table { Metatable: null } counted) goto stop; r[i.A].SetWhole(counted.Count); break;

                case Op.Jump: next = i.C; left--; continue;
                case Op.JumpTrue: if (!r[i.A].IsTrue) break; next = i.C; left--; continue;
                case Op.JumpFalse: if (r[i.A].IsTrue) break; next = i.C; left--; continue;
                case Op.JumpLess or Op.JumpNotLess:
                {
                    ref readonly var x = ref r[i.A]; ref readonly var y = ref r[i.B]; bool yes;
                    if (x.Tag == ScriptValue.Real && y.Tag == ScriptValue.Real) yes = x.Double < y.Double; else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) yes = x.Bits < y.Bits; else if (IsMixed(x, y)) yes = Numbers.Less(x, y); else goto stop;
                    if (yes != (i.Op == Op.JumpLess)) break; next = i.C; left--; continue;
                }
                case Op.JumpLessK or Op.JumpNotLessK:
                {
                    ref readonly var x = ref r[i.A]; ref readonly var y = ref k[i.B]; bool yes;
                    if (x.Tag == ScriptValue.Real && Math.Abs(x.Double) < Numbers.TwoTo53) yes = x.Double < (y.Tag == ScriptValue.Real ? y.Double : y.Bits); else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) yes = x.Bits < y.Bits; else if (IsMixed(x, y)) yes = Numbers.Less(x, y); else goto stop;
                    if (yes != (i.Op == Op.JumpLessK)) break; next = i.C; left--; continue;
                }
                case Op.JumpMoreK or Op.JumpNotMoreK:
                {
                    ref readonly var x = ref r[i.A]; ref readonly var y = ref k[i.B]; bool yes;
                    if (x.Tag == ScriptValue.Real && Math.Abs(x.Double) < Numbers.TwoTo53) yes = x.Double > (y.Tag == ScriptValue.Real ? y.Double : y.Bits); else if (x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Whole) yes = x.Bits > y.Bits; else if (IsMixed(x, y)) yes = Numbers.Less(y, x); else goto stop;
                    if (yes != (i.Op == Op.JumpMoreK)) break; next = i.C; left--; continue;
                }
                case Op.Call:
                {
                    if (r[i.A].Tag is not Native sum || i.C != 2) goto stop;
                    if (i.B == 2 && sum.One is { } one && r[i.A + 1].Tag == ScriptValue.Real) r[i.A].SetReal(one(r[i.A + 1].Double));
                    else if (i.B == 3 && sum.Two is { } two && r[i.A + 1].Tag == ScriptValue.Real && r[i.A + 2].Tag == ScriptValue.Real) r[i.A].SetReal(two(r[i.A + 1].Double, r[i.A + 2].Double));
                    else goto stop;
                    left -= sum.QuickCost; break;
                }
                case Op.JumpEqualK or Op.JumpNotEqualK:
                    meter.Left = left; if (ScriptValue.Same(r[i.A], k[i.B], meter) != (i.Op == Op.JumpEqualK)) { left = meter.Left; break; }
                    left = meter.Left - 1; next = i.C; continue;
                case Op.ForLoop:
                {
                    var loop = r.Slice(i.A, 4); if (loop[2].Tag != ScriptValue.Whole) { if (!GoRound(loop)) break; next = i.C; left--; continue; }
                    long rounds = loop[1].Bits; if (rounds == 0) break;
                    loop[1].Bits = rounds - 1; long number = unchecked(loop[0].Bits + loop[2].Bits); loop[0].Bits = number; loop[3].SetWhole(number); next = i.C; left--; continue;
                }
                default: goto stop;
            }
            next++; left--;
        }
    stop:
        frame.Next = next; meter.Left = left;
    }

    /// <summary>A whole number and another.</summary>
    private static bool IsMixed(in ScriptValue x, in ScriptValue y) => x.Tag == ScriptValue.Real ? y.Tag == ScriptValue.Whole : x.Tag == ScriptValue.Whole && y.Tag == ScriptValue.Real;

    /// <summary>The next round of a <c>for</c> with numbers. False if that was the last.</summary>
    private static bool GoRound(Span<ScriptValue> loop)
    {
        if (loop[2].Tag == ScriptValue.Whole)
        {
            long rounds = loop[1].Bits; if (rounds == 0) return false;
            loop[1].Bits = rounds - 1; loop[0].Bits = unchecked(loop[0].Bits + loop[2].Bits);
        }
        else
        {
            double step = loop[2].Double, number = loop[0].Double + step, last = loop[1].Double; if (!(step > 0 ? number <= last : number >= last)) return false;
            loop[0].SetReal(number);
        }
        loop[3] = loop[0]; return true;
    }

    /// <summary>The next step of a <c>for ... in pairs(t)</c> or <c>ipairs(t)</c> without calling anything. False if it is another function that says what comes next.</summary>
    private static bool GoThrough(Span<ScriptValue> loop)
    {
        if (loop[0].Tag == Library.Next && loop[1].Tag is Table all)
        {
            all.Next(loop[2], out loop[3], out var value); if (loop.Length > 4) loop[4] = value;
        }
        else if (loop[0].Tag == Library.NextItem && loop[1].Tag is Table { Metatable: null } list && loop[2].Tag == ScriptValue.Whole)
        {
            long place = loop[2].Bits + 1; var item = list.Get(place); if (item.Tag is null) loop[3] = default; else loop[3] = place;
            if (loop.Length > 4) loop[4] = item;
        }
        else return false;
        if (loop.Length > 5) loop[5..].Clear(); return true;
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
