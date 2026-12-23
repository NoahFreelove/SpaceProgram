using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Scripting;

/// <summary>Mod authors read these more than anything else we write. Say what was wrong, call things by the names the author gave them,
/// and if there is an obvious way out, name it.</summary>
public sealed partial class ScriptMachine
{
    private const int LongestTrace = 12, LongestMessage = 2000;

    // ---- where

    /// <summary>The function in Lua that is to blame: <paramref name="level"/> 1 is the running one. Parts of the library are passed over.</summary>
    private static int BlamedFrame(Coroutine co, int level)
    {
        for (int i = co.Depth - 1; i >= 0; i--) if (co.Frames[i].Function is { } f && !f.Code.Chunk.IsLibrary && --level <= 0) return i;
        return -1;
    }
    private static int LineOf(in Frame f) { var lines = f.Function!.Code.Lines; return lines[Math.Clamp(f.Next - 1, 0, lines.Length - 1)]; }

    /// <summary><c>ascent.lua:14: </c>, as Lua puts it before a message.</summary>
    private string Place(Coroutine co, int level)
    {
        if (level <= 0) return "";
        for (var at = co; at is not null; at = at.Resumer)
        {
            int i = BlamedFrame(at, level); if (i >= 0) return $"{at.Frames[i].Function!.Code.Chunk.Name}:{LineOf(at.Frames[i])}: ";
        }
        return "";
    }
    /// <summary>What <c>error</c> was given, with the place before it if it is a text. As in Lua, there is none if it was not a script that called
    /// <c>error</c>: <c>pcall(error, "x")</c> gives exactly "x".</summary>
    private ScriptValue Placed(Coroutine co, in ScriptValue value, int level)
    {
        if (value.Tag is not ScriptString s || level <= 0) return value;
        for (int i = co.Depth - 1; i >= 0; i--)
        {
            ref readonly Frame f = ref co.Frames[i]; if (f.Function is { Code.Chunk.IsLibrary: true }) continue; if (--level > 0) continue;
            if (f.Function is null) return value;
            // Byte by byte: the text may be long, and it need not be UTF-8.
            byte[] place = System.Text.Encoding.UTF8.GetBytes($"{f.Function.Code.Chunk.Name}:{LineOf(f)}: "); Meter.AllocateText(place.Length + s.Length); return ScriptValue.Of(ScriptString.Adopt([.. place, .. s.Bytes]));
        }
        return value;
    }

    private ScriptProblem Describe(ScriptTask task, ScriptError error)
    {
        // Of a long way only the beginning and the end are told: they say which function goes round and round, and who called it first.
        var trace = new List<string>(); var end = new List<(Prototype Code, int Line)>(); string? file = null, source = null; int line = 0, level = Math.Max(1, error.Level), left = 0;
        for (var co = task.Current; co is not null; co = co.Resumer)
        {
            for (int i = co.Depth - 1; i >= 0; i--)
            {
                ref readonly Frame f = ref co.Frames[i]; if (f.Function is null || f.Function.Code.Chunk.IsLibrary) continue;
                int at = LineOf(f); var code = f.Function.Code;
                if (--level == 0) { file = code.Chunk.Name; line = at; source = code.Chunk.Line(at, Meter); }
                if (trace.Count < LongestTrace) { trace.Add(Step(code, at)); continue; }
                end.Add((code, at)); if (end.Count > 3) { end.RemoveAt(0); left++; }
            }
        }
        if (left > 0) trace.Add($"... {Numbers.Grouped(left)} more ...");
        foreach (var (code, at) in end) trace.Add(Step(code, at));
        static string Step(Prototype code, int at) => $"{code.Chunk.Name}, line {at}, in {code.Describe()}";
        string message = error.Message;
        if (error.Value is { } value)
            message = value.Tag is ScriptString s ? s.Beginning(LongestMessage) : value.Tag is Table t && t.Get(ScriptString.Constant("message")).Tag is ScriptString inside ? inside.Beginning(LongestMessage)
                : value.IsNil ? "the script stopped with 'error' and gave no reason" : $"the script stopped with 'error' and gave {value} instead of a text";
        // An error that was caught and passed on has the place where it happened before it. That is the one worth showing.
        Chunk? blamed = null; while (PlaceIn(message, out int length) is { } before) (blamed, line, message) = (before.File, before.Line, message[length..]);
        if (blamed is not null) (file, source) = (blamed.Name, blamed.Line(line, Meter));
        return new(error.Kind, message, file, line, source, trace);
    }

