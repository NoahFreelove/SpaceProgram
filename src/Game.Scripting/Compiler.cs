using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace Game.Scripting;

/// <summary>Makes instructions of what the parser read. One of these per function.</summary>
internal sealed class Compiler
{
    private const int MostRegisters = 250, ItemsAtOnce = 50, LongestName = 60, MostLabels = 500;

    private sealed class Whole(Chunk chunk, Meter meter, Names names)
    {
        internal readonly Chunk Chunk = chunk; internal readonly Meter Meter = meter; internal readonly Names Names = names;
        internal int Depth;
    }
    private struct Waiting { internal string Label; internal int At, Locals, Line; }
    private readonly record struct Label(string Name, int At);

    private readonly Whole _whole; private readonly Compiler? _outer; private readonly FunctionBody _body;
    private readonly List<Instruction> _code = []; private readonly List<int> _lines = [];
    private readonly List<ScriptValue> _constants = []; private readonly Dictionary<string, int> _texts = new(StringComparer.Ordinal);
    // By both halves: .NET's own hash of a long joins them, and then a program could be made whose numbers all collide.
    private readonly Dictionary<(object?, int, int), int> _values = [];
    private readonly List<Prototype?> _inner = []; private readonly List<Local> _outerLocals = []; private readonly List<OuterSource> _outerSources = [];
    private readonly List<Operand> _operands = []; private readonly List<Local> _scope = []; private readonly List<Label> _labels = []; private readonly List<Waiting> _gotos = [];
    private List<int>? _breaks;
    private int _free, _most = 2;

    private Compiler(Whole whole, Compiler? outer, FunctionBody body) { _whole = whole; _outer = outer; _body = body; }

    /// <summary>Compiles a source file, or throws a <see cref="ScriptException"/> that says what is wrong with it.</summary>
    internal static Chunk Compile(string name, string text, bool isLibrary, Meter meter, Names names)
    {
        var chunk = new Chunk(name, text, isLibrary); var whole = new Whole(chunk, meter, names);
        new Compiler(whole, null, Parser.Parse(name, text)).Function();
        ulong print = 14695981039346656037; void Add(long value) => print = (print ^ (ulong)value) * 1099511628211 ^ print >> 29;
        foreach (var f in chunk.All)
        {
            Add(f.Parameters); Add(f.VarArg ? 1 : 0); Add(f.Registers); Add(f.Code.Length); Add(f.Outer.Length); Add(f.Inner.Length);
            foreach (var i in f.Code) { Add((int)i.Op << 24 | i.B << 8 | i.A); Add(i.C); }
            foreach (var k in f.Constants) { Add((int)k.Kind); if (k.Tag is ScriptString s) foreach (byte b in s.Bytes) Add(b); else Add(k.Tag is Native n ? n.Id : k.Bits); Add(k.IsTrue ? 1 : 0); }
            foreach (var o in f.Outer) Add(o.InRegister ? ~o.Index : o.Index);
        }
        chunk.Fingerprint = print; return chunk;
    }

    private ScriptException Fail(int line, string message) => new(new(ScriptErrorKind.Syntax, message, _whole.Chunk.Name, line, _whole.Chunk.Line(line), []));

    private Prototype Function()
    {
        int index = _whole.Chunk.All.Count; _whole.Chunk.All.Add(null!);
        foreach (var p in _body.Parameters) { p.Register = Reserve(_body.Line); _scope.Add(p); }
        foreach (var p in _body.Parameters) if (p.Shared) Emit(Op.NewCell, _body.Line, p.Register);
        Block(_body.Block); Emit(Op.ReturnNone, _body.EndLine);
        if (_gotos.Count > 0) throw Fail(_gotos[0].Line, $"there is no label '::{_gotos[0].Label}::' that this 'goto' can reach");
        long bytes = 250 + 12L * _code.Count + 16L * _constants.Count + 8L * _inner.Count + 8L * _outerSources.Count + 12L * _operands.Count;
        foreach (var k in _constants) if (k.Tag is ScriptString s) bytes += ScriptString.Overhead + 100 + 3L * s.Length; // and what it takes to find it again
        _whole.Meter.Allocate(bytes); _whole.Meter.Unfinished += bytes; _whole.Chunk.Bytes += bytes;
        var made = new Prototype
        {
            Chunk = _whole.Chunk, Name = _body.Name, Line = _body.Line, Parameters = _body.Parameters.Count, VarArg = _body.VarArg, Registers = _most, Index = index,
            Code = _code.ToArray(), Lines = _lines.ToArray(), Constants = _constants.ToArray(), Inner = _inner.ToArray()!, Outer = _outerSources.ToArray(), Operands = _operands.ToArray()
        };
        return _whole.Chunk.All[index] = made;
    }

