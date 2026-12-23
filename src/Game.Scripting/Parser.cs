using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Game.Scripting;

/// <summary>Reads a source text. Finds out which local variable each name means, because only then is it known which ones
/// inner functions share.</summary>
internal sealed class Parser
{
    /// <summary>How deep things may stand inside each other. Reading is recursive, and .NET cannot recover from a full stack, so this has to stay far below
    /// what a thread has: about 300 KB are used at worst. Every level asks .NET whether 128 KB are left, so a caller with too little gets an exception.</summary>
    internal const int MostNested = 180;
    private const int MostLocals = 200;

    private readonly Lexer _lexer;
    private readonly List<Local> _visible = [];
    private readonly Dictionary<string, Local> _byName = new(StringComparer.Ordinal);
    private FunctionBody _function;
    private int _depth, _lastEnd, _lastLine;

    private Parser(string file, string text) { _lexer = new(file, text); _function = new(null, 0) { VarArg = true }; }

    internal static FunctionBody Parse(string file, string text)
    {
        var parser = new Parser(file, text); parser.Next(); parser._function.Block = parser.ReadBlock();
        if (parser._lexer.Kind != Word.End)
            throw parser._lexer.Fail(parser._lexer.Kind is Word.EndWord or Word.Else or Word.ElseIf or Word.Until ? $"{parser._lexer.Spelling} has nothing to close here; there may be one 'end' too many above" : parser.Unexpected("a statement"));
        parser._function.EndLine = parser._lexer.Line; return parser._function;
    }

    // ---- words

    private void Next() { _lastEnd = _lexer.End; _lastLine = _lexer.Line; _lexer.Next(); }
    private bool Is(Word word) => _lexer.Kind == word;
    private bool Take(Word word) { if (!Is(word)) return false; Next(); return true; }
    private string Unexpected(string wanted) => $"expected {wanted}, but found {_lexer.Spelling}";
    private void Need(Word word, string wanted) { if (!Take(word)) throw _lexer.Fail(Unexpected(wanted)); }
    private void Close(Word word, string wanted, string what, int line)
    {
        if (!Is(word)) throw _lexer.Fail(line == _lexer.Line ? $"expected {wanted} to close the {what}, but found {_lexer.Spelling}"
            : $"expected {wanted} to close the {what} from line {line}, but found {_lexer.Spelling}");
        Next();
    }
    private string NeedName(string what)
    {
        if (!Is(Word.Name)) throw _lexer.Fail(_lexer.Kind is >= Word.And and <= Word.While ? $"{_lexer.Spelling} is a word of the language and cannot be {what}" : Unexpected(what));
        string name = _lexer.Name; Next(); return name;
    }
    private void Enter() { RuntimeHelpers.EnsureSufficientExecutionStack(); if (++_depth > MostNested) throw _lexer.Fail("this is nested too deeply. Give the inner parts names of their own"); }

    // ---- statements

    private Block ReadBlock(List<Local>? declared = null)
    {
        int visible = _visible.Count; if (declared is not null) Declare(declared);
        var block = ReadStatements(); Forget(visible); return block;
    }

    private Block ReadStatements()
    {
        var block = new Block(); Enter();
        while (true)
        {
            while (Take(Word.Semicolon)) { }
            if (_lexer.Kind is Word.End or Word.EndWord or Word.Else or Word.ElseIf or Word.Until) break;
            if (Is(Word.Return))
            {
                int line = _lexer.Line; Next(); List<Expression> values = _lexer.Kind is Word.End or Word.EndWord or Word.Else or Word.ElseIf or Word.Until or Word.Semicolon ? [] : ReadList();
                Take(Word.Semicolon); block.Statements.Add(new ReturnStatement(line, values));
                if (_lexer.Kind is not (Word.End or Word.EndWord or Word.Else or Word.ElseIf or Word.Until)) throw _lexer.Fail("nothing can follow 'return' in the same block: it would never run");
                break;
            }
            block.Statements.Add(ReadStatement());
        }
        for (int i = block.Statements.Count - 1; i >= 0 && block.Statements[i] is LabelStatement label; i--) label.IsLast = !Is(Word.Until);
        _depth--; return block;
    }

