using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>What mod authors see most. A message names the variable, says what was wrong with it and, if there is one, the way out.</summary>
public class ScriptErrorTests
{
    [Theory]
    [InlineData("local altitude print(altitude * 2)", "'altitude' is nil, so it cannot be used with '*'")]
    [InlineData("print(altitude > 3)", "'altitude' is nil, so it cannot be compared with a number")]
    [InlineData("local ship = {altitude = 5} print(ship.altitud + 1)", "'ship.altitud' is nil, so it cannot be used with '+'")]
    [InlineData("local ship = {} local function f() return ship.engine.on end f()", "'ship.engine' is nil, so it has no field 'on' to read")]
    [InlineData("shp = nil shp.throttle = 1", "'shp' is nil, so it has no field 'throttle' to write to")]
    [InlineData("local a = {list = {}} print(a.list[3].name)", "'a.list[3]' is nil, so it has no field 'name' to read")]
    [InlineData("ship = {} ship:stage()", "'ship:stage' is nil, so it cannot be called")]
    [InlineData("pritn('x')", "'pritn' is nil, so it cannot be called. Did you mean 'print'?")]
    [InlineData("print(math.flor(1.5))", "'math.flor' is nil, so it cannot be called. Did you mean 'math.floor'?")]
    [InlineData("local s = 'abc' print(s + 1)", "'s' is the text \"abc\", so it cannot be used with '+'")]
    [InlineData("local t = {} print('height: ' .. t.height .. ' m')", "'t.height' is nil, so it cannot be joined to a text with '..'")]
    [InlineData("local t = {} print('x' .. t)", "'t' is a table, so it cannot be joined to a text with '..'. Use tostring(...)")]
    [InlineData("print(1 < '2')", "one of these is the text \"2\", and a text cannot be compared with a number. Use tonumber(...)")]
    [InlineData("local list = {1, 2} for i, v in list do end", "'list' is a table, and 'for ... in' cannot go through that. Write pairs(...) or ipairs(...) around it")]
    [InlineData("local h math.floor(h)", "math.floor needs a number as argument 1, but 'h' is nil")]
    [InlineData("local n print(#n)", "'n' is nil, and only texts and tables have a length ('#')")]
    [InlineData("local x = 1.5 print(x & 1)", "'x' is 1.5, and '&' needs whole numbers")]
    [InlineData("print(1 // 0)", "cannot divide a whole number by zero with '//'")]
    [InlineData("return null + 1", "'null' is nil, so it cannot be used with '+'. Lua's word for nothing is 'nil'")]
    // What is returned at once has a name as well, and nobody else's.
    [InlineData("return math.flor(1.5)", "'math.flor' is nil, so it cannot be called. Did you mean 'math.floor'?")]
    [InlineData("local ship = {} return ship:stage()", "'ship:stage' is nil, so it cannot be called")]
    [InlineData("local function round(h) return math.floor(h) end round()", "math.floor needs a number as argument 1, but 'h' is nil")]
    [InlineData("local function wrong() return math.floor(nil) end local speed = 5 wrong(speed)", "math.floor needs a number as argument 1, but got nil")]
    [InlineData("local h local x = setmetatable({}, {__call = math.floor}) x(h)", "math.floor needs a number as argument 1, but got a table")]
    [InlineData("error('too low')", "too low")]
    [InlineData("error({code = 1})", "the script stopped with 'error' and gave a table instead of a text")]
    [InlineData("local function f(n) return 1 + f(n + 1) end f(1)", "too many functions inside each other (more than 2,000). Look for a function that calls itself without end")]
    public void AMistakeIsNamed(string text, string message) => Assert.Equal((ScriptErrorKind.Runtime, message), Parts(ScriptBench.Problem(text)));

