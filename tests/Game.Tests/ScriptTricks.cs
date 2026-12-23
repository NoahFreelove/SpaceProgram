using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Game.Tests;

/// <summary>Everything we could think of that a script might do to hang the game, fill its memory or bring it down.</summary>
internal static class ScriptTricks
{
    /// <summary>Programs that try it while they run. Most of them never end by themselves.</summary>
    internal static readonly (string Name, string Text)[] Programs =
    [
        // Going on for ever, and refusing to be stopped.
        ("an endless loop", "while true do end"),
        ("a loop that catches its end", "while true do pcall(function() while true do end end) end"),
        ("a loop that catches it in a handler", "local function again() while true do end end while true do xpcall(again, again) end"),
        ("a loop that catches it in a coroutine", "while true do local co = coroutine.create(function() while true do end end) coroutine.resume(co) end"),
        ("goto in circles", "::a:: goto a"),
        ("functions that call each other for ever", "local a, b function a() return b() end function b() return a() end a()"),
        ("endless recursion, caught again and again", "local function f() return 1 + f() end while true do pcall(f) end"),
        ("a handler that fails", "local function bad() error(bad) end while true do xpcall(bad, bad) end"),
        ("an iterator that never ends", "for i in function() return 1 end do end"),
        ("a list that grows while it is gone through", "local t = {1} for i in ipairs(t) do t[i + 1] = i end"),
        ("errors for ever", "while true do pcall(error, {}) end"),
        ("mistakes in calls for ever", "while true do pcall(string.rep) pcall(nil) pcall(undefined_name, 1) end"),
        ("errors that need the names of many things", "for i = 1, 600 do _G[('a_rather_long_name_'):rep(2) .. i] = 1 end while true do pcall(function() return a_rather_long_name_a_rather_long_nam.x end) end"),
        ("errors from deep down", "local function f(n) if n == 0 then error('x') end return 1 + f(n - 1) end while true do pcall(f, 1500) end"),
        // Texts.
        ("a text that doubles", "local s = 'x' while true do s = s .. s end"),
        ("a text that doubles, caught", "while true do local s = 'x' pcall(function() while true do s = s .. s end end) end"),
        ("string.rep, a thousand million times", "while true do pcall(string.rep, 'x', 1000000000) pcall(string.rep, 'x', math.maxinteger) pcall(string.rep, 'ab', 1 << 62, 'cd') end"),
        ("string.rep of a long text", "local s = ('x'):rep(500000) while true do s:rep(1) end"),
        ("many long texts at once", "local t = {} while true do t[#t + 1] = ('x'):rep(400000 + #t) end"),
        ("long texts thrown away", "local s = ('x'):rep(500000) while true do local a = s .. 'y' end"),
        ("one letter more each time", "local s = '' while true do s = s .. 'x' end"),
        ("long texts changed", "local s = ('x'):rep(500000) while true do s:upper() s:lower() s:reverse() end"),
        ("long texts cut up", "local s = ('x'):rep(500000) while true do s:sub(2) end"),
        ("long texts compared", "local a, b = ('x'):rep(500000) .. 'a', ('x'):rep(500000) .. 'b' while true do local c = a < b, a == b end"),
        ("long texts as keys", "local s, t = ('x'):rep(500000), {} while true do t[s .. 'a'] = 1 end"),
        ("long texts as numbers", "local s = ('1'):rep(500000) while true do tonumber(s) tonumber('0x' .. s:sub(1, 400000)) tonumber(s, 7) end"),
        ("bytes of a long text", "local s = ('x'):rep(40000) while true do string.char(s:byte(1, -1)) end"),
        ("a needle that nearly fits everywhere", "local s = ('a'):rep(400000) local n = ('a'):rep(100000) .. 'b' while true do pcall(string.find, s, n, 1, true) end"),
        ("another needle", "local s = ('ab'):rep(200000) local n = ('ab'):rep(16) while true do s:find(n .. 'c', 1, true) end"),
        ("long lines printed", "local s = ('x'):rep(500000) while true do print(s) end"),
        ("many short lines printed", "while true do print() end"),
        ("characters counted", "local s = ('é'):rep(250000) while true do utf8.len(s) utf8.offset(s, -1, 1) utf8.offset(s, 200000) end"),
        ("characters that never end", "local s = 'a' .. ('\\x80'):rep(500000) local f = utf8.codes(s) while true do pcall(f, s, 1) pcall(utf8.offset, s, 2) pcall(utf8.codepoint, s, 1, -1) end"),
        // Patterns.
        ("a pattern with many stars", "local s = ('a'):rep(500) while true do pcall(string.find, s, ('a*'):rep(30) .. 'b') end"),
        ("a pattern with many dots and stars", "local s = ('x'):rep(400000) while true do pcall(string.match, s, '.-.-.-.-.-y') end"),
        ("a pattern with captures and stars", "local s = ('ab'):rep(5000) while true do pcall(string.match, s, '(.*)(.*)(.*)(.*)%1%2%3%4x') end"),
        ("a pattern with many brackets", "local s = ('('):rep(20000) while true do pcall(string.find, s, '%b()') end"),
        ("a pattern as deep as it goes", "while true do pcall(string.find, ('a'):rep(1000), ('a?'):rep(1000)) pcall(string.find, 'x', ('()'):rep(40)) pcall(string.find, 'x', ('('):rep(300)) end"),
        ("a pattern with a long set", "local s, p = ('x'):rep(20000), '[' .. ('a'):rep(100000) .. ']' while true do pcall(string.find, s, p) end"),
        ("a pattern with many long sets", "local s, p = ('x'):rep(20000), ('[' .. ('a'):rep(1000) .. ']-'):rep(100) while true do pcall(string.find, s, p .. 'y') end"),
        ("a pattern with a frontier", "local s = ('x'):rep(100000) while true do pcall(string.find, s, '%f[%d]') end"),
        ("a pattern that repeats a long capture", "local s = ('a'):rep(200000) while true do pcall(string.find, s, '^(' .. ('a'):rep(50) .. 'a*)%1b') end"),
        ("gsub that grows", "local s = ('x'):rep(700) while true do local r = s for i = 1, 5 do r = r:gsub('.', s) end end"),
        ("gsub that grows, caught", "local s = ('x'):rep(700) while true do pcall(function() local r = s for i = 1, 5 do r = r:gsub('.', s) end end) end"),
        ("gsub with captures that grow", "local s = ('x'):rep(700) while true do pcall(string.gsub, s, '^(.*)$', ('%1'):rep(2000)) pcall(string.gsub, s, '(.*)', '%1%1') end"),
        ("gsub of nothing", "local s = ('x'):rep(100000) while true do s:gsub('', '') s:gsub('y', 'z') s:gsub('x', '%0') end"),
        ("gsub that calls", "local s = ('x'):rep(100000) while true do s:gsub('.', function() end) s:gsub('.', {x = 'yy'}) end"),
        ("gsub inside gsub", "local function f(s) return (s:gsub('.', f)) end while true do pcall(f, 'abc') end"),
        ("gmatch without end", "for a in ('x'):rep(100000):gmatch('.-') do for b in ('x'):rep(1000):gmatch('()') do end end"),
        // string.format.
        ("format with great widths", "while true do pcall(string.format, '%99999d', 1) pcall(string.format, '%99.99f', 1e308) pcall(string.format, '%.99e', 1e-308) pcall(string.format, '%.100f', 1) end"),
        ("format of small numbers", "while true do local s = ('%.99f%.99f%.99f%.99f%.99g'):format(5e-324, 1e-300, 1e300, 1 / 3, 5e-324) end"),
        ("format with many places", "local f = ('%99d'):rep(5000) local t = {} for i = 1, 5000 do t[i] = i end while true do f:format(table.unpack(t)) end"),
        ("format of long texts", "local s = ('\\0'):rep(100000) while true do pcall(string.format, '%q', s) pcall(string.format, '%s%s%s%s%s%s', s, s, s, s, s, s) end"),
        ("numbers written out", "while true do local s = 1.1 .. 2.2 .. 3.3e-300 .. 4.4e300 .. math.pi end"),
        // Tables.
        ("a table that grows for ever", "local t = {} while true do t[#t + 1] = 1 end"),
        ("a table of tables that grows for ever", "local t = {} while true do t = {t} end"),
        ("tables thrown away", "while true do local t = {1, 2, 3, x = 1} end"),
        ("functions that grow for ever", "local f while true do local g = f f = function() return g end end"),
        ("many keys", "local t, i = {}, 0 while true do i = i + 1 t['k' .. i] = i end"),
        ("keys that are far apart", "local t = {} for i = 0, 62 do t[1 << i] = i t[-(1 << i)] = i t[2.0 ^ (i * 16)] = i t[i + 0.5] = i end while true do pcall(function() t[0 / 0] = 1 end) t[math.maxinteger] = #t t[math.mininteger] = 1 t[math.huge] = 1 t[-0.0] = 2 end"),
        ("numbers that collide", "local t = {} while true do for i = 1, 30000 do t[i * -1018231460777725123] = i end end"),
        ("inserting at the front", "local t = {} for i = 1, 20000 do t[i] = i end while true do table.insert(t, 1, 0) table.remove(t, 1) end"),
        ("a list with a great gap", "local t = {} for i = 1, 100000 do t[i] = i end for i = 1, 99999 do t[i] = nil end while true do next(t) for k in pairs(t) do end end"),
        ("a table full of what was", "local t = {} for i = 1, 60000 do t['k' .. i] = i end for k in pairs(t) do t[k] = nil end while true do next(t) end"),
        ("a list that shrinks at once", "while true do local t = {} for i = 1, 1000 do t[i] = i end for i = 1, 999 do t[i] = nil end t[1000] = nil end"),
        ("unpacking what is not there", "while true do pcall(table.unpack, {}, 1, 1e8) pcall(table.unpack, {}, math.mininteger, math.maxinteger) pcall(table.unpack, {}, 1, 40000) end"),
        ("packing and unpacking", "local t = {} for i = 1, 40000 do t[i] = i end while true do table.pack(table.unpack(t)) local u = {table.unpack(t)} select('#', table.unpack(t)) select(-1, table.unpack(t)) end"),
        ("concat of much", "local t = {} for i = 1, 200 do t[i] = ('x'):rep(3000) end while true do pcall(table.concat, t) pcall(table.concat, t, ('y'):rep(3000)) pcall(table.concat, {}, 'x', 1, 1 << 60) pcall(table.concat, setmetatable({}, {__index = function() return 'x' end}), '', 1, 1 << 60) end"),
        ("moving much", "while true do pcall(table.move, {}, 1, 1 << 60, 2) end"),
        ("sorting without sense", "local t = {} for i = 1, 5000 do t[i] = i end while true do table.sort(t, function() return true end) table.sort(t, function(a, b) return math.random() < 0.5 end) end"),
        ("sorting much", "local t = {} for i = 1, 10000 do t[i] = -i end while true do table.sort(t) end"),
        ("sorting long texts", "local t = {} for i = 1, 15 do t[i] = ('x'):rep(400000) .. i end while true do table.sort(t) end"),
        ("sorting what changes", "local t = {3, 2, 1, 5, 4} while true do pcall(table.sort, t, function(a, b) t[#t + 1] = 1 return a < b end) end"),
        ("sorting inside sorting", "local function f() table.sort({2, 1}, f) end while true do pcall(f) end"),
        // Metatables.
        ("an __index that leads to itself", "local t = {} setmetatable(t, {__index = t, __newindex = t}) while true do pcall(function() return t.x end) pcall(function() t.x = 1 end) end"),
        ("a long chain of __index", "local t = {} for i = 1, 5000 do t = setmetatable({}, {__index = t}) end while true do pcall(function() return t.x end) end"),
        ("metamethods that call themselves", "local m = {} m.__index = function(t, k) return t[k] end m.__add = function(a, b) return a + b end m.__concat = function(a, b) return a .. b end m.__eq = function(a, b) return a == b end m.__lt = function(a, b) return a < b end m.__len = function(a) return #a end m.__call = function(self) return self() end " +
            "local a, b = setmetatable({}, m), setmetatable({}, m) while true do pcall(function() return a.x end) pcall(function() return a + b end) pcall(function() return a .. b end) pcall(function() return a == b end) pcall(function() return a < b end) pcall(function() return #a end) pcall(a) end"),
        ("a tostring that calls itself", "local t = setmetatable({}, {}) getmetatable(t).__tostring = function(x) return tostring(x) end while true do pcall(tostring, t) pcall(print, t) pcall(string.format, '%s', t) end"),
        ("a __call that leads round", "local t = {} setmetatable(t, {__call = t}) local u = setmetatable({}, {__call = t}) while true do pcall(t) pcall(u) end"),
        ("a __concat that grows", "local t = setmetatable({}, {__concat = function(a, b) return 'x' .. b .. 'y' end}) while true do local s = 'a' for i = 1, 100 do s = t .. s end end"),
        ("a __pairs that gives itself", "local t = setmetatable({}, {}) getmetatable(t).__pairs = function(x) return pairs(x) end while true do pcall(pairs, t) end"),
        ("a length that is not true", "local t = setmetatable({}, {__len = function() return math.maxinteger end}) while true do pcall(table.insert, t, 1) pcall(table.remove, t) pcall(table.concat, t) pcall(table.unpack, t) pcall(table.sort, t) end"),
        ("the texts' own metatable", "getmetatable('').__index = function(s, k) return s[k] end while true do pcall(function() return ('x').y end) end"),
        // Coroutines.
        ("coroutines without end", "local t = {} while true do t[#t + 1] = coroutine.create(function() end) end"),
        ("coroutines without end, caught", "local t = {} while true do pcall(function() t[#t + 1] = coroutine.wrap(function() coroutine.yield() end) t[#t]() end) end"),
        ("coroutines thrown away", "while true do coroutine.wrap(function() coroutine.yield() end)() end"),
        ("coroutines thrown away beside a full memory", "local t = {} for i = 1, 60000 do t[i] = {} end while true do coroutine.create(print) end"),
        ("a tower of coroutines", "local function f(n) return coroutine.wrap(function() return f(n + 1) end)() end while true do pcall(f, 1) end"),
        ("a tower with pcall", "local function f(n) return coroutine.wrap(pcall)(f, n + 1) end f(1)"),
        ("a coroutine that resumes itself", "local co co = coroutine.create(function() while true do coroutine.resume(co) coroutine.close(coroutine.create(print)) pcall(coroutine.close, co) end end) coroutine.resume(co)"),
        ("coroutines with great stacks", "local function f(n) if n == 0 then coroutine.yield() end return 1 + f(n - 1) end local t = {} while true do local co = coroutine.create(f) coroutine.resume(co, 1900) t[#t + 1] = co end"),
        // Calls.
        ("pcall of pcall of pcall", "local t = {} for i = 1, 3000 do t[i] = pcall end while true do pcall(table.unpack(t)) end"),
        ("arguments that grow", "local function f(...) return f(1, ...) end while true do pcall(f) end"),
        ("arguments picked one by one", "local function f(...) for i = 1, select('#', ...) do local x = select(i, ...) end end local t = {} for i = 1, 40000 do t[i] = i end while true do f(table.unpack(t)) end"),
        ("a function with many variables", "local function f() local " + string.Join(", ", Enumerable.Range(0, 180).Select(i => "a" + i)) + " end while true do f() end"),
        ("functions with many outer variables", "local " + string.Join(", ", Enumerable.Range(0, 180).Select(i => "a" + i)) + " while true do local f = function() return " + string.Join(", ", Enumerable.Range(0, 180).Select(i => "a" + i)) + " end end"),
        ("everything torn down", "local rep, pcall, G = string.rep, pcall, _G for k, v in pairs(string) do string[k] = nil end for k in pairs(G) do G[k] = nil end while true do pcall(rep, 'x', 10) pcall(function() return ('x'):rep(3) end) end"),
        ("chance", "while true do math.random(math.mininteger, math.maxinteger) math.random(3) math.random() math.randomseed(1) end"),
        ("much arithmetic", "local x = 0.5 while true do x = math.sin(math.exp(math.tan(x))) ^ 0.3 // 1e-9 % 7 x = math.log(math.abs(x) + 2, 3) + math.atan(x, 3) + math.fmod(x, 1e-300) end"),
        ("modules asked for again and again", "while true do pcall(require, 'none') pcall(require, '../../etc/passwd') pcall(require, ('x'):rep(99)) end"),
    ];