    // ---- small things

    private int Here => _code.Count;
    private int Emit(Op op, int line, int a = 0, int b = 0, int c = 0) { _code.Add(new(op, a, b, c)); _lines.Add(line); return _code.Count - 1; }
    private void Land(List<int> jumps, int at) { foreach (int j in jumps) Land(j, at); }
    private void Land(int jump, int at) { var i = _code[jump]; _code[jump] = new(i.Op, i.A, i.B, at); }
    private int Reserve(int line, int count = 1)
    {
        int first = _free; _free += count; _most = Math.Max(_most, _free);
        if (_free > MostRegisters) throw Fail(line, "this function needs too many values at once. Split it, or put some of them in a table"); return first;
    }

    private int Constant(in ScriptValue value)
    {
        if (value.Tag is ScriptString text)
        {
            string key = Encoding.Latin1.GetString(text.Bytes); if (_texts.TryGetValue(key, out int known)) return known;
            _constants.Add(ScriptValue.Of(_whole.Names[text])); return _texts[key] = _constants.Count - 1;
        }
        var number = (value.Tag, (int)value.Bits, (int)(value.Bits >> 32)); if (_values.TryGetValue(number, out int found)) return found;
        _constants.Add(value); return _values[number] = _constants.Count - 1;
    }

    /// <summary>Remembers what an operand of the next instruction is called in the source.</summary>
    private void Remember(int operand, Expression e)
    {
        if (!HasName(e, 0) || e.End - e.Start is <= 0 or > LongestName) return;
        if (_whole.Chunk.Text.AsSpan(e.Start, e.End - e.Start).Contains('\n')) return;
        _operands.Add(new(Here, (short)operand, (short)(e.End - e.Start), e.Start));
    }
    private static bool HasName(Expression e, int depth) => depth < 8 && (e is LocalName or GlobalName || e is Indexed i && HasName(i.Target, depth + 1) && (i.Key is Literal || HasName(i.Key, depth + 1)));

    private void Enter(int line) { RuntimeHelpers.EnsureSufficientExecutionStack(); if (++_whole.Depth > Parser.MostNested) throw Fail(line, "this is nested too deeply, or too long a sum for one expression. Give parts of it names of their own"); }

    // ---- expressions

    private bool IsPlain(Expression e, out int register)
    {
        register = 0; if (e is not LocalName { Local: { Shared: false } local } || local.Owner != _body) return false;
        register = local.Register; return true;
    }

    /// <summary>A register that holds the value: the variable's own or a new one.</summary>
    private int Any(Expression e) => IsPlain(e, out int register) ? register : New(e);

    /// <summary>Works the value out into the next free register.</summary>
    private int New(Expression e)
    {
        int at;
        if (e is First first) return New(first.Value);
        if (e is Called call) { at = _free; Call(call, 1); _free = at; return Reserve(e.Line); }
        if (e is TableValue table) return NewTable(table);
        at = Reserve(e.Line); To(e, at); return at;
    }

    /// <summary>A table that is an outer or a global variable, of which only a field is wanted.</summary>
    private bool GetFor(Expression table, int target, in ScriptValue field)
    {
        if (table is LocalName { Local: var local } && local.Owner != _body) { Emit(Op.GetOuterFor, table.Line, target, Outer(local, table.Line), Constant(field)); return true; }
        if (table is not GlobalName g || _whole.Chunk.IsLibrary) return false;
        int name = Constant(ScriptValue.Of(g.Name)); if (name > ushort.MaxValue) return false;
        Emit(Op.GetGlobalFor, table.Line, target, name, Constant(field)); return true;
    }

