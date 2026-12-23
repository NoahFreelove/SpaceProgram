using System;
using System.Collections.Generic;

namespace Game.Scripting;

/// <summary>The functions every script has. Each does an amount of work that its arguments bound, and charges for it. Whatever has to call back
/// into the script, or could go on for long, is written in Lua (<see cref="Source"/>): then counting, stopping halfway and saving
/// need no thought.</summary>
internal static partial class Library
{
    private static readonly Dictionary<string, Native> Natives = new(StringComparer.Ordinal);
    /// <summary>All functions in C#, by the names that saves use. A '#' marks those that only the library itself can reach.</summary>
    internal static IReadOnlyDictionary<string, Native> All => Natives;
    internal static readonly Native Next, NextItem;
    private static readonly Chunk Compiled;
    /// <summary>The table that is kept when a save meets a program that has changed.</summary>
    internal static readonly ScriptString Storage = ScriptString.Constant("storage");
    private static readonly ScriptString Modules = ScriptString.Constant("modules"), Version = ScriptString.Constant("Lua 5.4 (Meridian)"), Failed = ScriptString.Constant("assertion failed!");
    /// <summary>The pattern for one character of UTF-8.</summary>
    private static readonly ScriptString Character = ScriptString.Constant(new byte[] { (byte)'[', 0, (byte)'-', 0x7F, 0xC2, (byte)'-', 0xFD, (byte)']', (byte)'[', 0x80, (byte)'-', 0xBF, (byte)']', (byte)'*' });
    private static readonly string[] TableNames = { "string", "table", "math", "utf8", "coroutine" };
    /// <summary>What the engine itself has names for.</summary>
    internal static readonly Names Names = new(null);

    static Library()
    {
        // The objects that the engine looks for itself come first.
        foreach (var names in new[] { MetaNames.All, TypeNames, StatusNames, new[] { Storage, Modules, Version, Character, Failed, NilText, TrueText, FalseText, WholeName, RealName } }) foreach (var name in names) _ = Names[name];
        AddBasics(); AddTexts(); AddTables(); AddMath(); AddUtf8(); Next = Natives["next"]; NextItem = Natives["#next_item"];
        Compiled = Compiler.Compile("the library", Source, true, new(1 << 30), Names);
        foreach (string name in Natives.Keys) _ = Names[name[(name.IndexOf('.') + 1)..]]; foreach (var code in Compiled.Main.Inner) _ = Names[code.Name![(code.Name!.IndexOf('.') + 1)..]];
        foreach (string name in TableNames) _ = Names[name]; foreach (string name in new[] { "_G", "_VERSION", "pi", "huge", "maxinteger", "mininteger", "charpattern" }) _ = Names[name];
        Names.IsComplete = true;
    }

    private static void Add(string name, ScriptFunctionBody body, int cost = 2, Special special = Special.None, Func<double, double>? one = null, Func<double, double, double>? two = null, int charges = 0) =>
        Natives.Add(name, new(name, body, cost, special) { One = one, Two = two, QuickCost = cost + charges });

    /// <summary>In the library's own source, a global name is one of these functions. So nothing a script does to its globals can reach into it.</summary>
    internal static bool Find(ScriptString name, out ScriptValue function)
    {
        string key = name.ToString(); foreach (var (known, native) in Natives) if (known.TrimStart('#').Replace('.', '_') == key) { function = new(native); return true; }
        function = default; return false;
    }

    /// <summary>Compiled code of the library, for saves.</summary>
    internal static Chunk Code => Compiled;

    internal static void Open(ScriptMachine m)
    {
        var tables = new Dictionary<string, Table> { [""] = m.Globals };
        foreach (string name in TableNames) { tables[name] = m.NewTable(); m.Globals.Put(Names[name], tables[name]); }
        m.Globals.Put(Names["_G"], m.Globals); m.Globals.Put(Names["_VERSION"], Version);
        foreach (var (name, native) in Natives) if (name[0] != '#') Put(name, new(native));
        foreach (var code in Compiled.Main.Inner)
        {
            var function = new ScriptValue(m.NewClosure(code, [])); if (code.Name!.Contains('.') || code.Name == "require") Put(code.Name, function); else m.Helpers.Put(Names[code.Name], function);
        }
        m.Globals.Put(Storage, m.NewTable()); m.Helpers.Put(Modules, m.NewTable()); m.TextMeta.Put(Names["__index"], tables["string"]);
        var math = tables["math"]; Constant("pi", Math.PI); Constant("huge", double.PositiveInfinity); Constant("maxinteger", long.MaxValue); Constant("mininteger", long.MinValue);
        tables["utf8"].Put(Names["charpattern"], Character);
        void Constant(string name, ScriptValue value) => math.Put(Names[name], value);
        void Put(string name, ScriptValue value) { int dot = name.IndexOf('.'); tables[dot < 0 ? "" : name[..dot]].Put(Names[name[(dot + 1)..]], value); }
    }

