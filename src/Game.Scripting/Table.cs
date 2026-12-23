using System;

namespace Game.Scripting;

/// <summary>A Lua table. Keys 1, 2, 3 and so on without a gap are kept as a list, all others in the order in which they came,
/// and <c>pairs</c> goes through them in just that order.</summary>
/// <remarks>
/// The hash of a key is the same on every machine, so it cannot be kept secret from a script that wants many keys to collide.
/// Instead, walking past other keys costs the script work (<see cref="FreeSteps"/>): collisions are only expensive for itself.
/// <para>Always true: the last item of the list is not nil, and the key after the last one is not among the nodes.</para>
/// </remarks>
internal sealed class Table : HeapObject
{
    internal const int ObjectBytes = 120, ArrayBytes = 24, ItemBytes = 16, NodeBytes = 40, BucketBytes = 4;
    private const int SmallNodes = 8, FreeSteps = 8;

    internal struct Node { internal ScriptValue Key, Value; internal int Hash, Next; }

    private readonly Meter _meter;
    internal ScriptValue[] Items = [];
    internal int Count;
    /// <summary>In order of arrival. One whose value is nil is a grave: it keeps its place until the nodes are next laid out anew.</summary>
    internal Node[] Nodes = [];
    internal int Used;
    private int _live, _wholeKeys;
    private int[] _buckets = [];

    internal Table? Metatable;
    /// <summary>A bit for each metamethod that is known not to be in this table.</summary>
    internal uint Absent;
    /// <summary>Set by the host: scripts can read it but not change it.</summary>
    internal bool ReadOnly;
    internal string? HostName;
    internal readonly int Id;

    internal Table(Meter meter, int id, int items = 0, int nodes = 0)
    {
        _meter = meter; Id = id; meter.Allocate(ObjectBytes);
        if (items > 0) ResizeItems(items);
        if (nodes > 0) Rebuild(Capacity(nodes));
    }

    internal long Bytes => ObjectBytes + (Items.Length == 0 ? 0 : ArrayBytes + (long)Items.Length * ItemBytes) + NodesBytes(Nodes.Length);
    internal static long NodesBytes(int capacity) => capacity == 0 ? 0 : ArrayBytes + (long)capacity * NodeBytes + (capacity > SmallNodes ? ArrayBytes + (long)capacity * BucketBytes : 0);
    private static int Capacity(int wanted) { int capacity = 4; wanted = Math.Min(wanted, 1 << 20); while (capacity < wanted) capacity *= 2; return capacity; }

    // ---- reading

    internal static int HashOf(long bits) { ulong h = (ulong)bits * 0x9E3779B97F4A7C15; return (int)(h >> 32 ^ h >> 17); }
    private static int HashOf(object? tag, long bits) => tag switch
    {
        ScriptString s => s.Hash, Table t => HashOf(t.Id), Function f => HashOf(~f.Id), Coroutine c => HashOf(c.Id), _ => HashOf(bits)
    };

    internal ScriptValue Get(in ScriptValue key)
    {
        if (key.Tag is ScriptString s) return Get(s);
        if (key.Tag == ScriptValue.Whole) return Get(key.Bits);
        if (key.Tag == ScriptValue.Real && Numbers.ToWhole(key.Double, out long whole)) return Get(whole);
        int found = key.Tag is null ? -1 : Find(key, HashOf(key.Tag, key.Bits));
        return found < 0 ? default : Nodes[found].Value;
    }

    internal ScriptValue Get(long key)
    {
        if ((ulong)(key - 1) < (ulong)Count) return Items[key - 1];
        if (_wholeKeys == 0) return default;
        int found = Find(key, HashOf(key)); return found < 0 ? default : Nodes[found].Value;
    }

