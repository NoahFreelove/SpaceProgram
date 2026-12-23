using System;
using System.Collections.Generic;

namespace Game.Scripting;

/// <summary>One mod's scripts: their variables, their functions and what they are doing. Nothing is shared between two machines.</summary>
/// <remarks>
/// Give it the functions of the game, <see cref="Load"/> the source, and run it in one or more <see cref="ScriptTask"/>s. A machine
/// may only be used by one thread at a time.
/// <para>Files: this one is the outside and the memory; Execute runs instructions; Calls enters and leaves functions, coroutines and errors;
/// Operators does what is not simple about an instruction; Messages finds words for mistakes; Saves writes and reads the whole.</para>
/// </remarks>
public sealed partial class ScriptMachine
{
    private const int Spare = 6; // room above a function's registers for calling a metamethod

    internal readonly Meter Meter; internal readonly ScriptCall Call; internal readonly ScriptHost Host;
    // These three change only when a save is loaded.
    internal Table Globals { get; private set; }
    internal Table TextMeta { get; private set; }
    /// <summary>The parts of the library that are written in Lua, for the parts in C# to fall back on.</summary>
    internal Table Helpers { get; private set; }
    internal ulong RandomState;
    internal readonly Patterns Patterns; internal readonly Names Names = new(Library.Names);
    private readonly List<Chunk> _chunks = []; private readonly List<ScriptTask> _tasks = []; private readonly Dictionary<string, ScriptFields> _fields = new(StringComparer.Ordinal);
    private readonly Func<string, string?>? _findModule;
    private long _objects;
    private int _lastId, _countNumber, _coroutines, _nextCoroutineCount, _sourceLength;
    private ScriptTask? _running; private bool _inHost, _isReading;
    private ScriptValue[] _carried = new ScriptValue[ScriptCall.FirstResults]; private int _carriedCount;
    private readonly List<HeapObject> _found = [];

    public ScriptLimits Limits { get; }
    /// <summary>For the game's functions: whose script this is. Scripts cannot see it.</summary>
    public object? Owner { get; set; }
    /// <summary>What <c>print</c> writes, a line at a time.</summary>
    public Action<string>? Printed { get; set; }
    public IReadOnlyList<ScriptTask> Tasks => _tasks;
    /// <summary>Bytes counted since everything was last gone through, and what was found then. Never less than what the script holds.</summary>
    public long MemoryCounted => Meter.Allocated;
    /// <summary>For tests: how often everything has been gone through.</summary>
    internal int Counts => _countNumber;

    /// <param name="seed">For <c>math.random</c>. The same seed gives the same numbers.</param>
    /// <param name="findModule">Gives the source of a module that a script asks for with <c>require</c>, or null if there is none. It only ever
    /// gets names of letters, digits, '_', '-', and '.' or '/' between them.</param>
    public ScriptMachine(ScriptHost? host = null, ScriptLimits? limits = null, long seed = 0, Func<string, string?>? findModule = null)
    {
        Host = host ?? new(); Limits = limits ?? new(); ArgumentOutOfRangeException.ThrowIfLessThan(Limits.Memory, 256 << 10);
        _findModule = findModule; RandomState = (ulong)seed; _nextCoroutineCount = Limits.Coroutines;
        Meter = new(Limits.Memory, CountMemory) { LongestText = Limits.TextLength }; Call = new(this, Meter); Patterns = new(this);
        Globals = NewTable(); TextMeta = NewTable(); Helpers = NewTable(); Library.Open(this); AddHost(); Meter.IsStrict = false;
    }

    internal (Coroutine Now, bool IsMain) RunningCoroutine => (_running!.Current!, _running.Current!.Resumer is null);
    internal int NextId() => unchecked(++_lastId);
    internal Table NewTable(int items = 0, int nodes = 0) => new(Meter, NextId(), items, nodes);
    internal Cell NewCell(in ScriptValue value) { Meter.Allocate(Cell.Size); return new() { Value = value }; }
    internal Closure NewClosure(Prototype code, Cell[] outer) { Meter.Allocate(Closure.Size(outer.Length)); return new(code, outer, NextId()); }

    // ---- what the game offers