    private void Declare(List<Local> locals)
    {
        foreach (var local in locals) { local.Hidden = _byName.GetValueOrDefault(local.Name); _byName[local.Name] = local; _visible.Add(local); }
        if ((_function.Locals += locals.Count) > MostLocals) throw _lexer.Fail($"more than {MostLocals} local variables in one function; put some of them in a table");
    }
    private void Forget(int from)
    {
        for (int i = _visible.Count - 1; i >= from; i--)
        {
            var local = _visible[i]; local.Owner.Locals--; if (local.Hidden is null) _byName.Remove(local.Name); else _byName[local.Name] = local.Hidden;
        }
        _visible.RemoveRange(from, _visible.Count - from);
    }
    private Local NewLocal(string name, bool isConstant = false) => new(name, _function, isConstant);

    private Statement ReadStatement()
    {
        int line = _lexer.Line;
        switch (_lexer.Kind)
        {
            case Word.If: return ReadIf();
            case Word.While:
            {
                Next(); var condition = ReadExpression(); NeedDo("while"); var body = ReadBlock(); Close(Word.EndWord, "'end'", "'while'", line); return new WhileStatement(line, condition, body);
            }
            case Word.Do: { Next(); var body = ReadBlock(); Close(Word.EndWord, "'end'", "'do'", line); return new DoStatement(line, body); }
            case Word.Repeat:
            {
                // The condition can see the variables of the body.
                Next(); int visible = _visible.Count; var body = ReadStatements(); Close(Word.Until, "'until'", "'repeat'", line); var condition = ReadExpression();
                Forget(visible); return new RepeatStatement(line, body, condition);
            }
            case Word.For: return ReadFor();
            case Word.Function: return ReadFunctionStatement();
            case Word.Local: return ReadLocal();
            case Word.Break: Next(); return new BreakStatement(line);
            case Word.Goto: { Next(); var label = NeedName("the name of a label"); return new GotoStatement(line, label); }
            case Word.DoubleColon: { Next(); var label = NeedName("the name of a label"); Need(Word.DoubleColon, "'::' after the name of the label"); return new LabelStatement(line, label); }
            default: return ReadCallOrAssignment();
        }
    }

    private void NeedDo(string loop)
    {
        if (Is(Word.Assign)) throw _lexer.Fail("expected 'do', but found '='. To compare two values, write '=='");
        Need(Word.Do, $"'do' after the condition of the '{loop}'");
    }

    private Statement ReadIf()
    {
        int line = _lexer.Line; var cases = new List<(Expression, Block)>(); Block? otherwise = null;
        do
        {
            Next(); var condition = ReadExpression();
            if (Is(Word.Assign)) throw _lexer.Fail("expected 'then', but found '='. To compare two values, write '=='");
            Need(Word.Then, "'then' after the condition"); cases.Add((condition, ReadBlock()));
        }
        while (Is(Word.ElseIf));
        bool twoWords = false; if (Is(Word.Else)) { int at = _lexer.Line; Next(); twoWords = Is(Word.If) && at == _lexer.Line; otherwise = ReadBlock(); }
        if (twoWords && !Is(Word.EndWord)) throw _lexer.Fail($"expected 'end' to close the 'if' from line {line}, but found {_lexer.Spelling}. Write 'elseif' as one word: 'else if' begins another 'if', which needs an 'end' of its own");
        Close(Word.EndWord, "'end'", "'if'", line); return new IfStatement(line, cases, otherwise);
    }

