using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Tests;

/// <summary>Writes random programs that are correct Lua, always end, and print what they find on the way. Now and then a step fails, which is part of
/// the exercise. No table gets a gap, because its length is anybody's guess then. No program depends on the order of <c>pairs</c> or on anything else that Lua leaves open, so Lua itself can run them too.</summary>
internal sealed class ScriptPrograms
{
    private enum Kind { Number, Text, Table, Function, Any }
    private readonly Random _random; private readonly StringBuilder _text = new(); private readonly List<(string Name, Kind Kind)> _names = []; private int _made, _indent, _left; private bool _varArg, _inLoop, _inFunction, _yields;

    private const string Start = """
        local fuel, lines = 150, 0
        local function burn() fuel = fuel - 1 if fuel < 0 then error("fuel", 0) end end
        local function show(v)
          if type(v) == "table" then return "T" .. (getmetatable(v) and "m" or "") .. #v elseif type(v) == "function" then return "F" elseif type(v) == "thread" then return "C" elseif v ~= v then return "nan" end
          v = tostring(v) if #v > 60 then v = #v .. v:sub(1, 20) end return v
        end
        local function out(...) lines = lines + 1 if lines > 200 then return end local r = {...} for i = 1, select("#", ...) do r[i] = show(r[i]) end print(table.concat(r, " ")) end
        local meta = {} meta.__index = function(t, k) burn() if type(k) == "number" then return nil end return k end meta.__add = function(a, b) return 5 end meta.__sub = function(a, b) burn() return b, a end meta.__concat = function(a, b) return "cat" end
        meta.__lt = function(a, b) return true end meta.__le = function(a, b) return nil end meta.__eq = function(a, b) return 1 end meta.__call = function(self, a, b, ...) burn() return b, a, ... end meta.__unm = function(a) return a end
        meta.__newindex = function(t, k, v) rawset(t, k, v) end meta.__len = function() return 2 end meta.__mul = function(a, b) return coroutine.isyieldable() and coroutine.yield(1) or 3 end
        local function check(f, ...) local r = table.pack(pcall(f, ...)) if r[1] then out("ok", table.unpack(r, 2, r.n)) return r[2] else out("ERR") return 0 end end
        local function text(v) if type(v) == "string" or type(v) == "number" and v == v then return v end return show(v) end

        """;

    private ScriptPrograms(int seed) => _random = new(seed);
    internal static string Make(int seed, int size = 60)
    {
        var p = new ScriptPrograms(seed) { _left = size }; p._text.Append(Start);
        while (p._left > 0) { p.Line("check(function(...)"); p._indent++; p._varArg = p._inFunction = true; int scope = p._names.Count; for (int i = 0; i < 8; i++) p.Statement(); p._names.RemoveRange(scope, p._names.Count - scope); p._indent--; p.Line("end, 1, nil, 'x')"); }
        return p._text.ToString();
    }

    private bool Chance(int percent) => _random.Next(100) < percent;
    private string Pick(params ReadOnlySpan<string> from) => from[_random.Next(from.Length)];
    private void Line(string line) => _text.Append(' ', _indent * 2).Append(line).Append('\n');
    private string New() => "v" + _made++;
    private void Declare(string name, Kind kind) => _names.Add((name, kind));
    /// <summary>A variable that should hold this kind of thing, or null.</summary>
    private string? Known(Kind kind)
    {
        if (Chance(1)) return Pick("g1", "g2");
        int start = _random.Next(_names.Count + 1); for (int i = 0; i < _names.Count; i++) { var (name, known) = _names[(start + i) % _names.Count]; if (known == kind || kind == Kind.Any) return name; }
        return null;
    }
    private Kind Some() => (Kind)_random.Next(5);

    private void Body(int most, bool returns = false)
    {
        int scope = _names.Count, count = _random.Next(1, most + 1);
        for (int i = 0; i < count; i++) Statement();
        if (returns || _inFunction && Chance(10)) Line("return " + Several(3)); else if (_inLoop && Chance(12)) Line("break");
        _names.RemoveRange(scope, _names.Count - scope);
    }
    private void Block(string first, string last, int most = 4) { Line(first); _indent++; Body(most); _indent--; Line(last); }
    private void Local(Kind kind, string value) { string name = New(); Line($"local {name} = {value}"); Declare(name, kind); }