    /// <summary>For the machine: looks only where a field of this name was the last time. In a small table, because looking through those is free: how
    /// long it takes in a large one is charged, and that must not depend on a guess.</summary>
    internal bool Guess(ScriptString key, ref ScriptValue value)
    {
        var nodes = Nodes; int at = key.Place; if (nodes.Length > SmallNodes || (uint)at >= (uint)nodes.Length) return false;
        ref readonly var there = ref nodes[at]; if (there.Key.Tag != key || there.Value.Tag is null) return false;
        value.Take(there.Value); return true;
    }
    internal bool GuessReplace(ScriptString key, in ScriptValue value)
    {
        var nodes = Nodes; int at = key.Place; if (nodes.Length > SmallNodes || (uint)at >= (uint)nodes.Length) return false;
        ref var there = ref nodes[at]; if (there.Key.Tag != key || there.Value.Tag is null || value.Tag is null || ReadOnly) return false;
        there.Value.Take(value); return true;
    }

    /// <summary>For the machine: the quick way for a field that is there. False if it is not and a metatable may know more.</summary>
    internal bool Find(ScriptString key, ref ScriptValue value)
    {
        int found = Find(key); if (found >= 0) { ref readonly var there = ref Nodes[found].Value; if (there.Tag is not null) { value.Take(there); return true; } }
        if (Metatable is not null) return false;
        value = default; return true;
    }
    internal bool Find(long key, ref ScriptValue value)
    {
        long at = key - 1; var items = Items; if ((ulong)at >= (ulong)Count || (ulong)at >= (ulong)items.Length || items[at].Tag is null) return false;
        value.Take(items[at]); return true;
    }
    /// <summary>Another value for a field that is there. False if it is not, or if more has to be done.</summary>
    internal bool Replace(ScriptString key, in ScriptValue value)
    {
        if (ReadOnly || value.Tag is null) return false;
        int found = Find(key); if (found < 0) return false;
        ref var there = ref Nodes[found].Value; if (there.Tag is null) return false;
        there.Take(value); return true;
    }
    internal bool Replace(long key, in ScriptValue value)
    {
        long at = key - 1; var items = Items; if ((ulong)at >= (ulong)Count || (ulong)at >= (ulong)items.Length || items[at].Tag is null || value.Tag is null || ReadOnly) return false;
        items[at].Take(value); return true;
    }

    private int Find(ScriptString key)
    {
        var nodes = Nodes; int hash = key.Hash; if (_buckets.Length != 0) return Find(ScriptValue.Of(key), hash);
        int used = Used;
        for (int i = 0; i < nodes.Length && i < used; i++) { ref readonly var n = ref nodes[i]; if (n.Hash == hash && (n.Key.Tag == key || n.Key.Tag is ScriptString s && s.Same(key, _meter))) { if (key.Length <= ScriptString.FreeToCompare) key.Place = i; return i; } }
        return -1;
    }

    internal ScriptValue Get(ScriptString key) { int found = Find(key); return found < 0 ? default : Nodes[found].Value; }

    /// <summary>Where the nodes hold this key, or -1.</summary>
    private int Find(in ScriptValue key, int hash)
    {
        var nodes = Nodes;
        if (_buckets.Length == 0)
        {
            int used = Used;
            for (int i = 0; i < nodes.Length && i < used; i++) if (nodes[i].Hash == hash && SameKey(nodes[i].Key, key)) return i;
            return -1;
        }
        int steps = 0;
        for (int i = _buckets[hash & _buckets.Length - 1] - 1; i >= 0; i = nodes[i].Next)
        {
            if (nodes[i].Hash == hash && SameKey(nodes[i].Key, key)) return i;
            if (++steps > FreeSteps) _meter.Charge(2);
        }
        return -1;
    }

    private bool SameKey(in ScriptValue a, in ScriptValue b) =>
        a.Tag == b.Tag ? a.Bits == b.Bits : a.Tag is ScriptString s && b.Tag is ScriptString t && s.Same(t, _meter);

    /// <summary>The value of a metamethod, or nil. That there is none is remembered.</summary>
    internal ScriptValue Metamethod(Meta which)
    {
        uint bit = 1u << (int)which; if ((Absent & bit) != 0) return default;
        var value = Get(MetaNames.All[(int)which]); if (value.IsNil) Absent |= bit; return value;
    }

    // ---- writing

    internal void Set(in ScriptValue key, in ScriptValue value)
    {
        if (ReadOnly) throw new ScriptError($"'{HostName}' belongs to the game and can only be read");
        Put(key, value);
    }