    private Statement ReadFor()
    {
        int line = _lexer.Line; Next(); var first = NeedName("the name of the loop's variable");
        if (Take(Word.Assign))
        {
            var from = ReadExpression(); Need(Word.Comma, "',' and the last number of the loop"); var to = ReadExpression(); var step = Take(Word.Comma) ? ReadExpression() : null;
            Need(Word.Do, "'do' after the numbers of the 'for'"); var variable = NewLocal(first); var body = ReadBlock(new List<Local> { variable }); Close(Word.EndWord, "'end'", "'for'", line);
            return new CountStatement(line, variable, from, to, step, body);
        }
        var variables = new List<Local> { NewLocal(first) }; while (Take(Word.Comma)) variables.Add(NewLocal(NeedName("the name of a variable")));
        Need(Word.In, variables.Count > 1 ? "'in'" : "'=' or 'in'"); var source = ReadList(); Need(Word.Do, "'do' after what the 'for' goes through");
        var inner = ReadBlock(variables); Close(Word.EndWord, "'end'", "'for'", line); return new EachStatement(line, variables, source, inner);
    }

    private Statement ReadFunctionStatement()
    {
        int line = _lexer.Line, start = _lexer.Start; Next(); int nameStart = _lexer.Start; Expression target = Resolve(line, nameStart, NeedName("the name of the function")); target.End = _lastEnd; bool isMethod = false;
        while (Is(Word.Dot) || Is(Word.Colon))
        {
            isMethod = Is(Word.Colon); Next(); var field = NeedName("the name of a field"); target = new Indexed(line, nameStart, target, new Literal(line, nameStart, ScriptValue.Of(ScriptString.Constant(field)))) { End = _lastEnd };
            if (isMethod) break;
        }
        CheckAssignable(target); var body = ReadFunction(line, start, isMethod); body.Body.Name = Short(nameStart, target.End); return new Assignment(line, new List<Expression> { target }, new List<Expression> { body });
    }
    private string Source(int start, int end) => _lexer.Text(start, end);
    private string Short(int start, int end) => end - start > 60 ? Source(start, start + 57) + "..." : Source(start, end);

    private Statement ReadLocal()
    {
        int line = _lexer.Line; Next();
        if (Is(Word.Function))
        {
            int start = _lexer.Start; Next(); var name = NeedName("the name of the function"); var local = NewLocal(name); Declare(new List<Local> { local });
            var function = ReadFunction(line, start, false); function.Body.Name = name; return new LocalFunction(line, local, function);
        }
        var locals = new List<Local>();
        do
        {
            var name = NeedName("the name of a variable"); bool isConstant = false;
            if (Take(Word.Less))
            {
                string attribute = NeedName("'const'"); Need(Word.More, "'>'");
                if (attribute != "const") throw _lexer.Fail(attribute == "close" ? "variables marked <close> are not supported here" : $"there is no mark <{attribute}>; only <const>");
                isConstant = true;
            }
            locals.Add(NewLocal(name, isConstant));
        }
        while (Take(Word.Comma));
        List<Expression> values = Take(Word.Assign) ? ReadList() : []; NameFunctions(locals.ConvertAll(l => l.Name), values); Declare(locals); return new LocalStatement(line, locals, values);
    }

    // A function without a name of its own is known by the variable it is put in.
    private static void NameFunctions(List<string> names, List<Expression> values)
    {
        for (int i = 0; i < names.Count && i < values.Count; i++) if (values[i] is FunctionValue f) f.Body.Name ??= names[i];
    }

