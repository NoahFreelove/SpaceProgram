using System;

namespace Game.Scripting;

internal static partial class Library
{
    private const int MostSortedAtOnce = 10_000;
    private static readonly ScriptString InsertHelper = ScriptString.Constant("insert"), RemoveHelper = ScriptString.Constant("remove"), ConcatHelper = ScriptString.Constant("concat"),
        UnpackHelper = ScriptString.Constant("unpack"), SortHelper = ScriptString.Constant("sort"), CountName = ScriptString.Constant("n");

    private static void AddTables()
    {
        Add("table.insert", c =>
        {
            var t = TableAt(c, 0); if (!IsPlain(t)) { if (c.Count > 2) Whole(c, 1); Fall(c, InsertHelper); return; }
            if (c.Count == 2) { t.Set((long)t.Count + 1, c[1]); return; }
            if (c.Count != 3) throw new ScriptError("table.insert needs a table, perhaps a position, and a value");
            long at = Whole(c, 1); if (at < 1 || at > (long)t.Count + 1) throw new ScriptError($"table.insert: position {Shown(at)} is not between 1 and {t.Count + 1}");
            t.Insert((int)at, c[2]);
        });
        Add("table.remove", c =>
        {
            var t = TableAt(c, 0); if (!c[1].IsNil) Whole(c, 1); if (!IsPlain(t)) { Fall(c, RemoveHelper); return; }
            long at = Whole(c, 1, t.Count); if (at >= 1 && at <= t.Count) { c.Return(t.RemoveAt((int)at)); return; }
            if (c.Count > 1 && at != (long)t.Count + 1 && !(t.Count == 0 && at == 0)) throw new ScriptError($"table.remove: position {Shown(at)} is not between 1 and {t.Count + 1}");
            var value = t.Get(at); if (!value.IsNil) t.Set(at, default); c.Return(value);
        });
        Add("table.concat", c =>
        {
            var t = TableAt(c, 0); var between = Text(c, 1, Nothing); long first = Whole(c, 2, 1), last = Whole(c, 3, t.Count); if (!IsPlain(t)) { Fall(c, ConcatHelper); return; }
            var result = new Builder(c.Meter);
            for (long i = first; i <= last; i++)
            {
                var value = t.Get(i); if (value.Tag is not ScriptString && value.AsNumber is null) throw new ScriptError($"table.concat can only join texts and numbers, but entry {Shown(i)} is {(value.IsNil ? "nil" : "a " + value.TypeName)}");
                result.Add((value.Tag as ScriptString ?? Numbers.ToText(value, c.Meter)).Bytes); if (i == last) break;
                c.Meter.Charge(1); result.Add(between.Bytes);
            }
            c.Return(result.Text());
        });
        Add("table.unpack", c =>
        {
            var t = TableAt(c, 0); long first = Whole(c, 1, 1), last = Whole(c, 2, t.Count); if (!IsPlain(t) && !t.Metatable!.Metamethod(Meta.Index).IsNil) { Fall(c, UnpackHelper); return; }
            if (first > last) return;
            if (unchecked((ulong)last - (ulong)first) >= (ulong)c.Machine.Limits.StackValues) throw new ScriptError($"table.unpack: too many values at once (the most is {Numbers.Grouped(c.Machine.Limits.StackValues)})");
            c.Meter.Charge(last - first >> 1); for (long i = first; ; i++) { c.Return(t.Get(i)); if (i == last) break; }
        });
        Add("table.pack", c =>
        {
            var t = c.Machine.NewTable(c.Count, 1); c.Meter.Charge(c.Count >> 2); t.SetList(c.Arguments, 1); t.Put(CountName, c.Count); c.Return(t);
        });
        Add("table.sort", c =>
        {
            var t = TableAt(c, 0); if (!c[1].IsNil && c[1].Tag is not Function) throw Bad(c, 1, "a function that says whether its first argument comes before its second");
            if (t.ReadOnly) throw new ScriptError($"'{t.HostName}' belongs to the game and can only be read"); if (c[1].IsNil && IsPlain(t) && t.Count <= MostSortedAtOnce && Sort(c, t)) return;
            Fall(c, SortHelper);
        });
    }

    /// <summary>Only for lists that are all numbers or all texts, where no script has to be asked. Merges like the one written in Lua.</summary>
    private static bool Sort(ScriptCall c, Table t)
    {
        int n = t.Count; bool numbers = n > 0 && t.Items[0].AsNumber is not null; c.Meter.Charge(n);
        for (int i = 0; i < n; i++) if (numbers ? t.Items[i].AsNumber is null : t.Items[i].Tag is not ScriptString) return false;
        c.Meter.Allocate(2 * (Table.ArrayBytes + 16L * n)); var from = t.Items.AsSpan(0, n).ToArray(); var to = new ScriptValue[n];
        for (int width = 1; width < n; width *= 2, (from, to) = (to, from))
        {
            c.Meter.Charge(n); if (c.Machine.IsOverBudget) throw c.Machine.OutOfBudget();
            for (int start = 0; start < n; start += 2 * width)
            {
                int a = start, middle = Math.Min(n, start + width), b = middle, last = Math.Min(n, start + 2 * width);
                for (int at = start; at < last; at++)
                    to[at] = b >= last || a < middle && !(numbers ? Numbers.Less(from[b], from[a]) : ScriptString.Compare((ScriptString)from[b].Tag!, (ScriptString)from[a].Tag!, c.Meter) < 0) ? from[a++] : from[b++];
            }
        }
        from.CopyTo(t.Items, 0); return true;
    }
}