    /// <summary>Works the value out into a register. Nothing is written there before everything has been read, except by 'and' and 'or'.</summary>
    private void To(Expression e, int target)
    {
        Enter(e.Line); int free = _free;
        switch (e)
        {
            case Literal { Value: var v }:
                if (v.IsNil) Emit(Op.Nil, e.Line, target, 1); else if (v.AsBoolean is { } truth) Emit(truth ? Op.True : Op.False, e.Line, target); else Emit(Op.Constant, e.Line, target, 0, Constant(v));
                break;
            case Dots: Emit(Op.VarArg, e.Line, target, 2); break;
            case FunctionValue f:
            {
                var inner = new Compiler(_whole, this, f.Body); int slot = _inner.Count; _inner.Add(null); _inner[slot] = inner.Function(); Emit(Op.Closure, e.Line, target, 0, slot); break;
            }
            case LocalName { Local: var local }:
                if (local.Owner != _body) Emit(Op.GetOuter, e.Line, target, Outer(local, e.Line)); else if (local.Shared) Emit(Op.GetCell, e.Line, target, local.Register);
                else if (local.Register != target) Emit(Op.Move, e.Line, target, local.Register);
                break;
            case GlobalName g when _whole.Chunk.IsLibrary && _outer is not null: Emit(Op.Constant, e.Line, target, 0, Constant(Library.Find(g.Name, out var native) ? native : throw Fail(e.Line, $"no such function: {g.Name}"))); break;
            case GlobalName g: Emit(Op.GetGlobal, e.Line, target, 0, Constant(ScriptValue.Of(g.Name))); break;
            case Indexed i:
            {
                if (i.Key is Literal { Value: { Kind: ScriptKind.Text } field } && GetFor(i.Target, target, field)) { Remember(0, i.Target); Emit(Op.GetField, e.Line, target, target, Constant(field)); break; }
                int table = Any(i.Target);
                if (i.Key is Literal { Value: { Kind: ScriptKind.Text } name }) { Remember(0, i.Target); Emit(Op.GetField, e.Line, target, table, Constant(name)); }
                else { int key = Any(i.Key); Remember(0, i.Target); Remember(1, i.Key); Emit(Op.GetIndex, e.Line, target, table, key); }
                break;
            }
            case Unary u: { int value = Any(u.Value); Remember(1, u.Value); Emit(u.Op, e.Line, target, value); break; }
            case Binary { Op: <= Op.ShiftRight } b:
            {
                int left = Any(b.Left);
                if (b.Op <= Op.Power && b.Right is Literal { Value: { Kind: ScriptKind.Number } number }) { Remember(1, b.Left); Emit(b.Op - Op.Add + Op.AddK, e.Line, target, left, Constant(number)); break; }
                int right = Any(b.Right); Remember(1, b.Left); Remember(2, b.Right); Emit(b.Op, e.Line, target, left, right); break;
            }
            case Binary:
            {
                var yes = new List<int>(); JumpIf(e, true, yes); Emit(Op.False, e.Line, target); int end = Emit(Op.Jump, e.Line); Land(yes, Here); Emit(Op.True, e.Line, target); Land(end, Here); break;
            }
            case Logic l when l.Left is Binary { Op: > Op.ShiftRight } or Unary { Op: Op.Not }:
            {
                // The left side is true or false and nothing else, so it need not be kept.
                var known = new List<int>(); JumpIf(l.Left, !l.IsAnd, known); To(l.Right, target); int end = Emit(Op.Jump, e.Line);
                Land(known, Here); Emit(l.IsAnd ? Op.False : Op.True, e.Line, target); Land(end, Here); break;
            }
            case Logic l: { To(l.Left, target); int end = Emit(l.IsAnd ? Op.JumpFalse : Op.JumpTrue, e.Line, target); To(l.Right, target); Land(end, Here); break; }
            case Joined j:
            {
                int first = _free; foreach (var part in j.Parts) New(part);
                for (int i = 0; i < j.Parts.Count; i++) Remember(i + 1, j.Parts[i]);
                Emit(Op.Concat, e.Line, target, first, j.Parts.Count); break;
            }
            case First f: To(f.Value, target); break;
            default: Emit(Op.Move, e.Line, target, New(e)); break;
        }
        _free = free; _whole.Depth--;
    }