    // ---- arguments

    private static ScriptError Bad(ScriptCall c, int i, string wanted) => c.Machine.Bad(c.Function, i + 1, wanted, c[i], i < c.Count);
    private static double Number(ScriptCall c, int i) => c[i].AsNumber ?? (Numbers.Coerce(c[i], out var n, c.Meter) ? n.AsNumber!.Value : throw Bad(c, i, "a number"));
    private static long Whole(ScriptCall c, int i) => c[i].AsWhole ?? (Numbers.Coerce(c[i], out var n, c.Meter) && n.AsWhole is { } whole ? whole : throw Bad(c, i, "a whole number"));
    private static long Whole(ScriptCall c, int i, long otherwise) => c[i].IsNil ? otherwise : Whole(c, i);
    private static Table TableAt(ScriptCall c, int i) => c[i].Tag as Table ?? throw Bad(c, i, "a table");
    private static ScriptString Text(ScriptCall c, int i) => c[i].Tag as ScriptString ?? (c[i].AsNumber is not null ? Numbers.ToText(c[i], c.Meter) : throw Bad(c, i, "a text"));
    private static ScriptString Text(ScriptCall c, int i, ScriptString otherwise) => c[i].IsNil ? otherwise : Text(c, i);
    private static void Need(ScriptCall c, int i) { if (i >= c.Count) throw Bad(c, i, "a value"); }
    /// <summary>Leaves the call to the part of the library in Lua with this name.</summary>
    private static void Fall(ScriptCall c, ScriptString helper) => c.Instead = (Closure)c.Machine.Helpers.Get(helper).Tag!;
    /// <summary>For messages. C# itself would write the minus sign of the player's country.</summary>
    private static string Shown(long number) => Numbers.Shown(number);
    private static bool IsPlain(Table t) => t.Metatable is null;

    // ---- basics

    private static readonly ScriptString ToTextHelper = ScriptString.Constant("tostring"), PairsHelper = ScriptString.Constant("pairs"), ItemHelper = ScriptString.Constant("next_item"), PrintHelper = ScriptString.Constant("print");