    private Statement ReadCallOrAssignment()
    {
        int line = _lexer.Line, start = _lexer.Start; if (!Is(Word.Name) && !Is(Word.Open)) throw _lexer.Fail(Unexpected("a statement"));
        var first = ReadTarget();
        if (!Is(Word.Assign) && !Is(Word.Comma))
        {
            if (first is Called call) return new CallStatement(line, call);
            if (first is GlobalName { Name: var word } && word.ToString() == "continue") throw _lexer.Fail("Lua has no 'continue'. Write 'goto continue', and '::continue::' before the 'end' of the loop", line);
            throw _lexer.Fail(Is(Word.Equal) ? "'==' only compares. To give a variable a value, write '='"
                : first is GlobalName or LocalName && _lexer.Kind is Word.Name ? $"'{Short(start, _lastEnd)} {_lexer.Name}' is not a statement"
                : $"'{Short(start, _lastEnd)}' alone does nothing. Expected '=' or a call, but found {_lexer.Spelling}", _lastLine);
        }
        var targets = new List<Expression> { first }; CheckAssignable(first);
        while (Take(Word.Comma)) { var target = ReadTarget(); CheckAssignable(target); targets.Add(target); }
        Need(Word.Assign, "'='"); var values = ReadList(); if (values.Exists(v => v is FunctionValue)) NameFunctions(targets.ConvertAll(t => Short(t.Start, t.End)), values); return new Assignment(line, targets, values);
    }
    /// <summary>Something that may turn out to be given a value. That does not work in brackets: '(a) = 1'.</summary>
    private Expression ReadTarget()
    {
        bool inBrackets = Is(Word.Open); var e = ReadSuffixed(); if (inBrackets && _lastLinks == 0 && (Is(Word.Assign) || Is(Word.Comma))) CheckAssignable(new Dots(e.Line, e.Start));
        return e;
    }

    private void CheckAssignable(Expression target)
    {
        if (target is LocalName { Local.IsConstant: true } constant) throw _lexer.Fail($"'{constant.Local.Name}' is marked <const> and cannot be changed");
        if (target is not (LocalName or GlobalName or Indexed)) throw _lexer.Fail("only a variable or a field of a table can be given a value");
    }

    // ---- expressions

    private List<Expression> ReadList() { var list = new List<Expression>(); do list.Add(ReadExpression()); while (Take(Word.Comma)); return list; }
    private Expression ReadExpression() => ReadOperators(0);

    // How strongly each operator holds the values to its left and to its right.
    private static (int Left, int Right) Strength(Word word) => word switch
    {
        Word.Or => (1, 1), Word.And => (2, 2), Word.Less or Word.More or Word.LessOrSame or Word.MoreOrSame or Word.Equal or Word.NotEqual => (3, 3),
        Word.Pipe => (4, 4), Word.Tilde => (5, 5), Word.Ampersand => (6, 6), Word.ShiftLeft or Word.ShiftRight => (7, 7), Word.Join => (9, 9),
        Word.Plus or Word.Minus => (10, 10), Word.Star or Word.Slash or Word.DoubleSlash or Word.Percent => (11, 11), Word.Caret => (14, 13), _ => (0, 0)
    };
    private const int UnaryStrength = 12;

    private Expression ReadOperators(int limit)
    {
        Enter(); int line = _lexer.Line, start = _lexer.Start; Expression left;
        Op? sign = _lexer.Kind switch { Word.Minus => Op.Negate, Word.Not => Op.Not, Word.Hash => Op.Length, Word.Tilde => Op.BitNot, _ => null };
        if (sign is { } op) { Next(); left = Fold(new Unary(line, start, op, ReadOperators(UnaryStrength))); }
        else left = ReadSimple();
        for (var strength = Strength(_lexer.Kind); strength.Left > limit; strength = Strength(_lexer.Kind))
        {
            var word = _lexer.Kind; line = _lexer.Line; Next();
            if (word == Word.Join)
            {
                // It groups to the right; joining a whole row at once comes to the same and needs no nesting.
                var parts = new List<Expression> { left }; do parts.Add(ReadOperators(strength.Right)); while (Take(Word.Join));
                if (parts.Count > MostLocals) throw _lexer.Fail($"more than {MostLocals} texts joined at once; put them in a table and use table.concat");
                left = new Joined(line, start, parts); continue;
            }
            var right = ReadOperators(strength.Right);
            left = word is Word.And or Word.Or ? new Logic(line, start, word == Word.And, left, right) : Fold(word switch
            {
                Word.Plus => new Binary(line, start, Op.Add, left, right), Word.Minus => new(line, start, Op.Subtract, left, right), Word.Star => new(line, start, Op.Multiply, left, right),
                Word.Slash => new(line, start, Op.Divide, left, right), Word.DoubleSlash => new(line, start, Op.FloorDivide, left, right), Word.Percent => new(line, start, Op.Modulo, left, right),
                Word.Caret => new(line, start, Op.Power, left, right), Word.Ampersand => new(line, start, Op.BitAnd, left, right), Word.Pipe => new(line, start, Op.BitOr, left, right),
                Word.Tilde => new(line, start, Op.BitXor, left, right), Word.ShiftLeft => new(line, start, Op.ShiftLeft, left, right), Word.ShiftRight => new(line, start, Op.ShiftRight, left, right),
                Word.Equal => new(line, start, Op.JumpEqual, left, right), Word.NotEqual => new(line, start, Op.JumpNotEqual, left, right),
                Word.Less => new(line, start, Op.JumpLess, left, right), Word.LessOrSame => new(line, start, Op.JumpLessOrSame, left, right),
                // a > b is b < a, but a is still worked out first: see Compiler.Compare
                Word.More => new(line, start, Op.JumpMoreK, left, right), _ => new Binary(line, start, Op.JumpMoreOrSameK, left, right)
            });
        }
        if (left.End == 0) left.End = _lastEnd; _depth--; return left;
    }