    /// <summary>Which of the outer variables of this function it is.</summary>
    private int Outer(Local local, int line)
    {
        int known = _outerLocals.IndexOf(local); if (known >= 0) return known;
        var source = local.Owner == _outer!._body ? new OuterSource(true, local.Register) : new(false, _outer.Outer(local, line));
        if (_outerLocals.Count == 255) throw Fail(line, "this function uses too many variables of the functions around it. Put some of them in a table");
        _outerLocals.Add(local); _outerSources.Add(source); return _outerLocals.Count - 1;
    }

    /// <summary>Jumps if the value counts as true (or, if not <paramref name="when"/>, as false), else goes on.</summary>
    private void JumpIf(Expression e, bool when, List<int> jumps)
    {
        Enter(e.Line); int free = _free;
        switch (e)
        {
            case Literal { Value: var v }: if (v.IsTrue == when) jumps.Add(Emit(Op.Jump, e.Line)); break;
            case Unary { Op: Op.Not } u: JumpIf(u.Value, !when, jumps); break;
            case Logic l when l.IsAnd != when: JumpIf(l.Left, when, jumps); JumpIf(l.Right, when, jumps); break;
            case Logic l: { var past = new List<int>(); JumpIf(l.Left, !when, past); JumpIf(l.Right, when, jumps); Land(past, Here); break; }
            case Binary { Op: > Op.ShiftRight } b: jumps.Add(Compare(b, when)); break;
            default: { int value = Any(e); jumps.Add(Emit(when ? Op.JumpTrue : Op.JumpFalse, e.Line, value)); break; }
        }
        _free = free; _whole.Depth--;
    }

    private int Compare(Binary b, bool when)
    {
        Op op = b.Op; Expression left = b.Left, right = b.Right; if (op == Op.JumpNotEqual) { op = Op.JumpEqual; when = !when; }
        bool number = right is Literal { Value: { Kind: ScriptKind.Number } }; byte no = when ? (byte)0 : (byte)1;
        if (left is Literal { Value: { Kind: ScriptKind.Number } } && !number)
        {
            (left, right) = (right, left); number = true;
            op = op switch { Op.JumpLess => Op.JumpMoreK, Op.JumpLessOrSame => Op.JumpMoreOrSameK, Op.JumpMoreK => Op.JumpLess, Op.JumpMoreOrSameK => Op.JumpLessOrSame, _ => op };
        }
        int a = Any(left);
        if (right is Literal known && (number || op == Op.JumpEqual) && Constant(known.Value) is <= ushort.MaxValue and var k)
        {
            Remember(1, left); return Emit(op < Op.JumpEqualK ? op - Op.JumpEqual + Op.JumpEqualK + no : op + no, b.Line, a, k);
        }
        int c = Any(right);
        if (op >= Op.JumpMoreK) { Remember(1, right); Remember(2, left); return Emit(op == Op.JumpMoreK ? Op.JumpLess + no : Op.JumpLessOrSame + no, b.Line, c, a); }
        Remember(1, left); Remember(2, right); return Emit(op + no, b.Line, a, c);
    }

    private static bool IsMany(Expression e) => e is Called or Dots;