    /// <summary>Reads <c>ascent.lua:14: </c> at the start of a message, if there is a file of that name.</summary>
    private (Chunk File, int Line)? PlaceIn(string message, out int length)
    {
        length = 0;
        foreach (var chunk in _chunks)
        {
            int at = chunk.Name.Length; if (message.Length <= at + 1 || message[at] != ':' || !message.StartsWith(chunk.Name, StringComparison.Ordinal)) continue;
            int end = message.IndexOf(": ", at + 1, StringComparison.Ordinal); if (end < 0 || end > at + 10 || !int.TryParse(message.AsSpan(at + 1, end - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int line)) continue;
            length = end + 2; return (chunk, line);
        }
        return null;
    }

    // ---- what

    /// <summary>What the script calls an operand of the instruction that is running, in quotation marks, or null.</summary>
    private static string? Named(Coroutine co, int operand)
    {
        if (co.Depth == 0) return null;
        ref readonly Frame f = ref co.Frames[co.Depth - 1]; return f.Function?.Code.NameOf(f.Next - 1, operand) is { } name ? $"'{name}'" : null;
    }
    private static string A(in ScriptValue v) => v.Kind switch
    {
        ScriptKind.Nil => "nil", ScriptKind.Boolean => v.IsTrue ? "true" : "false", ScriptKind.Number => "a number", ScriptKind.Text => $"the text {v}",
        ScriptKind.Table => "a table", ScriptKind.Function => "a function", _ => "a coroutine"
    };
    private static string Is(Coroutine co, int operand, in ScriptValue v) => Named(co, operand) is { } name ? $"{name} is {A(v)}" : $"this value is {A(v)}";

    private ScriptError CannotIndex(Coroutine co, in ScriptValue target, in ScriptValue key, bool writing)
    {
        string field = key.Tag is ScriptString s ? $"field '{s.Beginning(40)}'" : $"entry {key}";
        return new($"{Is(co, 0, target)}, so it has no {field} to {(writing ? "write to" : "read")}{Suggestion(co, 0, target)}");
    }

    private ScriptError CannotCall(Coroutine co, int slot, in ScriptValue callee)
    {
        // Only the instruction that calls has names for what it calls; a function in C# that was handed something has not.
        ref readonly Frame f = ref co.Frames[Math.Max(0, co.Depth - 1)]; bool direct = co.Depth > 0 && f.Function is not null && f.Function.Code.Code[Math.Clamp(f.Next - 1, 0, f.Function.Code.Code.Length - 1)] is var i
            && (i.Op is Op.Call or Op.TailCall && slot == f.Base + i.A || i.Op == Op.ForCall);
        if (direct && f.Function!.Code.Code[f.Next - 1].Op == Op.ForCall)
            return new($"{Is(co, 0, callee)}, and 'for ... in' cannot go through that{(callee.Tag is Table ? ". Write pairs(...) or ipairs(...) around it" : "")}");
        return new($"{(direct ? Is(co, 0, callee) : $"this value is {A(callee)}")}, so it cannot be called{(direct ? Suggestion(co, 0, callee) : "")}");
    }

    private static string Sign(Op op) => op switch
    {
        Op.Add => "+", Op.Subtract or Op.Negate => "-", Op.Multiply => "*", Op.Divide => "/", Op.FloorDivide => "//", Op.Modulo => "%", Op.Power => "^", Op.Length => "#",
        Op.BitAnd => "&", Op.BitOr => "|", Op.BitXor or Op.BitNot => "~", Op.ShiftLeft => "<<", _ => ">>"
    };

    private ScriptError CannotCalculate(Coroutine co, Op op, in ScriptValue a, in ScriptValue b)
    {
        bool bits = op is >= Op.BitAnd and <= Op.ShiftRight or Op.BitNot; bool Suits(in ScriptValue v) => bits ? v.AsWhole is not null : Numbers.Coerce(v, out _, Meter);
        bool second = op is not (Op.Negate or Op.BitNot or Op.Length) && Suits(a); var wrong = second ? b : a; int operand = second ? 2 : 1;
        if (op == Op.Length) return new($"{Is(co, 1, a)}, and only texts and tables have a length ('#'){Suggestion(co, 1, a)}");
        if (wrong.AsNumber is not null) return new($"{Named(co, operand) ?? "this value"} is {wrong}, and '{Sign(op)}' needs whole numbers");
        return new($"{Is(co, operand, wrong)}, so it cannot be used with '{Sign(op)}'{(bits && Numbers.Coerce(wrong, out _, Meter) ? ". Use tonumber(...)" : Suggestion(co, operand, wrong))}");
    }

    private ScriptError CannotJoin(Coroutine co, in ScriptValue wrong, int operand) =>
        new($"{Is(co, operand, wrong)}, so it cannot be joined to a text with '..'{(wrong.IsNil ? Suggestion(co, operand, wrong) : ". Use tostring(...)")}");

    private ScriptError CannotCompare(Coroutine co, in ScriptValue a, in ScriptValue b)
    {
        // The compiler turns some comparisons round, so which operand is which is looked up by the value.
        bool number = a.AsNumber is not null || b.AsNumber is not null, text = a.Tag is ScriptString || b.Tag is ScriptString;
        if (number && text)
        {
            bool first = a.Tag is ScriptString; string? name = Named(co, first ? 1 : 2) ?? Named(co, 1); var words = first ? a : b;
            return new($"{name ?? "one of these"} is the text {words}, and a text cannot be compared with a number. Use tonumber(...)");
        }
        bool wrongIsFirst = a.AsNumber is null && a.Tag is not ScriptString; var wrong = wrongIsFirst ? a : b; int operand = wrongIsFirst ? 1 : 2;
        if (!wrongIsFirst && Named(co, 2) is null) operand = 1;
        var other = wrongIsFirst ? b : a; return new($"{Is(co, operand, wrong)}, so it cannot be compared with {(other.AsNumber is not null ? "a number" : A(other))}{Suggestion(co, operand, wrong)}");
    }

    internal ScriptError Bad(Native native, int argument, string wanted, in ScriptValue got, bool given)
    {
        var co = _running?.Current; string? name = null;
        if (co is { Depth: > 0 } && !_throughHandler && co.Frames[co.Depth - 1] is { Function: { } f } frame && f.Code.Code[Math.Clamp(frame.Next - 1, 0, f.Code.Code.Length - 1)].Op is Op.Call or Op.TailCall) name = Named(co, argument);
        return new($"{native.Name} needs {wanted} as argument {argument}, but {(name is not null ? $"{name} is {Shown(got)}" : given ? $"got {Shown(got)}" : "there is none")}{(got.IsNil && co is not null && name is not null ? Suggestion(co, argument, got) : "")}");
    }

    private void CheckArguments(Native native)
    {
        if (native.Parameters is not { } parameters) return;
        for (int i = 0; i < parameters.Length; i++)
        {
            var value = Call[i]; if (parameters[i].Reject(value) is not { } wanted) continue;
            string? name = Named(_running!.Current!, i + 1);
            throw new ScriptError($"{native.Name}: '{parameters[i].Name}' should be {wanted}, but {(name is null ? i < Call.Count ? $"got {Shown(value)}" : "nothing was given for it" : $"{name} is {Shown(value)}")}");
        }
    }
    private static string Shown(in ScriptValue v) => v.Kind == ScriptKind.Number ? v.ToString() : A(v);

    // ---- did you mean

    /// <summary>For a nil that has a name: something of nearly that name that is not nil.</summary>
    private string Suggestion(Coroutine co, int operand, in ScriptValue value)
    {
        // Not for errors that the script catches itself: it could make thousands of them, and this is slow.
        if (!value.IsNil || co.Depth == 0 || IsCaught(co) || Named(co, operand) is not { } quoted) return "";
        string[] path = quoted[1..^1].Replace(':', '.').Split('.'); var table = Globals;
        for (int i = 0; i < path.Length; i++)
        {
            var found = table.Get(ScriptString.Constant(path[i].Trim())); if (found.Tag is Table inner && i < path.Length - 1) { table = inner; continue; }
            if (!found.IsNil || i < path.Length - 1 && i > 0) return "";
            if (i == 0 && path[0] is "null" or "None" or "undefined" or "NULL") return $". Lua's word for nothing is 'nil'";
            string? best = null; int nearest = path[i].Length > 4 ? 3 : 2;
            for (int n = 0; n < Math.Min(table.Used, 500); n++)
            {
                if (table.Nodes[n].Key.Tag is not ScriptString { Length: < 40 } key || table.Nodes[n].Value.IsNil) continue;
                Meter.Charge(path[i].Length * key.Length >> 3); int d = Distance(path[i], key.ToString(), nearest); if (d < nearest) { nearest = d; best = key.ToString(); }
            }
            if (best is null) return "";
            path[i] = best; return $". Did you mean '{string.Join('.', path, 0, i + 1)}'?";
        }
        return "";
    }

    /// <summary>How many letters to add, leave out or change to get from one word to the other.</summary>
    private static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) >= limit || a.Length > 40) return limit;
        Span<int> row = stackalloc int[b.Length + 1]; for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0]; row[0] = i;
            for (int j = 1; j <= b.Length; j++) { int above = row[j]; row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, corner + (char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1)); corner = above; }
        }
        return row[b.Length];
    }
}
