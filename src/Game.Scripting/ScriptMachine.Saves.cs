using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Game.Scripting;

/// <summary>What came of loading a save.</summary>
public sealed class ScriptRestored(ScriptMachine machine, bool isExact, string? reason)
{
    public ScriptMachine Machine => machine;
    /// <summary>True: every task stands exactly where it stood. False: the program is no longer the same, so only the table
    /// <c>storage</c> was carried over; load the program into the machine and start it from its beginning.</summary>
    public bool IsExact => isExact;
    /// <summary>Why it is not exact.</summary>
    public string? Reason => reason;
}

/// <remarks>
/// A save holds everything a script can reach, as a numbered list of objects that refer to each other by number. It does not hold any
/// instructions: the program is compiled from its source again, so there is no way to bring made-up instructions in.
/// <para>The bytes are not trusted. Every number is checked against what is there before it is used, everything made is counted like
/// the script's own memory, and what still fits together wrongly ends the script with an error when it runs.</para>
/// </remarks>
public sealed partial class ScriptMachine
{
    private const uint Magic = 0x4C534D01; // the last byte is the version of the format
    private enum Saved : byte { Text, Constant, FixedText, Table, HostTable, Closure, Native, Cell, Coroutine }

    // ---- writing

    private sealed class Writer
    {
        private byte[] _bytes = new byte[4096]; private int _length;
        internal readonly Dictionary<HeapObject, int> Numbers = new(ReferenceEqualityComparer.Instance); internal readonly List<HeapObject> Objects = [];
        private Span<byte> Room(int count)
        {
            if (_length + count > _bytes.Length) Array.Resize(ref _bytes, Math.Max(_length + count, _bytes.Length * 2));
            _length += count; return _bytes.AsSpan(_length - count, count);
        }
        internal void Byte(int value) => Room(1)[0] = (byte)value;
        internal void Count(long value) { ulong v = (ulong)value; while (v >= 128) { Byte((int)(v | 128)); v >>= 7; } Byte((int)v); }
        internal void Signed(long value) => Count(value << 1 ^ value >> 63);
        internal void Fixed(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Room(8), value);
        internal void Bytes(ReadOnlySpan<byte> value) { Count(value.Length); value.CopyTo(Room(value.Length)); }
        internal void Text(string? value) { Byte(value is null ? 0 : 1); if (value is not null) Bytes(Encoding.UTF8.GetBytes(value)); }
        internal void Reference(HeapObject? o) => Count(o is null ? 0 : Number(o) + 1);
        internal int Number(HeapObject o)
        {
            if (Numbers.TryGetValue(o, out int known)) return known;
            Objects.Add(o); return Numbers[o] = Objects.Count - 1;
        }
        internal void Value(in ScriptValue v)
        {
            if (v.Tag is null) Byte(0); else if (v.Tag == ScriptValue.Yes) Byte(1); else if (v.Tag == ScriptValue.No) Byte(2);
            else if (v.Tag == ScriptValue.Whole) { Byte(3); Signed(v.Bits); }
            else if (v.Tag == ScriptValue.Real) { Byte(4); Fixed((ulong)(double.IsNaN(v.Double) ? BitConverter.DoubleToInt64Bits(double.NaN) : v.Bits)); }
            else { Byte(5); Count(Number((HeapObject)v.Tag)); }
        }
        internal void Values(ReadOnlySpan<ScriptValue> values) { Count(values.Length); foreach (ref readonly var v in values) Value(v); }
        internal ReadOnlySpan<byte> Written => _bytes.AsSpan(0, _length);
    }

