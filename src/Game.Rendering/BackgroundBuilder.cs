using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Game.Rendering;

/// <summary>One piece of work for a <see cref="BackgroundBuilder{TOrder,TProduct}"/>.</summary>
internal interface IOrder<TSelf> where TSelf : struct, IOrder<TSelf>
{
    double Priority { get; }
    /// <summary>True when two orders would make the same thing.</summary>
    bool Matches(in TSelf other);
}

/// <summary>What happens when work on a background thread fails.</summary>
public static class BackgroundWork
{
    /// <summary>Told about each failure, on the thread that asked for the work; that piece is then left out and everything else goes on.
    /// Without anybody listening, asking for the results throws.</summary>
    public static Action<Exception>? Failed { get; set; }
}

/// <summary>Builds things for the renderer on background threads, most urgent first.</summary>
/// <remarks>The whole wish list is replaced every frame, so work that stopped mattering is never done.
/// Products go round between the workers and the renderer: steady flight allocates nothing.</remarks>
internal sealed class BackgroundBuilder<TOrder, TProduct> : IDisposable where TOrder : struct, IOrder<TOrder> where TProduct : class, new()
{
    private readonly object _gate = new();
    private readonly List<TOrder> _orders = [], _running = [], _hopeless = [];   // orders: least urgent first, so that taking one is cheap
    private readonly ConcurrentQueue<(TOrder, TProduct)> _done = new();
    private readonly ConcurrentBag<TProduct> _spare = [];
    private readonly Thread[] _workers; private readonly Action<TOrder, TProduct> _build;
    private bool _closed; private volatile Exception? _failure; private readonly ConcurrentQueue<Exception> _failures = new();

    /// <param name="build">Fills a product. Runs on several threads at once.</param>
    internal BackgroundBuilder(string name, int threads, Action<TOrder, TProduct> build)
    {
        _build = build; _workers = new Thread[Math.Max(1, threads)];
        for (int i = 0; i < _workers.Length; i++) { _workers[i] = new Thread(Work) { IsBackground = true, Name = $"{name} {i}", Priority = ThreadPriority.BelowNormal }; _workers[i].Start(); }
    }

    /// <summary>Replaces the wish list. The list is sorted in place.</summary>
    internal void Publish(List<TOrder> orders)
    {
        orders.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));
        lock (_gate) { _orders.Clear(); foreach (var order in orders) if (!Running(order) && !Hopeless(order)) _orders.Add(order); if (_orders.Count > 0) Monitor.PulseAll(_gate); }
    }
    private bool Running(in TOrder order) { foreach (var other in _running) if (other.Matches(order)) return true; return false; }

    /// <summary>Asking again for what has failed once would only fail again.</summary>
    private bool Hopeless(in TOrder order) { foreach (var other in _hopeless) if (other.Matches(order)) return true; return false; }

    /// <summary>True while anything is queued, being built or waiting to be collected.</summary>
    internal bool Busy { get { lock (_gate) return _orders.Count > 0 || _running.Count > 0; } }

    internal bool TryCollect(out TOrder order, out TProduct product)
    {
        if (_failure is { } e) throw new InvalidOperationException("Background work for the renderer failed.", e);
        while (_failures.TryDequeue(out var failure)) BackgroundWork.Failed?.Invoke(new InvalidOperationException("Background work for the renderer failed.", failure));
        if (!_done.TryDequeue(out var result)) { order = default; product = null!; return false; }
        (order, product) = result;
        lock (_gate) for (int i = 0; i < _running.Count; i++) if (_running[i].Matches(order)) { _running.RemoveAt(i); break; }
        return true;
    }
    internal void Return(TProduct product) { if (_spare.Count < 256) _spare.Add(product); }

    private void Work()
    {
        while (true)
        {
            TOrder order;
            lock (_gate)
            {
                while (_orders.Count == 0 && !_closed) Monitor.Wait(_gate);
                if (_closed) return;
                order = _orders[^1]; _orders.RemoveAt(_orders.Count - 1); if (Running(order)) continue; _running.Add(order);
            }
            try { if (!_spare.TryTake(out var product)) product = new(); _build(order, product); _done.Enqueue((order, product)); }
            catch (Exception e) when (BackgroundWork.Failed is not null)
            {
                _failures.Enqueue(e); lock (_gate) { _hopeless.Add(order); for (int i = 0; i < _running.Count; i++) if (_running[i].Matches(order)) { _running.RemoveAt(i); break; } }
            }
            catch (Exception e) { _failure = e; return; }
        }
    }
    public void Dispose() { lock (_gate) { _closed = true; _orders.Clear(); Monitor.PulseAll(_gate); } foreach (var worker in _workers) worker.Join(); }
}