    private void Statement()
    {
        if (--_left < 0 || _indent > 9) { Line($"out({Several(2)})"); return; }
        switch (_random.Next(28))
        {
            case 0 or 1 or 2 or 3: { var kind = Some(); Local(kind, Value(kind, 2)); break; }
            case 4: { string a = New(), b = New(), c = New(); Line($"local {a}, {b}, {c} = {Several(4)}"); Declare(a, Kind.Any); Declare(b, Kind.Any); Declare(c, Kind.Any); break; }
            case 5 or 6 or 7: { var kind = Some(); if (Known(kind) is { } name) Line($"{name} = {Value(kind, 2)}"); break; }
            case 8: { if (Known(Kind.Number) is { } a && Known(Kind.Text) is { } b) Line($"{a}, {b} = {Value(Kind.Number, 1)}, {Value(Kind.Text, 1)}{(Chance(20) ? ", " + Value(Kind.Any, 1) : "")}"); break; }
            case 9 or 10 or 11: { if (Known(Kind.Table) is { } t) Line($"{t}{Pick(".x", ".y", $"[- {Value(Kind.Number, 0)}]", $"[#{t} + 1]", $"[{Value(Kind.Text, 1)}]")} = {Value(Some(), 2)}"); break; }
            case 12 or 13: Line($"out({Several(4)})"); break;
            case 14: Block($"if {Value(Kind.Any, 2)} then", "end"); break;
            case 15: Line($"if {Value(Kind.Any, 2)} then"); _indent++; Body(3); _indent--; Line($"elseif {Value(Kind.Any, 1)} then"); _indent++; Body(3); _indent--; Block("else", "end", 3); break;
            case 16: Loop(n => $"for {n} = {_random.Next(-2, 4)}, {_random.Next(-2, 6)}{Pick("", "", ", 1", ", -1", ", 2", ", 0.5")} do", "end", Kind.Number); break;
            case 17: { string value = New(); Loop(n => $"for {n}, {value} in ipairs({Value(Kind.Table, 1)}) do", "end", Kind.Number, value); break; }
            case 18: { string n = New(); Line($"local {n} = {_random.Next(1, 5)}"); Loop(_ => $"while {n} > 0 do {n} = {n} - 1", "end"); break; }
            case 19: { string n = New(); Line($"local {n} = 0"); Loop(_ => $"repeat {n} = {n} + 1", $"until {n} > {_random.Next(4)}"); break; }
            case 20: Block("do", "end"); break;
            case 21 or 22: { string f = New(); bool own = Chance(50); if (own) Declare(f, Kind.Function); Function(own ? $"local function {f}" : $"local {f} = function", ""); if (!own) Declare(f, Kind.Function); break; }
            case 23: { string n = New(); Function($"local {n} = check(function", $", {Several(2)})"); Declare(n, Kind.Any); break; }
            case 24:
            {
                string co = New(), v = New(); Function($"local {co} = coroutine.wrap(function", ")", true); Declare(co, Kind.Function); Loop(n => $"for {n}, {v} in {co}, {Value(Kind.Number, 0)} do", "end", Kind.Any, v); break;
            }
            case 25: // out of the middle of a loop's body to its end; a 'goto' may not jump over a local, so that is in a block
            {
                string label = New(), n = New(); Line($"for {n} = 1, 3 do"); _indent++; Line("do"); _indent++; var before = (_inLoop, _inFunction); _inLoop = _inFunction = false; int scope = _names.Count; Declare(n, Kind.Number); Body(2);
                Line($"if {n} == {_random.Next(1, 4)} then goto {label} end"); Body(2); _names.RemoveRange(scope, _names.Count - scope); (_inLoop, _inFunction) = before; _indent--; Line("end"); Line($"::{label}::"); _indent--; Line("end"); break;
            }
            case 26: { if (Known(Kind.Table) is { } t) Line(Pick($"table.insert({t}, {Value(Some(), 1)})", $"out(table.remove({t}))", $"out(#{t}, table.unpack({t}, 1, 3))", $"table.insert({t}, 1, {Value(Kind.Number, 1)})", $"if not getmetatable({t}) then check(table.sort, {t}, function(a, b) return tostring(text(a)) < tostring(text(b)) end) end", $"setmetatable({t}, meta)", $"setmetatable({t}, nil)")); break; }
            default: { if (Known(Kind.Function) is { } f) Line(Chance(30) ? $"{f}({Several(3)})" : $"{Pick("out", "check")}({f}({Several(3)}))"); else Line($"out({Value(Kind.Any, 3)})"); break; }
        }
    }
    private void Loop(Func<string, string> first, string last, Kind? kind = null, string? second = null)
    {
        string name = New(); int scope = _names.Count; bool inLoop = _inLoop; if (kind is { } known) Declare(name, known); if (second is not null) Declare(second, Kind.Any);
        string head = first(name); _inLoop = true; Line((_text.Length > 0 && head[^1] == ' ' ? head.TrimEnd() : head) + " burn()"); _indent++; Body(3); _indent--; Line(last); _inLoop = inLoop; _names.RemoveRange(scope, _names.Count - scope);
    }
    private void Function(string first, string last, bool yields = false)
    {
        int scope = _names.Count; var before = (_inLoop, _inFunction, _varArg, _yields); _varArg = Chance(40); (_inLoop, _inFunction, _yields) = (false, true, yields); string a = New(), b = New(); Kind one = Chance(70) ? Kind.Any : Kind.Number;
        Declare(a, one); Declare(b, Kind.Any); Line($"{first}({a}, {b}{(_varArg ? ", ..." : "")}) burn(){(one == Kind.Number ? $" {a} = tonumber({a}) or 1" : "")}"); _indent++;
        if (yields) { Line($"out(coroutine.yield({Several(2)}))"); } Body(4, true); _indent--; Line("end" + last);
        (_inLoop, _inFunction, _varArg, _yields) = before; _names.RemoveRange(scope, _names.Count - scope);
    }

    private string Several(int most)
    {
        int n = _random.Next(1, most + 1); var parts = new string[n]; for (int i = 0; i < n; i++) parts[i] = Value(Some(), 2);
        if (Chance(15)) parts[^1] = _varArg ? "..." : Known(Kind.Function) is { } f ? $"{f}({Value(Kind.Any, 1)})" : "nil"; return string.Join(", ", parts);
    }

    private string Value(Kind kind, int depth)
    {
        if (Chance(1)) kind = Some();
        if (Chance(depth <= 0 ? 80 : 30) && Known(kind) is { } name) return name;
        string N(int d = 1) => Value(Kind.Number, depth - d); string T() => Value(Kind.Text, depth - 1); string A() => Value(Kind.Any, depth - 1);
        switch (kind)
        {
            case Kind.Number:
                if (depth <= 0) return Pick(_random.Next(10).ToString(), _random.Next(10).ToString(), "0.5", "2.0", "(-1.5)", "(-1)", "1e3", "3", "math.maxinteger", "1e300");
                return _random.Next(14) switch
                {
                    < 5 => $"({N()} {Pick("+", "-", "*", "+", "-", "/", "//", "%")} {N()})", 5 => $"{N()} {Pick("+", "-", "*")} {N()} {Pick("+", "-", "*")} {N()}", 6 => $"(- {N()})", 7 => $"#{Value(Chance(50) ? Kind.Text : Kind.Table, depth - 1)}",
                    8 => $"(math.floor({N()} % 100) {Pick("&", "|", "~", "<<", ">>")} {_random.Next(9)})", 9 => $"math.max({N()} + 0, {N()} * 1)", 10 => $"(tonumber({A()}) or {_random.Next(9)})", 11 => $"select('#', {Several(2)})", 12 => $"({A()} == {A()} and {N()} or {N()})", _ => $"math.floor({N()})"
                };
            case Kind.Text:
                if (depth <= 0) return Pick("'s'", "'10'", "\"x\"", "''", "'hello'");
                return _random.Next(9) switch
                {
                    0 or 1 => $"({T()} .. {T()})", 2 => $"(text({A()}) .. {N()} .. {T()})", 3 => $"tostring({N()} % 7)", 4 => $"({T()}):sub({_random.Next(-3, 4)}, {_random.Next(-3, 4)})", 5 => $"({T()}):rep({_random.Next(4)})",
                    6 => $"(({T()}):gsub('%w', {Pick("'%0.'", "string.upper", "{x = 'y'}", "function(c) burn() if c == 'x' then return 'zz' end end")}))", 7 => $"type({A()})", _ => $"({T()} < {T()} and {T()} or {T()})"
                };
            case Kind.Table: return Chance(30) ? $"setmetatable({Table(depth)}, meta)" : Table(depth);
            case Kind.Function:
            {
                if (depth <= 0) return Pick("show", "type", "select", "tostring", "text"); if (Chance(20)) return "setmetatable({}, meta)";
                bool varArg = _varArg, yields = _yields; _varArg = Chance(30); _yields = false; string p = New(); Declare(p, Kind.Any); string value = $"function({p}{(_varArg ? ", ..." : "")}) burn() return {Value(Some(), depth - 1)}, {p} end"; _names.RemoveAt(_names.Count - 1); _varArg = varArg; _yields = yields; return value;
            }
            default:
                if (depth <= 0) return Pick("nil", "true", "false", "7", "'any'");
                switch (_random.Next(12))
                {
                    case 0 or 1: return $"({N()} {Pick("==", "~=", "<", "<=", ">", ">=")} {N()})";
                    case 2: return $"({T()} {Pick("==", "~=", "<", "<=", ">", ">=")} {T()})";
                    case 3 or 4: return $"({A()} {Pick("and", "or")} {A()})";
                    case 5: return $"(not {A()})";
                    case 6: return $"({A()} {Pick("==", "~=")} {A()})";
                    case 7: return Known(Kind.Table) is { } t ? t + Pick(".x", ".y", "[1]", $"[{N()}]") : "nil";
                    case 8 or 9: return Known(Kind.Function) is { } f ? Chance(50) ? $"{f}({Several(3)})" : $"({f}({Several(2)}))" : _yields ? $"coroutine.yield({A()})" : "true";
                    case 10: return _yields ? $"coroutine.yield({Several(2)})" : $"select({_random.Next(1, 4)}, {Several(3)})";
                    default: return $"(pcall({Value(Kind.Function, 0)}, {A()}))";
                }
        }
    }
    private string Table(int depth)
    {
        var parts = new List<string>(); for (int i = _random.Next(5); i > 0; i--) parts.Add(Chance(60) ? $"({Value(Some(), depth - 1)} or 0)" : Chance(50) ? $"{Pick("x", "y", "n")} = {Value(Some(), depth - 1)}" : $"[{_random.Next(-3, 1)}] = {Value(Some(), 0)}");
        if (Chance(20)) parts.Add("select(2, 1, 2, 3)"); return "{" + string.Join(", ", parts) + "}";
    }
}