    /// <summary>Calls, with the results from the first free register on. <paramref name="wanted"/> -1 is all of them. They are not reserved.</summary>
    private void Call(Called call, int wanted, bool last = false)
    {
        Enter(call.Line); int first = _free; New(call.Function); int count = call.Arguments.Count;
        if (call.Method is not null) { Remember(0, call.Function); Reserve(call.Line); Emit(Op.Method, call.Line, first, first, Constant(ScriptValue.Of(call.Method))); count++; }
        bool open = Pass(call.Arguments); int shift = call.Method is null ? 1 : 2;
        if (call.Method is null) Remember(0, call.Function);
        else if (HasName(call.Function, 0) && _whole.Chunk.Text.IndexOf(call.Method.ToString(), call.Function.End, StringComparison.Ordinal) + call.Method.Length - call.Function.Start is > 0 and <= LongestName and var length)
            _operands.Add(new(Here, 0, (short)length, call.Function.Start));
        for (int i = 0; i < call.Arguments.Count; i++) Remember(i + shift, call.Arguments[i]);
        Emit(last ? Op.TailCall : Op.Call, call.Line, first, open ? 0 : count + 1, wanted + 1); if (last) Emit(Op.Return, call.Line, first, 0); _free = first; _whole.Depth--;
    }

    /// <summary>Puts the values into new registers. True if the last one can be any number of values and all of them are wanted.</summary>
    private bool Pass(List<Expression> values)
    {
        for (int i = 0; i < values.Count; i++)
        {
            if (i < values.Count - 1 || !IsMany(values[i])) { New(values[i]); continue; }
            Many(values[i], -1); return true;
        }
        return false;
    }
    private void Many(Expression e, int wanted) { if (e is Called call) Call(call, wanted); else Emit(Op.VarArg, e.Line, _free, wanted + 1); }

    /// <summary>Puts exactly <paramref name="wanted"/> values into new registers and returns the first.</summary>
    private int Spread(List<Expression> values, int wanted, int line)
    {
        int first = _free;
        for (int i = 0; i < values.Count; i++)
        {
            if (i >= wanted) { int extra = New(values[i]); _free = extra; continue; }
            if (i == values.Count - 1 && IsMany(values[i]) && wanted > i + 1) { Many(values[i], wanted - i); Reserve(line, wanted - i); return first; }
            New(values[i]);
        }
        if (wanted > values.Count) { int missing = wanted - values.Count; Emit(Op.Nil, line, Reserve(line, missing), missing); }
        return first;
    }

    private int NewTable(TableValue table)
    {
        Enter(table.Line); int target = Reserve(table.Line), items = 0, waiting = 0; foreach (var (key, _) in table.Entries) if (key is null) items++;
        Emit(Op.NewTable, table.Line, target, Math.Min(items, ushort.MaxValue), table.Entries.Count - items); int next = 1;
        for (int i = 0; i < table.Entries.Count; i++)
        {
            var (key, value) = table.Entries[i]; int free = _free;
            if (key is Literal { Value: { Kind: ScriptKind.Text } name }) { int v = Any(value); Emit(Op.SetField, value.Line, target, v, Constant(name)); _free = free; }
            else if (key is not null) { int k = Any(key), v = Any(value); Remember(1, key); Emit(Op.SetIndex, key.Line, target, k, v); _free = free; }
            else if (i == table.Entries.Count - 1 && IsMany(value)) { Many(value, -1); Emit(Op.SetList, value.Line, target, 0, next); waiting = 0; _free = target + 1; }
            else
            {
                New(value); if (++waiting < ItemsAtOnce) continue;
                Emit(Op.SetList, value.Line, target, waiting + 1, next); next += waiting; waiting = 0; _free = target + 1;
            }
        }
        if (waiting > 0) Emit(Op.SetList, table.Line, target, waiting + 1, next);
        _free = target + 1; _whole.Depth--; return target;
    }

    // ---- statements

    private void Block(Block block)
    {
        Enter(_body.Line); int free = _free, scope = _scope.Count, labels = _labels.Count, gotos = _gotos.Count;
        foreach (var s in block.Statements) Statement(s, scope, gotos);
        Leave(free, scope, labels, gotos); _whole.Depth--;
    }
    private void Leave(int free, int scope, int labels, int gotos)
    {
        _free = free; _labels.RemoveRange(labels, _labels.Count - labels); EndScope(scope, gotos);
    }
    private void EndScope(int scope, int gotos)
    {
        _scope.RemoveRange(scope, _scope.Count - scope);
        for (int i = gotos; i < _gotos.Count; i++) { var g = _gotos[i]; g.Locals = Math.Min(g.Locals, scope); _gotos[i] = g; }
    }
    /// <summary>The variable's value is in its register already.</summary>
    private void Begin(Local local, int register, int line) { local.Register = register; _scope.Add(local); if (local.Shared) Emit(Op.NewCell, line, register); }