    /// <summary>Source texts that try it while they are read. All are as long as a source text may be.</summary>
    internal static IEnumerable<(string Name, string Text)> Sources(int length)
    {
        string Fill(string first, string part, string last = "") => first + string.Concat(Enumerable.Repeat(part, (length - first.Length - last.Length) / part.Length)) + last;
        string Count(Func<int, string> part) { var text = new StringBuilder(); for (int i = 0; text.Length < length - 200; i++) text.Append(part(i)); return text.ToString(); }
        yield return ("brackets", Fill("return ", "(")); yield return ("tables in tables", Fill("return ", "{")); yield return ("functions in functions", Fill("return ", "function() return "));
        yield return ("blocks in blocks", Fill("", "do ")); yield return ("loops in loops", Fill("", "while x do ")); yield return ("ifs in ifs", Fill("", "if x then ")); yield return ("elseifs", Fill("if x then ", "elseif x then ", "end"));
        yield return ("minus signs", Fill("return ", "- ", "1")); yield return ("nots", Fill("return ", "not ", "1")); yield return ("powers", Fill("return 1", "^1")); yield return ("sums", Fill("return 1", "+1")); yield return ("sums of names", Fill("return a", "+a"));
        yield return ("joins", Fill("return a", "..a")); yield return ("ands", Fill("return a", " and a")); yield return ("comparisons", Fill("return a", "<a")); yield return ("fields", Fill("return a", ".a")); yield return ("calls", Fill("return a", "()")); yield return ("methods", Fill("return a", ":a()")); yield return ("indexes in indexes", Fill("return ", "a["));
        yield return ("calls in calls", Fill("", "f(")); yield return ("texts as arguments", Fill("f", "''")); yield return ("arguments", Fill("f(1", ",1", ")")); yield return ("results", Fill("return 1", ",1")); yield return ("targets", Fill("a", ",a", " = 1")); yield return ("variables", Fill("local a", ",a")); yield return ("parameters", Fill("local function f(a", ",a", ") end"));
        yield return ("items", Fill("return {1", ",1", "}")); yield return ("keys", Count(i => i == 0 ? "return {" : $"k{i}=1,")); yield return ("constants", Count(i => $"a={i}.5 ")); yield return ("names", Count(i => $"n{i}=1 ")); yield return ("functions", Fill("", "f=function()end ")); yield return ("local functions", Fill("", "do local function f()end end "));
        yield return ("labels", Count(i => $"::l{i}::")); yield return ("gotos", Count(i => i % 2 == 0 ? "if a then goto z end " : $"::l{i}::")); yield return ("gotos back", Fill("::z:: ", "goto z ")); yield return ("breaks", Fill("while a do ", "if a then break end ", "end"));
        yield return ("a long text", Fill("return '", "x", "'")); yield return ("a long text that does not end", Fill("return '", "x")); yield return ("a long text in brackets", Fill("return [[", "] ]=]")); yield return ("an open comment", Fill("--[[", "x")); yield return ("comments", Fill("", "--\n")); yield return ("escapes", Fill("return '", "\\u{10FFFF}", "'"));
        yield return ("a long number", Fill("return 0.", "1")); yield return ("a long hexadecimal number", Fill("return 0x", "f")); yield return ("a long name", Fill("", "a")); yield return ("empty lines", Fill("", "\n", "x")); yield return ("semicolons", Fill("", ";")); yield return ("nothing that means anything", Fill("", "\u0001\uD800\uFFFF"));
        yield return ("variables in a row", Fill("", "local a=1 ")); yield return ("variables in blocks", Fill("", "do local a=1 end ")); yield return ("shared variables", Fill("", "do local a function b() return a end end "));
    }
}