    [Theory]
    [InlineData("if x = 1 then end", "expected 'then', but found '='. To compare two values, write '=='")]
    [InlineData("if x == 1 print('x') end", "expected 'then' after the condition, but found 'print'")]
    [InlineData("while true print(1) end", "expected 'do' after the condition of the 'while', but found 'print'")]
    [InlineData("if not x != 1 then end", "Lua writes 'not equal' as '~=' instead of '!='")]
    [InlineData("x += 1", "Lua has no '+='; write 'x = x + ...'")]
    [InlineData("x++", "Lua has no '++'; write 'x = x + 1'")]
    [InlineData("x = a && b", "Lua writes 'and' instead of '&&'")]
    [InlineData("print(“hello”)", "“ is a typographic quotation mark; a program needs \" or '")]
    [InlineData("print('hello)", "this text is never closed: the ' has no partner on its line")]
    [InlineData("local t = {1 2}", "expected ',' or '}' in the table, but found '2'")]
    [InlineData("function f() print(1)", "expected 'end' to close the function, but found the end of the file")]
    [InlineData("end", "'end' has nothing to close here; there may be one 'end' too many above")]
    [InlineData("for i = 1, 3 do if i then continue end end", "Lua has no 'continue'. Write 'goto continue', and '::continue::' before the 'end' of the loop")]
    [InlineData("x 5", "'x' alone does nothing. Expected '=' or a call, but found '5'")]
    [InlineData("local a <const> = 1 a = 2", "'a' is marked <const> and cannot be changed")]
    [InlineData("goto done", "there is no label '::done::' that this 'goto' can reach")]
    [InlineData("return 1 print(2)", "nothing can follow 'return' in the same block: it would never run")]
    public void ATextThatIsNoProgramSaysWhy(string text, string message) => Assert.Equal((ScriptErrorKind.Syntax, message), Parts(Assert.Throws<ScriptException>(() => new ScriptMachine().Load("test.lua", text)).Problem));

    private static (ScriptErrorKind, string) Parts(ScriptProblem p) => (p.Kind, p.Message);

    [Fact]
    public void WhatWasOpenedIsNamedWithItsLine()
    {
        var problem = Assert.Throws<ScriptException>(() => new ScriptMachine().Load("ascent.lua", "function climb()\n  if high then\n    print(1)\n\nend\n")).Problem;
        Assert.Equal("ascent.lua", problem.File); Assert.InRange(problem.Line, 5, 6); Assert.Equal("expected 'end' to close the function from line 1, but found the end of the file", problem.Message);
    }

    [Fact]
    public void TheWholeStoryIsTold()
    {
        var machine = new ScriptMachine(findModule: name => name == "lib" ? "local lib = {}\nfunction lib.each(list, f)\n  for _, v in ipairs(list) do f(v) end\nend\nreturn lib" : null); var task = machine.NewTask("main");
        task.Start(machine.Load("ascent.lua", """
            local lib = require "lib"
            local ship = {name = "Kestrel"}

            local function check(stage)
              if ship.altitude > 1000 then print(stage) end
            end

            lib.each({1, 2}, function(n) check(n) end)
            """)); task.Run(10_000);
        Assert.Equal("""
            ascent.lua, line 5: 'ship.altitude' is nil, so it cannot be compared with a number
                5 | if ship.altitude > 1000 then print(stage) end
            How it got there:
                ascent.lua, line 5, in check
                ascent.lua, line 8, in a function from line 8
                lib, line 3, in lib.each
                ascent.lua, line 8, in the main part
            """, task.Problem!.ToString());
    }

    [Fact]
    public void ATraceGoesThroughCoroutinesAndStaysShort()
    {
        var problem = ScriptBench.Problem("local function deep(n) if n == 0 then error('here') end deep(n - 1) end\ncoroutine.wrap(function() deep(100) end)()");
        Assert.Equal("here", problem.Message); Assert.InRange(problem.Trace.Count, 5, 30); Assert.Contains(problem.Trace, line => line.Contains("more")); Assert.Equal("test.lua, line 2, in the main part", problem.Trace[^1]);
    }

    /// <summary>What <c>pcall</c> gives is a text with the place in front, as in Lua, because scripts look for it there.</summary>
    [Fact]
    public void ACaughtErrorIsATextWithItsPlace() => Assert.Equal("test.lua:2: 'x' is nil, so it cannot be used with '+'", ScriptBench.Result("local ok, why = pcall(function()\nlocal x return x + 1 end) return why"));
}