    private void Loop(Action body) { var outer = _breaks; var mine = _breaks = []; body(); _breaks = outer; Land(mine, Here); }

    private void Statement(Statement statement, int blockScope, int blockGotos)
    {
        int line = statement.Line, free = _free;
        switch (statement)
        {
            case CallStatement s: Call(s.Call, 0); break;
            case LocalStatement s:
            {
                int first = Spread(s.Values, s.Locals.Count, line); _free = first + s.Locals.Count;
                for (int i = 0; i < s.Locals.Count; i++) Begin(s.Locals[i], first + i, line);
                return;
            }
            case LocalFunction s:
            {
                int register = Reserve(line); if (s.Local.Shared) Emit(Op.Nil, line, register, 1); Begin(s.Local, register, line);
                if (s.Local.Shared) { int f = New(s.Function); Emit(Op.SetCell, line, register, f); _free = register + 1; } else To(s.Function, register);
                return;
            }
            case Assignment { Targets.Count: 1, Values.Count: 1 } s: Assign(s.Targets[0], s.Values[0], line); break;
            case Assignment s: AssignMany(s, line); break;
            case DoStatement s: Block(s.Body); break;
            case IfStatement s:
            {
                var ends = new List<int>();
                for (int i = 0; i < s.Cases.Count; i++)
                {
                    var no = new List<int>(); JumpIf(s.Cases[i].Condition, false, no); Block(s.Cases[i].Body);
                    if (i < s.Cases.Count - 1 || s.Otherwise is not null) ends.Add(Emit(Op.Jump, line));
                    Land(no, Here);
                }
                if (s.Otherwise is not null) Block(s.Otherwise);
                Land(ends, Here); break;
            }
            case WhileStatement s:
                Loop(() => { int start = Here; var no = new List<int>(); JumpIf(s.Condition, false, no); Block(s.Body); Emit(Op.Jump, line, 0, 0, start); Land(no, Here); }); break;
            case RepeatStatement s:
                Loop(() =>
                {
                    // Like a block, but the condition still sees what was declared inside.
                    int start = Here, scope = _scope.Count, labels = _labels.Count, gotos = _gotos.Count; foreach (var inner in s.Body.Statements) Statement(inner, scope, gotos);
                    var again = new List<int>(); JumpIf(s.Condition, false, again); Land(again, start); Leave(free, scope, labels, gotos);
                });
                break;
            case CountStatement s:
                Loop(() =>
                {
                    int first = New(s.First), scope = _scope.Count, gotos = _gotos.Count; New(s.Last); if (s.Step is not null) New(s.Step); else Emit(Op.Constant, line, Reserve(line), 0, Constant(1));
                    int prepare = Emit(Op.ForPrepare, line, first), start = Here; Begin(s.Variable, Reserve(line), line); Block(s.Body); EndScope(scope, gotos);
                    Emit(Op.ForLoop, line, first, 0, start); Land(prepare, Here);
                });
                break;
            case EachStatement s:
                Loop(() =>
                {
                    int scope = _scope.Count, gotos = _gotos.Count, first = Spread(s.Source, 3, line), jump = Emit(Op.Jump, line), start = Here; Reserve(line, Math.Max(3, s.Variables.Count)); _free = first + 3 + s.Variables.Count;
                    for (int i = 0; i < s.Variables.Count; i++) Begin(s.Variables[i], first + 3 + i, line);
                    Block(s.Body); EndScope(scope, gotos); Land(jump, Here); if (s.Source.Count > 0) Remember(0, s.Source[0]);
                    Emit(Op.ForCall, line, first, s.Variables.Count); Emit(Op.ForNext, line, first, 0, start);
                });
                break;
            case ReturnStatement s: Return(s, line); break;
            case BreakStatement: if (_breaks is null) throw Fail(line, "'break' stands outside of any loop"); _breaks.Add(Emit(Op.Jump, line)); break;
            case GotoStatement s:
            {
                if (_gotos.Count >= MostLabels) throw Fail(line, $"more than {MostLabels} times 'goto' to labels further down");
                int known = _labels.FindIndex(l => l.Name == s.Label); if (known >= 0) Emit(Op.Jump, line, 0, 0, _labels[known].At);
                else _gotos.Add(new() { Label = s.Label, At = Emit(Op.Jump, line), Locals = _scope.Count, Line = line });
                break;
            }
            case LabelStatement s:
            {
                if (_labels.Count >= MostLabels) throw Fail(line, $"more than {MostLabels} labels at once");
                if (_labels.Exists(l => l.Name == s.Name)) throw Fail(line, $"there is already a label '::{s.Name}::' here");
                _labels.Add(new(s.Name, Here)); int seen = s.IsLast ? blockScope : _scope.Count;
                for (int i = _gotos.Count - 1; i >= blockGotos; i--)
                {
                    if (_gotos[i].Label != s.Name) continue;
                    if (_gotos[i].Locals < seen) throw Fail(_gotos[i].Line, $"this 'goto {s.Name}' would jump over the beginning of the variable '{_scope[_gotos[i].Locals].Name}'");
                    Land(_gotos[i].At, Here); _gotos.RemoveAt(i);
                }
                break;
            }
        }
        _free = free;
    }