    /// <summary>Works out sums of plain numbers here and now, unless they are mistakes.</summary>
    private static Expression Fold(Expression e)
    {
        if (e is Unary { Op: Op.Negate, Value: Literal { Value: { IsWhole: true } whole } } n) return new Literal(n.Line, n.Start, unchecked(-whole.Bits));
        if (e is Unary { Op: Op.Negate, Value: Literal { Value: { IsReal: true } real } } m) return new Literal(m.Line, m.Start, -real.Double);
        if (e is not Binary { Op: <= Op.Power, Left: Literal { Value: { Kind: ScriptKind.Number } a }, Right: Literal { Value: { Kind: ScriptKind.Number } b } } sum) return e;
        if (sum.Op is Op.FloorDivide or Op.Modulo && b.IsWhole && b.Bits == 0) return e;
        // Not nan: its bits depend on the processor, and the constants are part of what a save knows the program by.
        ScriptValue result = default; return Numbers.Calculate(sum.Op, a, b, ref result) && !(result.IsReal && double.IsNaN(result.Double)) ? new Literal(sum.Line, sum.Start, result) : e;
    }

    private Expression ReadSimple()
    {
        int line = _lexer.Line, start = _lexer.Start;
        switch (_lexer.Kind)
        {
            case Word.Number: case Word.Text: { var value = _lexer.Value; Next(); return new Literal(line, start, value); }
            case Word.Nil: Next(); return new Literal(line, start, default);
            case Word.True: Next(); return new Literal(line, start, true);
            case Word.False: Next(); return new Literal(line, start, false);
            case Word.OpenBrace: return ReadTable();
            case Word.Function: Next(); return ReadFunction(line, start, false);
            case Word.Dots:
                Next(); if (!_function.VarArg) throw _lexer.Fail("'...' can only be used in a function that has '...' among its parameters", line);
                return new Dots(line, start);
            default: return ReadSuffixed();
        }
    }

    private Expression Resolve(int line, int start, string name)
    {
        if (!_byName.TryGetValue(name, out var local)) return new GlobalName(line, start, ScriptString.Constant(name));
        if (local.Owner != _function) local.Shared = true; return new LocalName(line, start, local);
    }

