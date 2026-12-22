using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Engine.Rendering;

namespace Game.Rendering;

/// <summary>Builds terrain tiles on background threads, most urgent first.</summary>
/// <remarks>The whole wish list is replaced every frame, so a tile that stopped mattering is never built.
/// Buffers go round between the workers and the renderer: steady flight allocates nothing.</remarks>
internal sealed class TileFactory : IDisposable
{
    internal readonly record struct Order(PlanetSurface Surface, LodPatchId Id, SurfaceShape Shape, double Priority);
    internal readonly record struct Result(PlanetSurface Surface, TileData Tile);

    private readonly object _gate = new();
    private readonly List<Order> _orders = [];   // least urgent first, so that taking one is cheap
    private readonly HashSet<(PlanetSurface, LodPatchId)> _running = [];
    private readonly ConcurrentQueue<Result> _done = new();
    private readonly ConcurrentBag<TileData> _spare = [];
    private readonly Thread[] _workers;
    private bool _closed; private volatile Exception? _failure;

    /// <summary>Texels along one side of the tile maps; see <see cref="TerrainTile.Build"/>.</summary>
    internal int Side { get; set; } = 65;
    internal static int WorkerCount => Math.Clamp(Environment.ProcessorCount - 3, 1, 10);

    internal TileFactory()
    {
        _workers = new Thread[WorkerCount];
        for (int i = 0; i < _workers.Length; i++) { _workers[i] = new Thread(Work) { IsBackground = true, Name = "terrain " + i, Priority = ThreadPriority.BelowNormal }; _workers[i].Start(); }
    }

    /// <summary>Replaces the wish list. The list is sorted in place.</summary>
    internal void Publish(List<Order> orders)
    {
        orders.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));
        lock (_gate) { _orders.Clear(); foreach (var order in orders) if (!_running.Contains((order.Surface, order.Id))) _orders.Add(order); if (_orders.Count > 0) Monitor.PulseAll(_gate); }
    }

    /// <summary>True while anything is queued, being built or waiting to be collected.</summary>
    internal bool Busy { get { lock (_gate) return _orders.Count > 0 || _running.Count > 0; } }

    internal bool TryCollect(out Result result)
    {
        if (_failure is { } e) throw new InvalidOperationException("A terrain tile could not be built.", e);
        if (!_done.TryDequeue(out result)) return false;
        lock (_gate) _running.Remove((result.Surface, result.Tile.Id));
        return true;
    }
    internal void Return(TileData tile) { if (_spare.Count < 256) _spare.Add(tile); }

    private void Work()
    {
        while (true)
        {
            Order order;
            lock (_gate)
            {
                while (_orders.Count == 0 && !_closed) Monitor.Wait(_gate);
                if (_closed) return;
                order = _orders[^1]; _orders.RemoveAt(_orders.Count - 1); if (!_running.Add((order.Surface, order.Id))) continue;
            }
            try { if (!_spare.TryTake(out var tile)) tile = new(); TerrainTile.Build(tile, order.Shape, order.Id, Side); _done.Enqueue(new(order.Surface, tile)); }
            catch (Exception e) { _failure = e; return; }
        }
    }
    public void Dispose() { lock (_gate) { _closed = true; _orders.Clear(); Monitor.PulseAll(_gate); } foreach (var worker in _workers) worker.Join(); }
}