    /// <summary>What the host uses for the tables it gives to scripts.</summary>
    internal void Put(in ScriptValue key, in ScriptValue value)
    {
        if (key.Tag is ScriptString s) PutNode(key, s.Hash, value);
        else if (key.Tag == ScriptValue.Whole) PutWhole(key.Bits, value);
        else if (key.Tag == ScriptValue.Real)
        {
            if (Numbers.ToWhole(key.Double, out long whole)) PutWhole(whole, value);
            else if (double.IsNaN(key.Double)) throw new ScriptError("a table key cannot be nan (the result of something like 0/0)");
            else PutNode(key, HashOf(key.Bits), value);
        }
        else if (key.Tag is null) throw new ScriptError("a table key cannot be nil");
        else PutNode(key, HashOf(key.Tag, key.Bits), value);
    }

    internal void Put(ScriptString key, in ScriptValue value) => PutNode(ScriptValue.Of(key), key.Hash, value);
    internal void Put(ScriptString key, HeapObject value) => Put(key, ScriptValue.Of(value));

    private void PutWhole(long key, in ScriptValue value)
    {
        if ((ulong)(key - 1) < (ulong)Count)
        {
            Items[key - 1] = value;
            if (value.IsNil && key == Count) Trim();
        }
        else if (key == (long)Count + 1) { if (!value.IsNil) Append(value); }
        else PutNode(key, HashOf(key), value);
    }

    private void Append(in ScriptValue value)
    {
        if (Count == Items.Length) ResizeItems(Math.Max(4, Count * 2));
        Items[Count++] = value;
        // Keys that were waiting for the gap to close follow.
        while (_wholeKeys > 0)
        {
            int next = Find((long)Count + 1, HashOf((long)Count + 1)); if (next < 0 || Nodes[next].Value.IsNil) return;
            if (Count == Items.Length) ResizeItems(Count * 2);
            Items[Count++] = Nodes[next].Value; Nodes[next].Value = default; _live--; _wholeKeys--; _meter.Charge(2);
        }
    }

    private void Trim()
    {
        int before = Count; while (Count > 0 && Items[Count - 1].IsNil) Count--;
        _meter.Charge(before - Count >> 3);
    }

    private void PutNode(in ScriptValue key, int hash, in ScriptValue value)
    {
        int at = Find(key, hash);
        if (at < 0)
        {
            if (value.IsNil) return;
            if (Used == Nodes.Length) Rebuild(_live + 1 > Nodes.Length / 4 * 3 ? Math.Max(4, Nodes.Length * 2) : _live + 1 < Nodes.Length / 8 ? Nodes.Length / 2 : Nodes.Length);
            at = Used++; Nodes[at].Key = key; Nodes[at].Hash = hash; Link(at);
        }
        else if (!Nodes[at].Value.IsNil)
        {
            Nodes[at].Value = value;
            if (value.IsNil) { _live--; if (key.Tag == ScriptValue.Whole) _wholeKeys--; }
            return;
        }
        else if (value.IsNil) return;
        Nodes[at].Value = value; _live++; Absent = 0; if (key.Tag == ScriptValue.Whole) _wholeKeys++;
    }

    private void Link(int node)
    {
        if (_buckets.Length == 0) return;
        ref int first = ref _buckets[Nodes[node].Hash & _buckets.Length - 1]; Nodes[node].Next = first - 1; first = node + 1;
    }

    private void ResizeItems(int capacity)
    {
        _meter.Allocate(ArrayBytes + (long)capacity * ItemBytes); Array.Resize(ref Items, capacity);
    }

    /// <summary>Lays the nodes out anew without the graves.</summary>
    private void Rebuild(int capacity)
    {
        _meter.Allocate(NodesBytes(capacity)); _meter.Charge(Used);
        var old = Nodes; int used = Used; Nodes = new Node[capacity]; _buckets = capacity > SmallNodes ? new int[capacity] : []; Used = 0;
        for (int i = 0; i < used; i++)
            if (!old[i].Value.IsNil) { Nodes[Used] = old[i]; Link(Used++); }
    }

    // ---- the list

