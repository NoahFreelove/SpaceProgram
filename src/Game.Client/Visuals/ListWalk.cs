using System.Collections.Generic;

namespace Game.Client.Visuals;

/// <summary><c>foreach</c> over an interface-typed list boxes its enumerator; per-frame code walks it by index instead.</summary>
internal static class ListWalk
{
    internal static Walk<T> Each<T>(this IReadOnlyList<T> list) => new(list);

    internal struct Walk<T>(IReadOnlyList<T> list)
    {
        private int _index = -1;
        public readonly Walk<T> GetEnumerator() => this;
        public readonly T Current => list[_index];
        public bool MoveNext() => ++_index < list.Count;
    }
}