    private void AddHost()
    {
        foreach (var (name, fields) in Host.Tables)
        {
            var table = HostTable(name); var names = Array.ConvertAll(fields, f => ScriptValue.Of(Names[f])); foreach (var f in names) table.Put(f, false);
            _fields[name] = new(table, names);
        }
        foreach (var f in Host.Functions)
        {
            int dot = f.Name.LastIndexOf('.'); (dot < 0 ? Globals : HostTable(f.Name[..dot])).Put(Names[f.Name[(dot + 1)..]], f);
        }
    }
    private Table HostTable(string name)
    {
        var table = Globals; int from = 0;
        while (from <= name.Length)
        {
            int dot = name.IndexOf('.', from); if (dot < 0) dot = name.Length;
            var key = Names[name[from..dot]];
            if (table.Get(key).Tag is not Table inner) { inner = NewTable(); inner.ReadOnly = true; inner.HostName = name[..dot]; table.Put(key, inner); }
            table = inner; from = dot + 1;
        }
        return table;
    }
    /// <summary>A table made with <see cref="ScriptHost.Table"/>, to fill in before the script runs.</summary>
    public ScriptFields Fields(string table) => _fields[table];

    // ---- for the game

    /// <summary>What goes wrong in there is the game's mistake and comes out of <see cref="ScriptTask.Run"/>, like one in its functions.</summary>
    internal void Print(string line) { _inHost = true; Printed?.Invoke(line); _inHost = false; }

    /// <summary>Compiles a source text and gives its main function, ready for <see cref="ScriptTask.Start"/>. Throws a <see cref="ScriptException"/>
    /// that says what is wrong with the text.</summary>
    /// <param name="name">How messages call it, such as <c>ascent.lua</c>.</param>
    public ScriptValue Load(string name, string text)
    {
        CheckIsStill(); Meter.IsStrict = true;
        try { return ScriptValue.Of(NewClosure(AddChunk(name, text).Main, [])); }
        finally { Meter.IsStrict = false; }
    }
    internal void CheckIsStill() { if (_running is not null) throw new InvalidOperationException("This cannot be done by a function that a script of the same machine has called: the script has to stop first."); }

    private Chunk AddChunk(string name, string text)
    {
        ScriptException TooMuch(string why) => new(new(ScriptErrorKind.Syntax, why, name, 0, null, []));
        if (text.Length > Limits.SourceLength - _sourceLength) throw TooMuch($"the program is too long: more than {Numbers.Grouped(Limits.SourceLength)} characters in all its files");
        try { var chunk = Compiler.Compile(name, text, false, Meter, Names); _sourceLength += text.Length; _chunks.Add(chunk); return chunk; }
        catch (ScriptError e) { throw TooMuch(e.Kind == ScriptErrorKind.Memory ? $"the program does not fit into the {Numbers.Grouped(Limits.Memory / 1024)} KB of memory that a script has, together with what the script holds already" : e.Message); }
        finally { Meter.Unfinished = 0; }
    }
    internal Closure? LoadModule(string name)
    {
        string? text; _inHost = true; text = _findModule?.Invoke(name); _inHost = false; if (text is null) return null;
        Meter.Charge(4L * text.Length); return NewClosure(AddChunk(name, text).Main, []);
    }

    /// <summary>Something that can run beside others of the same machine: the main part, or the answer to an event. It can be used again and again.</summary>
    /// <param name="name">For the game, to find it in <see cref="Tasks"/> after loading a save.</param>
    public ScriptTask NewTask(string name) { var task = new ScriptTask(this, name, new(NextId()) { Status = CoroutineStatus.Dead }); Meter.Allocate(Coroutine.ObjectBytes); _tasks.Add(task); return task; }
    public void Remove(ScriptTask task) { task.Stop(); _tasks.Remove(task); }

    public ScriptValue GetGlobal(string name) => Globals.Get(ScriptString.Constant(name));
    public void SetGlobal(string name, in ScriptValue value) => Globals.Put(ScriptString.Create(name, Meter), value);
    public ScriptValue Text(string text) => ScriptValue.Of(ScriptString.Create(text, Meter));
    /// <summary>An empty table, for a function of the game that gives back more than one thing at a time.</summary>
    public ScriptValue EmptyTable() => ScriptValue.Of(NewTable());
    /// <summary>A field of a table, or nil. Metamethods are not asked, so no script runs.</summary>
    public ScriptValue Get(in ScriptValue table, in ScriptValue key) => table.Tag is Table t ? t.Get(key) : default;
    public ScriptValue Get(in ScriptValue table, string key) => table.Tag is Table t ? t.Get(ScriptString.Constant(key)) : default;
    /// <param name="key">Anything but nil and nan.</param>
    public void Set(in ScriptValue table, in ScriptValue key, in ScriptValue value) => ((Table)table.Tag!).Put(key, value);
    public void Set(in ScriptValue table, string key, in ScriptValue value) => ((Table)table.Tag!).Put(ScriptString.Create(key, Meter), value);
    /// <summary>What <c>#</c> gives for a table without metamethods.</summary>
    public int Length(in ScriptValue table) => (table.Tag as Table)?.Count ?? 0;