    private static void AddBasics()
    {
        Add("type", c => { Need(c, 0); c.Return(TypeNames[(int)c[0].Kind]); });
        Add("next", c => { var t = TableAt(c, 0); if (t.Next(c[1], out var key, out var value)) { c.Return(key); c.Return(value); } else c.Return(default(ScriptValue)); });
        Add("#next_item", c =>
        {
            var t = TableAt(c, 0); if (!IsPlain(t)) { Fall(c, ItemHelper); return; }
            long i = unchecked(Whole(c, 1) + 1); var value = t.Get(i); if (value.IsNil) c.Return(default(ScriptValue)); else { c.Return(i); c.Return(value); }
        });
        Add("pairs", c =>
        {
            if (!c.Machine.Metamethod(c[0], Meta.Pairs).IsNil) { Fall(c, PairsHelper); return; }
            TableAt(c, 0); c.Return(new ScriptValue(Next)); c.Return(c[0]); c.Return(default(ScriptValue));
        });
        Add("ipairs", c => { if (c[0].Tag is not Table) throw Bad(c, 0, "a table"); c.Return(new ScriptValue(NextItem)); c.Return(c[0]); c.Return(0); });
        Add("rawget", c => c.Return(TableAt(c, 0).Get(c[1])));
        Add("rawset", c => { TableAt(c, 0).Set(c[1], c[2]); c.Return(c[0]); });
        Add("rawequal", c => { Need(c, 1); c.Return(ScriptValue.Same(c[0], c[1], c.Meter)); });
        Add("rawlen", c => c.Return(c[0].Tag is Table t ? t.Count : c[0].Tag is ScriptString s ? s.Length : throw Bad(c, 0, "a table or a text")));
        Add("getmetatable", c =>
        {
            Need(c, 0); var meta = c[0].Tag is Table t ? t.Metatable : c[0].Tag is ScriptString ? c.Machine.TextMeta : null; if (meta is null) { c.Return(default(ScriptValue)); return; }
            var guard = meta.Metamethod(Meta.Guard); c.Return(guard.IsNil ? ScriptValue.Of(meta) : guard);
        });
        Add("setmetatable", c =>
        {
            var t = TableAt(c, 0); if (!c[1].IsNil || c.Count < 2) TableAt(c, 1);
            if (t.ReadOnly) throw new ScriptError($"'{t.HostName}' belongs to the game and can only be read"); if (!c.Machine.Metamethod(c[0], Meta.Guard).IsNil) throw new ScriptError("this table's metatable is protected ('__metatable') and cannot be changed");
            t.Metatable = c[1].Tag as Table; c.Return(c[0]);
        });
        Add("tostring", c => { Need(c, 0); if (c.Machine.Metamethod(c[0], Meta.ToText).IsNil) c.Return(ToText(c, c[0])); else Fall(c, ToTextHelper); });
        Add("tonumber", ToNumber);
        Add("select", c =>
        {
            if (c[0].Tag is ScriptString { Length: 1 } s && s.Bytes[0] == '#') { c.Return(c.Count - 1); return; }
            long n = Whole(c, 0); if (n < 0) n = c.Count + n; else if (n > c.Count) n = c.Count; if (n < 1) throw Bad(c, 0, "'#' or the number of an argument");
            c.Meter.Charge(c.Count - n >> 2); for (long i = n; i < c.Count; i++) c.Return(c[(int)i]);
        });
        Add("assert", c =>
        {
            Need(c, 0); if (!c[0].IsTrue) throw new ScriptError(Failed.ToString()) { Value = c.Count > 1 ? c[1] : ScriptValue.Of(Failed), Level = 0 };
            for (int i = 0; i < c.Count; i++) c.Return(c[i]);
        });
        Add("error", c => throw new ScriptError("error") { Value = c[0], Level = (int)Math.Clamp(Whole(c, 1, 1), 0, 1000) });
        Add("pcall", c => { }, 5, Special.Pcall);
        Add("xpcall", c => { }, 5, Special.Xpcall);
        Add("print", c =>
        {
            for (int i = 0; i < c.Count; i++) if (!c.Machine.Metamethod(c[i], Meta.ToText).IsNil) { Fall(c, PrintHelper); return; }
            var line = new System.Text.StringBuilder(); long length = 0;
            for (int i = 0; i < c.Count; i++)
            {
                var text = ToText(c, c[i]); c.Meter.Charge(text.Length); if ((length += text.Length) > c.Machine.Limits.TextLength) throw new ScriptError("this line is too long to print");
                if (i > 0) line.Append('\t'); line.Append(text.ToString());
            }
            c.Meter.Allocate(2 * length); c.Machine.Printed?.Invoke(line.ToString());
        }, 50);

        Add("#metafield", c => { var meta = c[0].Tag is Table t ? t.Metatable : null; c.Return(meta is null ? default : meta.Get(c[1])); });
        Add("#module", c =>
        {
            var name = Text(c, 0); var value = ((Table)c.Machine.Helpers.Get(Modules).Tag!).Get(name);
            if (value.Tag == Natives["#module"]) throw new ScriptError($"'{name}' is being loaded already: two files need each other, or it stopped with an error the first time"); c.Return(value);
        });
        Add("#load_module", c =>
        {
            var name = Text(c, 0); string asked = name.Length <= 100 ? name.ToString() : ""; bool good = asked.Length > 0 && asked[0] is not ('.' or '/') && !asked.Contains("..") && !asked.Contains("//") && asked[^1] is not ('.' or '/');
            foreach (char letter in asked) good &= char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-' or '.' or '/';
            if (!good) throw new ScriptError($"{name.Quoted()} cannot be the name of a module: use letters, digits, '_' and '-', with '.' or '/' between folders");
            Closure? main; try { main = c.Machine.LoadModule(asked); } catch (ScriptException e) { throw new ScriptError(e.Problem.File is null ? e.Problem.Message : $"{e.Problem.File}:{e.Problem.Line}: {e.Problem.Message}") { Level = 0 }; }
            if (main is null) throw new ScriptError($"there is no module '{asked}'"); ((Table)c.Machine.Helpers.Get(Modules).Tag!).Put(name, Natives["#module"]); c.Return(new ScriptValue(main));
        }, 100);
        Add("#keep_module", c => { var value = c[1].IsNil ? true : c[1]; ((Table)c.Machine.Helpers.Get(Modules).Tag!).Put(c[0], value); c.Return(value); });

        Add("coroutine.create", c =>
        {
            if (c[0].Tag is not Function) throw Bad(c, 0, "a function"); var made = c.Machine.NewCoroutine(); made.Room(1, c.Meter, c.Machine.Limits.StackValues);
            made.Stack[0] = c[0]; made.Pending = 1; c.Return(new ScriptValue(made));
        }, 20);
        Add("coroutine.resume", c => { }, 5, Special.Resume);
        Add("#resume_wrapped", c => { }, 5, Special.Wrapped);
        Add("coroutine.yield", c => { }, 5, Special.Yield);
        Add("coroutine.status", c => c.Return(StatusNames[(int)(c[0].Tag as Coroutine ?? throw Bad(c, 0, "a coroutine")).Status]));
        Add("coroutine.running", c => { var (now, isMain) = c.Machine.RunningCoroutine; c.Return(new ScriptValue(now)); c.Return(isMain); });
        Add("coroutine.isyieldable", c => c.Return(!c.Machine.RunningCoroutine.IsMain));
        Add("coroutine.close", c =>
        {
            var other = c[0].Tag as Coroutine ?? throw Bad(c, 0, "a coroutine"); if (other.Status is CoroutineStatus.Running or CoroutineStatus.Normal) throw new ScriptError("a coroutine cannot be closed while it is running");
            other.Die(); c.Return(true);
        });
    }
    private static readonly ScriptString[] TypeNames = Array.ConvertAll(new[] { "nil", "boolean", "number", "string", "table", "function", "thread" }, ScriptString.Constant);
    private static readonly ScriptString[] StatusNames = Array.ConvertAll(new[] { "suspended", "running", "normal", "dead" }, ScriptString.Constant);