    /// <summary>Everything about this machine as bytes, for <see cref="Restore"/>. Not while it runs.</summary>
    public byte[] Save()
    {
        CheckIsStill();
        var constants = new Dictionary<ScriptString, (int, int, int)>(ReferenceEqualityComparer.Instance);
        for (int c = 0; c <= _chunks.Count; c++)
            for (int p = 0; p < ChunkAt(c).All.Count; p++) for (int k = 0; k < ChunkAt(c).All[p].Constants.Length; k++) if (ChunkAt(c).All[p].Constants[k].Tag is ScriptString s) constants.TryAdd(s, (c, p, k));
        // The bodies come first, because writing them is what finds the objects.
        var body = new Writer(); body.Reference(Globals); body.Reference(TextMeta); body.Reference(Helpers); body.Count(_tasks.Count);
        foreach (var t in _tasks) WriteTask(body, t);
        for (int i = 0; i < body.Objects.Count; i++) WriteObject(body, body.Objects[i]);

        var head = new Writer(); head.Fixed(Library.Code.Fingerprint); head.Count(_chunks.Count);
        foreach (var c in _chunks) { head.Text(c.Name); head.Fixed(c.Fingerprint); }
        head.Fixed(RandomState); head.Signed(_lastId); head.Count(_coroutines); head.Count(_nextCoroutineCount); head.Count(_objects); head.Count(Meter.Allocated); head.Count(Meter.NextCount); head.Count(_debt);
        head.Count(body.Objects.Count);
        foreach (var o in body.Objects)
            switch (o)
            {
                case ScriptString s when constants.TryGetValue(s, out var place): head.Byte((int)Saved.Constant); head.Count(place.Item1); head.Count(place.Item2); head.Count(place.Item3); head.Bytes(s.Bytes); break;
                case ScriptString s: head.Byte((int)(s.Fixed ? Saved.FixedText : Saved.Text)); head.Bytes(s.Bytes); break;
                case Table { HostName: { } name }: head.Byte((int)Saved.HostTable); head.Text(name); break;
                case Table t: head.Byte((int)Saved.Table); head.Signed(t.Id); break;
                case Closure c: head.Byte((int)Saved.Closure); head.Signed(c.Id); head.Count(c.Code.Chunk.IsLibrary ? 0 : _chunks.IndexOf(c.Code.Chunk) + 1); head.Count(c.Code.Index); break;
                case Native n: head.Byte((int)Saved.Native); head.Text(n.Name); break;
                case Cell: head.Byte((int)Saved.Cell); break;
                case Coroutine c: head.Byte((int)Saved.Coroutine); head.Signed(c.Id); break;
            }
        var h = head.Written; var b = body.Written; var all = new byte[12 + h.Length + b.Length]; BinaryPrimitives.WriteUInt32LittleEndian(all, Magic); h.CopyTo(all.AsSpan(12)); b.CopyTo(all.AsSpan(12 + h.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(all.AsSpan(4), Checksum(all.AsSpan(12))); return all;
    }
    private Chunk ChunkAt(int number) => number == 0 ? Library.Code : _chunks[number - 1];

    /// <summary>Against accidents only: whoever wants to can work it out.</summary>
    internal static ulong Checksum(ReadOnlySpan<byte> bytes) { ulong h = 14695981039346656037; foreach (byte b in bytes) h = (h ^ b) * 1099511628211 ^ h >> 47; return h; }

    private static void WriteTask(Writer to, ScriptTask t)
    {
        to.Text(t.Name); to.Byte((int)t.Status); to.Reference(t.Root); to.Reference(t.Current); to.Count(t.Capacity); to.Values(t.Results); to.Text(t.WaitingFor); to.Signed(t.WaitNote);
        to.Byte(t.Problem is null ? 0 : 1); if (t.Problem is not { } p) return;
        to.Byte((int)p.Kind); to.Text(p.Message); to.Text(p.File); to.Count(p.Line); to.Text(p.SourceLine); to.Count(p.Trace.Count); foreach (string step in p.Trace) to.Text(step);
    }

    private void WriteObject(Writer to, HeapObject o)
    {
        switch (o)
        {
            case Table { HostName: { } name } t:
                // The functions in it come from the game each time. What the game had filled in is kept, so nothing changes if it is slow to fill it in again.
                string[] fields = Host.Tables.Find(h => h.Name == name).Fields ?? []; to.Count(fields.Length); foreach (string f in fields) to.Value(t.Get(ScriptString.Constant(f))); break;
            case Table t:
                to.Reference(t.Metatable); to.Count(t.Absent); to.Count(t.Items.Length); to.Values(t.Items.AsSpan(0, t.Count)); to.Count(t.Nodes.Length); to.Count(t.Used);
                foreach (ref readonly var n in t.Nodes.AsSpan(0, t.Used)) { to.Value(n.Key); to.Value(n.Value); }
                break;
            case Closure c: to.Count(c.Outer.Length); foreach (var cell in c.Outer) to.Reference(cell); break;
            case Cell c: to.Value(c.Value); break;
            case Coroutine c:
                to.Byte((int)c.Status); to.Reference(c.Resumer); to.Count(c.Pending); to.Count(c.Stack.Length); to.Values(c.Stack.AsSpan(0, c.End)); to.Count(c.Frames.Length); to.Count(c.Depth);
                foreach (ref readonly Frame f in c.Frames.AsSpan(0, c.Depth))
                {
                    to.Reference(f.Function); to.Byte((int)f.Marker); to.Byte((int)f.After); to.Count(f.Base); to.Count(f.Next); to.Count(f.Slot); to.Count(f.Top); to.Count(f.Extra); to.Count(f.Joined);
                    to.Count(f.Return); to.Signed(f.Wanted); to.Signed(f.Target);
                }
                break;
        }
    }

    // ---- reading

    private static ScriptSaveException Broken(string what) => new($"This save of a script is damaged ({what}).");

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _rest = bytes;
        internal readonly int Left => _rest.Length;
        private ReadOnlySpan<byte> Take(long count) { if (count < 0 || count > _rest.Length) throw Broken("it ends too early"); var taken = _rest[..(int)count]; _rest = _rest[(int)count..]; return taken; }
        internal byte Byte() => Take(1)[0];
        internal byte Byte(int most) { byte b = Byte(); return b <= most ? b : throw Broken("an unknown mark"); }
        internal ulong Number() { ulong v = 0; for (int shift = 0; shift < 64; shift += 7) { byte b = Byte(); v |= (ulong)(b & 127) << shift; if (b < 128) return v; } throw Broken("a number is too long"); }
        internal long Signed() { ulong v = Number(); return (long)(v >> 1) ^ -(long)(v & 1); }
        internal int Small(long most) { ulong v = Number(); return v <= (ulong)most && v <= int.MaxValue ? (int)v : throw Broken("a number is too large"); }
        /// <summary>How many things follow, each of at least one byte.</summary>
        internal int Count() => Small(_rest.Length);
        internal long Long(long most) { ulong v = Number(); return v <= (ulong)most ? (long)v : throw Broken("a number is too large"); }
        internal ulong Fixed() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        internal ReadOnlySpan<byte> Bytes() => Take(Small(int.MaxValue));
        internal string? Text() => Byte(1) == 0 ? null : Encoding.UTF8.GetString(Bytes());
    }

    private struct Shell { internal Saved Kind; internal HeapObject? Object; }

    /// <summary>Makes a machine from what <see cref="Save"/> wrote. Throws a <see cref="ScriptSaveException"/> if the bytes are not such a save.</summary>
    /// <param name="findText">Gives the source for each name that was given to <see cref="Load"/>.</param>
    /// <param name="findModule">As for the constructor.</param>
    public static ScriptRestored Restore(ReadOnlySpan<byte> save, Func<string, string?> findText, ScriptHost? host = null, ScriptLimits? limits = null, Func<string, string?>? findModule = null)
    {
        if (save.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(save) is var magic && magic >> 8 != Magic >> 8) throw new ScriptSaveException("This is not the save of a script.");
        if (magic != Magic) throw new ScriptSaveException("This save of a script was made by another version of the game.");
        if (BinaryPrimitives.ReadUInt64LittleEndian(save[4..]) != Checksum(save[12..])) throw Broken("its checksum is wrong");
        // Nothing that a script can hold takes more bytes in a save than in memory, and it holds twice the limit at most.
        if (save.Length > 4 * (limits ??= new()).Memory) throw Broken("it is too long");
        try
        {
            string? reason = null; var machine = new ScriptMachine(host, limits, 0, findModule);
            try { machine.ReadAll(new(save[12..]), findText, ref reason); if (reason is null) return new(machine, true, null); }
            catch (ScriptError) { throw Broken("it holds more than a script may"); }
            // The program has changed. Read it all once more, and keep only what is plain data.
            machine = new(host, limits, 0, findModule); try { machine.ReadAll(new(save[12..]), null, ref reason); } catch (ScriptError) { throw Broken("it holds more than a script may"); }
            return new(machine, false, reason);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidCastException or NullReferenceException or OverflowException) { throw Broken("its parts do not fit together"); }
    }

    /// <param name="findText">Null to read only the storage.</param>
    /// <param name="reason">Set, and nothing else done, if the program is not the one that was saved.</param>
    private void ReadAll(Reader from, Func<string, string?>? findText, ref string? reason)
    {
        _isReading = Meter.IsStrict = true; Meter.Left = 100_000_000; Meter.NextCount = Limits.Memory * 4; bool exact = findText is not null; ulong library = from.Fixed(); int chunks = from.Count(); if (exact && library != Library.Code.Fingerprint) { reason = "the script engine has changed"; return; }
        for (int i = 0; i < chunks; i++)
        {
            string name = from.Text() ?? throw Broken("a file has no name"); ulong print = from.Fixed(); if (!exact) continue;
            // Modules are looked for where scripts look for them, everything else is the game's.
            string? text = findText!(name) ?? _findModule?.Invoke(name); if (text is null) { reason = $"{name} is no longer there"; return; }
            try { if (AddChunk(name, text).Fingerprint == print) continue; } catch (ScriptException) { }
            reason = $"{name} has changed"; return;
        }
        ulong random = from.Fixed(); int lastId = (int)from.Signed(), coroutines = from.Small(Limits.Coroutines * 3L), nextCoroutines = from.Small(Limits.Coroutines * 3L); long objects = from.Long(Limits.Memory), allocated = from.Long(Limits.Memory * 4), nextCount = from.Long(Limits.Memory * 2), debt = from.Long(1L << 28);

        // First every object as an empty shell, so that they can refer to each other in any order.
        int things = from.Count(); if (things > Limits.Memory / 8) throw Broken("a number is too large"); var shells = new Shell[things]; var hostTables = new Dictionary<string, Table>(StringComparer.Ordinal); FindHostTables(Globals, hostTables);
        for (int i = 0; i < shells.Length; i++)
        {
            ref Shell s = ref shells[i]; s.Kind = (Saved)from.Byte((int)Saved.Coroutine);
            switch (s.Kind)
            {
                case Saved.Text: s.Object = ScriptString.Create(from.Bytes(), Meter); break;
                // What belongs to the program or the engine is there already. Anything else is counted, whatever the save says.
                case Saved.FixedText: { var bytes = from.Bytes(); s.Object = Names.Known(bytes) ?? ScriptString.Create(bytes, Meter); break; }
                case Saved.Constant:
                {
                    int c = from.Small(int.MaxValue), p = from.Small(int.MaxValue), k = from.Small(int.MaxValue); var bytes = from.Bytes(); if (!exact) { s.Object = ScriptString.Create(bytes, Meter); break; }
                    if (c > _chunks.Count || p >= ChunkAt(c).All.Count || k >= ChunkAt(c).All[p].Constants.Length) throw Broken("an unknown constant");
                    s.Object = ChunkAt(c).All[p].Constants[k].Tag as ScriptString ?? throw Broken("an unknown constant"); break;
                }
                case Saved.Table: s.Object = new Table(Meter, (int)from.Signed()); break;
                case Saved.HostTable: { string name = from.Text() ?? ""; if (!exact) break; if (hostTables.TryGetValue(name, out var t)) s.Object = t; else { reason = $"the game no longer has '{name}'"; return; } break; }
                case Saved.Closure:
                {
                    int id = (int)from.Signed(), c = from.Small(int.MaxValue), p = from.Small(int.MaxValue); if (!exact) break;
                    if (c > _chunks.Count || p >= ChunkAt(c).All.Count) throw Broken("an unknown function");
                    var code = ChunkAt(c).All[p]; Meter.Allocate(Closure.Size(code.Outer.Length)); s.Object = new Closure(code, new Cell[code.Outer.Length], id); break;
                }
                case Saved.Native:
                {
                    string name = from.Text() ?? ""; if (!exact) break;
                    if (Library.All.TryGetValue(name, out var native) || (native = Host.Functions.Find(f => f.Name == name)) is not null) s.Object = native; else { reason = $"the game no longer has '{name}'"; return; }
                    break;
                }
                case Saved.Cell: if (exact) s.Object = NewCell(default); break;
                case Saved.Coroutine: { int id = (int)from.Signed(); if (exact) { Meter.Allocate(Coroutine.ObjectBytes); s.Object = new Coroutine(id); } break; }
            }
        }

        var globals = Refer<Table>(ref from, shells, true)!; var textMeta = Refer<Table>(ref from, shells, true)!; var helpers = Refer<Table>(ref from, shells, true)!;
        int tasks = from.Count(); for (int i = 0; i < tasks; i++) ReadTask(ref from, shells, exact);
        for (int i = 0; i < shells.Length; i++) { ReadObject(ref from, shells, shells[i], exact); if (Meter.Left < 0) throw Broken("a table"); } // keys made to collide
        if (from.Left > 0) throw Broken("there is something after its end");
        _isReading = Meter.IsStrict = false; Meter.Left = 0; Meter.NextCount = Limits.Memory * 2;
        if (!exact) { if (globals.Get(Library.Storage).Tag is Table storage) Globals.Put(Library.Storage, storage); }
        else
        {
            CheckCoroutines(shells); Globals = globals; TextMeta = textMeta; Helpers = helpers; RandomState = random; _lastId = lastId; _debt = debt;
            // These may be made up, but not for long: when the sum gets to the next count, which is at most twice the limit, the truth comes out.
            Meter.Allocated = allocated; Meter.NextCount = nextCount; _coroutines = coroutines; _nextCoroutineCount = nextCoroutines; _objects = objects; return;
        }
        Meter.Allocated = CountMemory(); if (Meter.Allocated > Limits.Memory) throw Broken("it holds more than a script may");
    }

    private static T? Refer<T>(ref Reader from, Shell[] shells, bool needed = false) where T : HeapObject
    {
        int number = from.Small(shells.Length); if (number == 0) return needed ? throw Broken("something is missing") : null;
        return shells[number - 1].Object switch { T found => found, null => needed ? throw Broken("something is missing") : null, _ => throw Broken("a thing of the wrong kind") };
    }

    /// <param name="inStack">Only there can cells be, where variables that functions share are kept.</param>
    private static ScriptValue ReadValue(ref Reader from, Shell[] shells, bool inStack = false)
    {
        switch (from.Byte(5))
        {
            case 0: return default;
            case 1: return true;
            case 2: return false;
            case 3: return from.Signed();
            case 4: return BitConverter.Int64BitsToDouble((long)from.Fixed());
            default: var shell = shells[from.Small(shells.Length - 1)]; return shell.Kind == Saved.Cell && !inStack ? throw Broken("a thing of the wrong kind") : new(shell.Object);
        }
    }

    private void ReadObject(ref Reader from, Shell[] shells, in Shell shell, bool exact)
    {
        switch (shell.Kind)
        {
            case Saved.Table:
            {
                var t = (Table)shell.Object!; var meta = Refer<Table>(ref from, shells); uint absent = (uint)from.Small(int.MaxValue); int room = from.Small(int.MaxValue), count = from.Count(); if (exact && count > room) throw Broken("a table");
                // Without the program, metatables have lost their functions; a table is better without one than with half of one.
                if (!exact)
                {
                    for (int i = 1; i <= count; i++) t.Put(i, ReadValue(ref from, shells));
                    from.Small(int.MaxValue); count = from.Count(); for (int i = 0; i < count; i++) { var key = ReadValue(ref from, shells); var value = ReadValue(ref from, shells); if (!key.IsNil) t.Put(key, value); if (Meter.Left < 0) return; }
                    break;
                }
                if (room > 0) Meter.Allocate(Table.ArrayBytes + (long)Table.ItemBytes * room); var items = new ScriptValue[room]; for (int i = 0; i < count; i++) items[i] = ReadValue(ref from, shells);
                room = from.Small(1 << 30); int used = from.Count(); if (used > room || room is not 0 && (room < 4 || !System.Numerics.BitOperations.IsPow2(room))) throw Broken("a table");
                Meter.Allocate(Table.NodesBytes(room)); var nodes = new Table.Node[room]; for (int i = 0; i < used; i++) { nodes[i].Key = ReadValue(ref from, shells); nodes[i].Value = ReadValue(ref from, shells); }
                if (!t.Restore(items, count, nodes, used)) throw Broken("a table"); t.Metatable = meta; t.Absent = absent; break;
            }
            case Saved.HostTable:
            {
                int count = from.Count(); bool known = shell.Object is Table { HostName: { } name } && _fields.TryGetValue(name, out var fields) && fields.Count == count; fields = known ? _fields[((Table)shell.Object!).HostName!] : null;
                for (int i = 0; i < count; i++) { var value = ReadValue(ref from, shells); if (fields is not null) fields[i] = value; }
                break;
            }
            case Saved.Closure:
            {
                int count = from.Count(); if (exact && count != ((Closure)shell.Object!).Outer.Length) throw Broken("a function");
                for (int i = 0; i < count; i++) if (exact) ((Closure)shell.Object!).Outer[i] = Refer<Cell>(ref from, shells, true)!; else from.Small(shells.Length);
                break;
            }
            case Saved.Cell: { var value = ReadValue(ref from, shells); if (shell.Object is Cell c) c.Value = value; break; }
            case Saved.Coroutine: ReadCoroutine(ref from, shells, shell.Object as Coroutine ?? new Coroutine(0), exact); break;
        }
    }

    private void ReadCoroutine(ref Reader from, Shell[] shells, Coroutine co, bool exact)
    {
        co.Status = (CoroutineStatus)from.Byte((int)CoroutineStatus.Dead); co.Resumer = Refer<Coroutine>(ref from, shells); co.Pending = from.Small(Limits.StackValues); int room = from.Small(Limits.StackValues), count = from.Count();
        if (count > room || co.Pending > count) throw Broken("a stack"); if (room > 0) Meter.Allocate(Table.ArrayBytes + 16L * room); co.Stack = new ScriptValue[room]; for (int i = 0; i < count; i++) co.Stack[i] = ReadValue(ref from, shells, true);
        int frames = from.Small(Limits.Calls); co.Depth = from.Count(); if (co.Depth > frames) throw Broken("a stack"); if (frames > 0) Meter.Allocate(Table.ArrayBytes + (long)Frame.Size * frames); co.Frames = new Frame[frames];
        for (int i = 0; i < co.Depth; i++)
        {
            ref Frame f = ref co.Frames[i]; f.Function = Refer<Closure>(ref from, shells); f.Marker = (Marker)from.Byte((int)Marker.Waiting); f.After = (After)from.Byte((int)After.Below); f.Base = from.Small(room); f.Next = from.Small(int.MaxValue); f.Slot = from.Small(room);
            f.Top = from.Small(room); f.Extra = from.Small(room); f.Joined = from.Small(room); f.Return = from.Small(room); f.Wanted = (int)from.Signed(); f.Target = (int)from.Signed(); if (!exact) continue;
            // A frame gives its results to a function below it, or to a marker or the outside: exactly one of these is possible at each place.
            bool onFunction = i > 0 && co.Frames[i - 1].Function is not null; if (onFunction == (f.After == After.Below) || (f.Function is null) == (f.Marker == Marker.None) || f.Wanted < -1 || f.Wanted > 255) throw Broken("a call");
            if (f.Function is { Code: var code } && (f.Next >= code.Code.Length || f.Base + code.Registers + Spare > room || f.Extra > f.Base || f.Slot >= f.Base)) throw Broken("a call");
        }
    }

    /// <summary>Who resumed whom has to be a plain row for each task, and everything else at rest: calls and errors follow these links without looking twice.</summary>
    private void CheckCoroutines(Shell[] shells)
    {
        var busy = new HashSet<Coroutine>();
        foreach (var t in _tasks)
        {
            if (!busy.Add(t.Root)) throw Broken("two tasks in one");
            if (t.Status is not (ScriptStatus.Ready or ScriptStatus.Waiting)) { if (t.Current is not null || t.Root.Status != CoroutineStatus.Dead || t.Root.Depth + t.Root.Pending > 0 || t.Root.Resumer is not null) throw Broken("a task"); continue; }
            for (var co = t.Current ?? throw Broken("a task"); co != t.Root; co = co.Resumer ?? throw Broken("a task")) if (!busy.Add(co)) throw Broken("a circle of coroutines");
            for (var co = t.Current; co is not null; co = co.Resumer)
            {
                bool isTop = co == t.Current, isFresh = co.Pending > 0; if (co == t.Root && co.Resumer is not null || co.Status != (isTop ? CoroutineStatus.Running : CoroutineStatus.Normal)) throw Broken("a task");
                if (isFresh ? !isTop || co != t.Root || co.Depth > 0 || t.Status != ScriptStatus.Ready : co.Depth == 0) throw Broken("a task"); if (isFresh) continue;
                var marker = co.Frames[co.Depth - 1].Marker; if (isTop ? marker != (t.Status == ScriptStatus.Waiting ? Marker.Waiting : Marker.None) : marker is not (Marker.Resume or Marker.Wrapped)) throw Broken("a task");
            }
        }
        foreach (var s in shells)
            if (s.Object is Coroutine co && !busy.Contains(co) && (co.Resumer is not null || co.Status switch
            {
                CoroutineStatus.Dead => co.Depth + co.Pending > 0,
                CoroutineStatus.Suspended => co.Pending > 0 ? co.Depth > 0 : co.Depth == 0 || co.Frames[co.Depth - 1].Marker != Marker.Waiting, _ => true
            })) throw Broken("a coroutine");
    }

    private void ReadTask(ref Reader from, Shell[] shells, bool exact)
    {
        Meter.Allocate(Coroutine.ObjectBytes); string name = from.Text() ?? ""; var status = (ScriptStatus)from.Byte((int)ScriptStatus.Failed); var root = Refer<Coroutine>(ref from, shells, exact) ?? new Coroutine(0); var current = Refer<Coroutine>(ref from, shells);
        int room = from.Small(Limits.StackValues); Meter.Allocate(16L * room); int count = from.Count(); if (count > room) throw Broken("a task"); var values = new ScriptValue[count]; for (int i = 0; i < count; i++) values[i] = ReadValue(ref from, shells);
        var task = new ScriptTask(this, name, root) { Status = status, Current = current, Capacity = room, WaitingFor = from.Text(), WaitNote = from.Signed() }; task.Keep(values);
        if (from.Byte(1) == 1)
        {
            var kind = (ScriptErrorKind)from.Byte((int)ScriptErrorKind.Internal); string message = from.Text() ?? ""; string? file = from.Text(); int line = from.Small(int.MaxValue); string? source = from.Text(); int steps = from.Count(); var trace = new List<string>();
            for (int i = 0; i < steps; i++) trace.Add(from.Text() ?? ""); task.Problem = new(kind, message, file, line, source, trace);
        }
        if (!exact) return;
        // The game relies on these: a task that failed says why, and one that waits does so in a function that can.
        if (status == ScriptStatus.Failed != task.Problem is not null || (status == ScriptStatus.Waiting ? Host.Functions.Find(f => f.Name == task.WaitingFor) is not { Waits: true } : task.WaitingFor is not null)) throw Broken("a task");
        _tasks.Add(task);
    }

    private static void FindHostTables(Table table, Dictionary<string, Table> found)
    {
        for (int i = 0; i < table.Used; i++) if (table.Nodes[i].Value.Tag is Table { HostName: { } name } inner && found.TryAdd(name, inner)) FindHostTables(inner, found);
    }
}