    private Expression ReadSuffixed()
    {
        int line = _lexer.Line, start = _lexer.Start, links = 0; Expression e;
        if (Take(Word.Open))
        {
            e = ReadExpression(); Close(Word.Close, "')'", "'('", line); if (e is Called or Dots) e = new First(line, start, e); e.End = _lastEnd;
        }
        else if (Is(Word.Name)) { string name = _lexer.Name; Next(); e = Resolve(line, start, name); e.End = _lastEnd; }
        else throw _lexer.Fail(Unexpected("a value"));
        while (true)
        {
            line = _lexer.Line;
            switch (_lexer.Kind)
            {
                case Word.Dot: { Next(); var field = NeedName("the name of a field"); e = new Indexed(line, start, e, new Literal(line, start, ScriptValue.Of(ScriptString.Constant(field)))); break; }
                case Word.OpenBracket: { Next(); var key = ReadExpression(); Close(Word.CloseBracket, "']'", "'['", line); e = new Indexed(line, start, e, key); break; }
                case Word.Colon: { Next(); var method = NeedName("the name of a method"); if (!StartsArguments) throw _lexer.Fail($"expected '(' after ':{method}', but found {_lexer.Spelling}"); e = new Called(line, start, e, ScriptString.Constant(method), ReadArguments()); break; }
                case Word.Open or Word.Text or Word.OpenBrace: e = new Called(line, start, e, null, ReadArguments()); break;
                default: _lastLinks = links; return e;
            }
            e.End = _lastEnd; if (++links > MostNested) throw _lexer.Fail("this chain is too long. Give a part of it a name of its own");
        }
    }
    private int _lastLinks;
    private bool StartsArguments => _lexer.Kind is Word.Open or Word.Text or Word.OpenBrace;

    private List<Expression> ReadArguments()
    {
        int line = _lexer.Line, start = _lexer.Start;
        if (Is(Word.Text)) { var text = new Literal(line, start, _lexer.Value); Next(); return new List<Expression> { text }; }
        if (Is(Word.OpenBrace)) return new List<Expression> { ReadTable() };
        Next(); if (Take(Word.Close)) return [];
        var arguments = ReadList(); Close(Word.Close, "')'", "call", line); return arguments;
    }

    private Expression ReadTable()
    {
        int line = _lexer.Line, start = _lexer.Start; Next(); var entries = new List<(Expression?, Expression)>();
        while (!Is(Word.CloseBrace))
        {
            if (Is(Word.OpenBracket))
            {
                int at = _lexer.Line; Next(); var key = ReadExpression(); Close(Word.CloseBracket, "']'", "'['", at); Need(Word.Assign, "'=' after the key"); entries.Add((key, ReadExpression()));
            }
            else if (Is(Word.Name) && _lexer.Peek() == Word.Assign)
            {
                string name = _lexer.Name; var key = new Literal(_lexer.Line, _lexer.Start, ScriptValue.Of(ScriptString.Constant(name))); Next(); Next(); var value = ReadExpression();
                if (value is FunctionValue f) f.Body.Name ??= name; entries.Add((key, value));
            }
            else entries.Add((null, ReadExpression()));
            if (!Take(Word.Comma) && !Take(Word.Semicolon) && !Is(Word.CloseBrace))
                throw _lexer.Fail(line == _lexer.Line ? $"expected ',' or '}}' in the table, but found {_lexer.Spelling}" : $"expected ',' or '}}' in the table from line {line}, but found {_lexer.Spelling}");
        }
        Next(); return new TableValue(line, start, entries) { End = _lastEnd };
    }

    private FunctionValue ReadFunction(int line, int start, bool isMethod)
    {
        var body = new FunctionBody(_function, line); _function = body; Enter(); if (isMethod) body.Parameters.Add(NewLocal("self"));
        int open = _lexer.Line; Need(Word.Open, "'(' and the parameters of the function");
        while (!Is(Word.Close))
        {
            if (Take(Word.Dots)) { body.VarArg = true; break; }
            body.Parameters.Add(NewLocal(NeedName("the name of a parameter"))); if (!Take(Word.Comma)) break;
            if (Is(Word.Close)) throw _lexer.Fail(Unexpected("the name of a parameter"));
        }
        Close(Word.Close, "')'", "parameters", open); body.Block = ReadBlock(body.Parameters); body.EndLine = _lexer.Line;
        Close(Word.EndWord, "'end'", "function", line); _depth--; _function = body.Outer!; return new FunctionValue(line, start, body) { End = _lastEnd };
    }
}