    internal void SetList(ReadOnlySpan<ScriptValue> values, long first)
    {
        if (first != (long)Count + 1 || _wholeKeys > 0) { for (int i = 0; i < values.Length; i++) PutWhole(first + i, values[i]); return; }
        int length = values.Length; while (length > 0 && values[length - 1].IsNil) length--;
        if (length == 0) return;
        if (Count + length > Items.Length) ResizeItems(Math.Max(Count + length, Count * 2));
        values[..length].CopyTo(Items.AsSpan(Count)); Count += length;
    }

    /// <summary>Puts a value before the item at <paramref name="position"/> (from 1); the rest moves up. For positions up to one past the end.</summary>
    internal void Insert(int position, in ScriptValue value)
    {
        if (ReadOnly) throw new ScriptError($"'{HostName}' belongs to the game and can only be read");
        if (Count == 0 || position > Count) { PutWhole(position, value); return; }
        var last = Items[Count - 1]; _meter.Charge(Count - position >> 2);
        Array.Copy(Items, position - 1, Items, position, Count - position); Items[position - 1] = value; Append(last);
    }

    internal ScriptValue RemoveAt(int position)
    {
        if (ReadOnly) throw new ScriptError($"'{HostName}' belongs to the game and can only be read");
        var value = Items[position - 1]; _meter.Charge(Count - position >> 2);
        Array.Copy(Items, position, Items, position - 1, Count - position); Items[Count - 1] = default; Trim(); return value;
    }

    // ---- going through it

    /// <summary>The entry after the one with this key, or the first one after nil. False at the end.</summary>
    internal bool Next(in ScriptValue key, out ScriptValue nextKey, out ScriptValue value)
    {
        int at = After(key), from = at;
        for (; at < Count; at++)
            if (!Items[at].IsNil) { nextKey = (long)at + 1; value = Items[at]; _meter.Charge(at - from >> 2); return true; }
        for (int node = at - Count; node < Used; node++)
            if (!Nodes[node].Value.IsNil) { nextKey = Nodes[node].Key; value = Nodes[node].Value; _meter.Charge(node + Count - from >> 2); return true; }
        _meter.Charge(Count + Used - from >> 2); nextKey = value = default; return false;
    }

    // Places are counted through the list and on through the nodes.
    private int After(in ScriptValue key)
    {
        if (key.IsNil) return 0;
        long whole = 0; bool isWhole = key.Tag == ScriptValue.Whole; if (isWhole) whole = key.Bits; else if (key.Tag == ScriptValue.Real) isWhole = Numbers.ToWhole(key.Double, out whole);
        if (isWhole && whole >= 1 && whole <= Count) return (int)whole;
        ScriptValue plain = isWhole ? whole : key; int found = Find(plain, HashOf(plain.Tag, plain.Bits));
        if (found >= 0) return Count + found + 1;
        // The list grew shorter because its end was cleared on the way.
        if (isWhole && whole >= 1 && whole <= Items.Length) return Count;
        throw new ScriptError("this table was given new entries while 'pairs' was going through it; collect them first and add them afterwards");
    }

    // ---- for saves

    /// <summary>Rebuilds what is not saved from what is. False if the parts do not fit together.</summary>
    internal bool Restore(ScriptValue[] items, int count, Node[] nodes, int used)
    {
        Items = items; Count = count; Nodes = nodes; Used = 0; _buckets = nodes.Length > SmallNodes ? new int[nodes.Length] : [];
        if (count > items.Length || used > nodes.Length || count > 0 && items[count - 1].IsNil) return false;
        for (int i = 0; i < used; i++)
        {
            if (_meter.Left < 0) return false; // thousands of keys made to collide
            var key = nodes[i].Key; if (key.IsNil || key.IsReal && (double.IsNaN(key.Double) || Numbers.ToWhole(key.Double, out _))) return false;
            int hash = HashOf(key.Tag, key.Bits); if (Find(key, hash) >= 0) return false;
            bool whole = key.Tag == ScriptValue.Whole, live = !nodes[i].Value.IsNil;
            if (whole && live && key.Bits >= 1 && key.Bits <= (long)count + 1) return false;
            nodes[i].Hash = hash; Used = i + 1; Link(i); if (live) { _live++; if (whole) _wholeKeys++; }
        }
        return true;
    }
}