    /// <summary>The sixty-four random bits that come next.</summary>
    internal ulong NextRandom()
    {
        ulong z = RandomState += 0x9E3779B97F4A7C15; z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9; z = (z ^ z >> 27) * 0x94D049BB133111EB; return z ^ z >> 31;
    }

    // ---- memory

    internal Coroutine NewCoroutine()
    {
        // Like the memory: counted up only, and when it looks like too many, the ones that nobody can reach any more are forgotten.
        if (++_coroutines > _nextCoroutineCount)
        {
            Meter.Allocated = CountMemory();
            if (++_coroutines > Limits.Coroutines)
            {
                Meter.Charge(Meter.Allocated >> 6); // the next one may be refused just the same
                throw ScriptError.Limit($"more than {Numbers.Grouped(Limits.Coroutines)} coroutines at the same time. Let some of them finish before starting more");
            }
            _nextCoroutineCount = _coroutines + Limits.Coroutines;
        }
        // Every new coroutine pays its share of the next count, which takes as long as there are things to count.
        Meter.Charge(_objects >> 6); Meter.Allocate(Coroutine.ObjectBytes); return new(NextId());
    }

    /// <summary>Goes through everything the script can reach and adds up its bytes. It frees nothing, that is .NET's work; but whatever is not
    /// found here can also not be found by .NET, because this follows every reference there is. A list and not recursion, so a long
    /// chain of tables is no danger.</summary>
    internal long CountMemory()
    {
        if (_isReading) return long.MaxValue / 2; // a save that holds this much is refused
        _countNumber++; _found.Clear(); _coroutines = 0; long bytes = 16L * (_carried.Length + Call.Results.Length); foreach (var c in _chunks) bytes += c.Bytes;
        Find(Globals); Find(TextMeta); Find(Helpers); foreach (var t in _tasks) { bytes += t.Bytes; Find(t.Root); if (t.Current is not null) Find(t.Current); foreach (var v in t.Results) Find(v); }
        foreach (var v in _carried.AsSpan(0, _carriedCount)) Find(v); _carried.AsSpan(_carriedCount).Clear();
        foreach (var v in Call.Results.AsSpan(0, Call.Returned)) Find(v); Call.Results.AsSpan(Call.Returned).Clear();
        _objects = 0;
        while (_found.Count > 0)
        {
            var o = _found[^1]; _found.RemoveAt(_found.Count - 1); _objects++;
            switch (o)
            {
                case ScriptString s: bytes += ScriptString.Overhead + s.Length; break;
                case Table t:
                    bytes += t.Bytes; if (t.Metatable is not null) Find(t.Metatable); foreach (ref readonly var v in t.Items.AsSpan(0, t.Count)) Find(v);
                    foreach (ref readonly var n in t.Nodes.AsSpan(0, t.Used)) { Find(n.Key); Find(n.Value); }
                    break;
                case Closure c: bytes += Closure.Size(c.Outer.Length); foreach (var cell in c.Outer) Find(cell); break;
                case Cell c: bytes += Cell.Size; Find(c.Value); break;
                case Coroutine c:
                    bytes += c.Bytes; if (c.Status != CoroutineStatus.Dead) _coroutines++; if (c.Resumer is not null) Find(c.Resumer);
                    // What is above the end is left over. It is wiped, so that it is truly gone, and so that a machine from a save counts the same.
                    int end = c.End; foreach (ref readonly var v in c.Stack.AsSpan(0, end)) Find(v); c.Stack.AsSpan(end).Clear();
                    foreach (ref readonly var f in c.Frames.AsSpan(0, c.Depth)) if (f.Function is not null) Find(f.Function);
                    c.Frames.AsSpan(c.Depth).Clear(); break;
            }
        }
        // A few large tables take as long as many small ones.
        _objects = Math.Max(_objects, bytes >> 8); return bytes;
    }
    private void Find(in ScriptValue value) { if (value.Tag is HeapObject o) Find(o); }
    private void Find(HeapObject o)
    {
        if (o is Native or ScriptString { Fixed: true } || o.Counted == _countNumber) return;
        o.Counted = _countNumber; _found.Add(o);
    }
}
