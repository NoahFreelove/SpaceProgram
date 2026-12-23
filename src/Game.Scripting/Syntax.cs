using System.Collections.Generic;

namespace Game.Scripting;

// What the parser makes of a text and the compiler makes instructions of.

/// <summary>A local variable. Where it lives is decided by the compiler.</summary>
internal sealed class Local(string name, FunctionBody owner, bool isConstant = false)
{
    internal string Name => name;
    internal FunctionBody Owner => owner;
    internal bool IsConstant => isConstant;
    /// <summary>An inner function uses it too, so it lives in a cell.</summary>
    internal bool Shared; internal int Register;
    /// <summary>The variable of the same name that cannot be seen while this one can.</summary>
    internal Local? Hidden;
}

internal sealed class FunctionBody(FunctionBody? outer, int line)
{
    internal FunctionBody? Outer => outer;
    internal int Line => line;
    internal string? Name; internal int EndLine, Locals; internal bool VarArg;
    internal readonly List<Local> Parameters = []; internal Block Block = null!;
}

internal sealed class Block { internal readonly List<Statement> Statements = []; }

/// <summary><paramref name="start"/> and <see cref="End"/> are places in the source, for messages.</summary>
internal abstract class Expression(int line, int start) { internal int Line => line; internal int Start => start; internal int End; }
internal sealed class Literal(int line, int start, ScriptValue value) : Expression(line, start) { internal ScriptValue Value => value; }
internal sealed class Dots(int line, int start) : Expression(line, start);
internal sealed class FunctionValue(int line, int start, FunctionBody body) : Expression(line, start) { internal FunctionBody Body => body; }
internal sealed class LocalName(int line, int start, Local local) : Expression(line, start) { internal Local Local => local; }
internal sealed class GlobalName(int line, int start, ScriptString name) : Expression(line, start) { internal ScriptString Name => name; }
internal sealed class Indexed(int line, int start, Expression target, Expression key) : Expression(line, start) { internal Expression Target => target; internal Expression Key => key; }
internal sealed class Called(int line, int start, Expression function, ScriptString? method, List<Expression> arguments) : Expression(line, start)
{ internal Expression Function => function; internal ScriptString? Method => method; internal List<Expression> Arguments => arguments; }
internal sealed class Unary(int line, int start, Op op, Expression value) : Expression(line, start) { internal Op Op => op; internal Expression Value => value; }
internal sealed class Binary(int line, int start, Op op, Expression left, Expression right) : Expression(line, start)
{ internal Op Op => op; internal Expression Left => left; internal Expression Right => right; }
/// <summary>And, or.</summary>
internal sealed class Logic(int line, int start, bool isAnd, Expression left, Expression right) : Expression(line, start)
{ internal bool IsAnd => isAnd; internal Expression Left => left; internal Expression Right => right; }
internal sealed class Joined(int line, int start, List<Expression> parts) : Expression(line, start) { internal List<Expression> Parts => parts; }
internal sealed class TableValue(int line, int start, List<(Expression? Key, Expression Value)> entries) : Expression(line, start)
{ internal List<(Expression? Key, Expression Value)> Entries => entries; }
/// <summary>Something in parentheses that could be several values and is only the first of them.</summary>
internal sealed class First(int line, int start, Expression value) : Expression(line, start) { internal Expression Value => value; }

internal abstract class Statement(int line) { internal int Line => line; }
internal sealed class LocalStatement(int line, List<Local> locals, List<Expression> values) : Statement(line)
{ internal List<Local> Locals => locals; internal List<Expression> Values => values; }
internal sealed class LocalFunction(int line, Local local, FunctionValue function) : Statement(line) { internal Local Local => local; internal FunctionValue Function => function; }
internal sealed class Assignment(int line, List<Expression> targets, List<Expression> values) : Statement(line)
{ internal List<Expression> Targets => targets; internal List<Expression> Values => values; }
internal sealed class CallStatement(int line, Called call) : Statement(line) { internal Called Call => call; }
internal sealed class DoStatement(int line, Block body) : Statement(line) { internal Block Body => body; }
internal sealed class WhileStatement(int line, Expression condition, Block body) : Statement(line) { internal Expression Condition => condition; internal Block Body => body; }
internal sealed class RepeatStatement(int line, Block body, Expression condition) : Statement(line) { internal Expression Condition => condition; internal Block Body => body; }
internal sealed class IfStatement(int line, List<(Expression Condition, Block Body)> cases, Block? otherwise) : Statement(line)
{ internal List<(Expression Condition, Block Body)> Cases => cases; internal Block? Otherwise => otherwise; }
internal sealed class CountStatement(int line, Local variable, Expression first, Expression last, Expression? step, Block body) : Statement(line)
{ internal Local Variable => variable; internal Expression First => first; internal Expression Last => last; internal Expression? Step => step; internal Block Body => body; }
internal sealed class EachStatement(int line, List<Local> variables, List<Expression> source, Block body) : Statement(line)
{ internal List<Local> Variables => variables; internal List<Expression> Source => source; internal Block Body => body; }
internal sealed class ReturnStatement(int line, List<Expression> values) : Statement(line) { internal List<Expression> Values => values; }
internal sealed class BreakStatement(int line) : Statement(line);
internal sealed class GotoStatement(int line, string label) : Statement(line) { internal string Label => label; }
/// <summary><paramref name="isLast"/>: nothing but labels follows in its block, so jumping there enters no variable's scope.</summary>
internal sealed class LabelStatement(int line, string name) : Statement(line) { internal string Name => name; internal bool IsLast; }