    private void Assign(Expression target, Expression value, int line)
    {
        if (IsPlain(target, out int register)) { if (value is Logic) Emit(Op.Move, line, register, New(value)); else To(value, register); return; }
        if (target is Indexed i)
        {
            int table = Any(i.Target);
            if (i.Key is Literal { Value: { Kind: ScriptKind.Text } name }) { int v = Any(value); Remember(0, i.Target); Emit(Op.SetField, i.Line, table, v, Constant(name)); }
            else { int key = Any(i.Key), v = Any(value); Remember(0, i.Target); Remember(1, i.Key); Emit(Op.SetIndex, i.Line, table, key, v); }
        }
        else Store(target, Any(value), line);
    }

    /// <summary>Into a variable.</summary>
    private void Store(Expression target, int from, int line)
    {
        if (target is GlobalName g) Emit(Op.SetGlobal, line, from, 0, Constant(ScriptValue.Of(g.Name)));
        else if (target is LocalName { Local: var local })
        {
            if (local.Owner != _body) Emit(Op.SetOuter, line, from, Outer(local, line)); else if (local.Shared) Emit(Op.SetCell, line, local.Register, from); else Emit(Op.Move, line, local.Register, from);
        }
    }

    private void AssignMany(Assignment s, int line)
    {
        // Everything is read before anything is written, also the tables and keys on the left.
        var places = new List<(int Table, int Key)>();
        foreach (var t in s.Targets) places.Add(t is Indexed i ? (New(i.Target), i.Key is Literal { Value.Kind: ScriptKind.Text } ? -1 : New(i.Key)) : default);
        int first = Spread(s.Values, s.Targets.Count, line);
        for (int n = s.Targets.Count - 1; n >= 0; n--)
        {
            if (s.Targets[n] is not Indexed i) { Store(s.Targets[n], first + n, line); continue; }
            Remember(0, i.Target); var (table, key) = places[n];
            if (key < 0) Emit(Op.SetField, i.Line, table, first + n, Constant(((Literal)i.Key).Value)); else { Remember(1, i.Key); Emit(Op.SetIndex, i.Line, table, key, first + n); }
        }
    }

    private void Return(ReturnStatement s, int line)
    {
        if (s.Values.Count == 0) Emit(Op.ReturnNone, line);
        else if (s.Values.Count > 1) { int first = _free; bool open = Pass(s.Values); Emit(Op.Return, line, first, open ? 0 : s.Values.Count + 1); }
        else if (s.Values[0] is Called call) Call(call, -1, last: true);
        else if (s.Values[0] is Dots) { Many(s.Values[0], -1); Emit(Op.Return, line, _free, 0); }
        else Emit(Op.ReturnOne, line, Any(s.Values[0]));
    }
}