    /// <summary><c>tostring</c> of something without a metamethod for it. Tables and functions have the number they were made with, never an address.</summary>
    private static ScriptString ToText(ScriptCall c, in ScriptValue value)
    {
        if (value.Tag is ScriptString s) return s;
        if (value.AsNumber is not null) return Numbers.ToText(value, c.Meter);
        if (value.Tag is null) return NilText;
        if (value.AsBoolean is { } truth) return truth ? TrueText : FalseText;
        string kind = value.TypeName; if (c.Machine.Metamethod(value, Meta.Name).Tag is ScriptString { Length: < 200 } name) kind = name.ToString();
        return ScriptString.Create(value.Tag is Native native ? "function: builtin: " + native.Name
            : $"{kind}: 0x{(value.Tag is Table t ? t.Id : value.Tag is Function f ? f.Id : ((Coroutine)value.Tag!).Id):x8}", c.Meter);
    }
    private static readonly ScriptString NilText = TypeNames[(int)ScriptKind.Nil], TrueText = ScriptString.Constant("true"), FalseText = ScriptString.Constant("false");

    private static void ToNumber(ScriptCall c)
    {
        Need(c, 0);
        if (c[1].IsNil) { c.Return(Numbers.Coerce(c[0], out var number, c.Meter) ? number : default); return; }
        long numberBase = Whole(c, 1); var text = c[0].Tag as ScriptString ?? throw Bad(c, 0, "a text (because there is a base)"); if (numberBase is < 2 or > 36) throw Bad(c, 1, "a base from 2 to 36");
        c.Meter.Charge(text.Length >> 2); var s = text.Bytes.AsSpan().Trim(" \t\n\r\v\f"u8); bool negative = s.Length > 0 && s[0] == '-'; if (negative) s = s[1..];
        long value = 0; bool good = s.Length > 0;
        foreach (byte letter in s) { int digit = char.IsAsciiDigit((char)letter) ? letter - '0' : char.IsAsciiLetter((char)letter) ? (letter | 32) - 'a' + 10 : 99; good &= digit < numberBase; value = unchecked(value * numberBase + digit); }
        c.Return(good ? unchecked(negative ? -value : value) : default(ScriptValue));
    }
}
