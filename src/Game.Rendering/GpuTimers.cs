using System;
using System.Collections.Generic;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Average GPU cost of one render pass.</summary>
public readonly record struct PassTiming(string Name, double Milliseconds);

/// <summary>GL_TIME_ELAPSED queries read back a few frames late so they never stall the pipeline.</summary>
internal sealed class GpuTimers(GL gl) : IDisposable
{
    private const int Latency = 5;
    private sealed class Pass(string name, uint[] queries) { internal readonly string Name = name; internal readonly uint[] Queries = queries; internal readonly bool[] Pending = new bool[Latency]; internal double Milliseconds; internal bool Seen; }
    private readonly List<Pass> _passes = [];
    private int _frame;
    private bool _open;
    internal bool Enabled { get; set; }
    internal double LastFrame { get; private set; }

    internal void NextFrame()
    {
        End(); _frame = (_frame + 1) % Latency; double sum = 0;
        foreach (var pass in _passes)
        {
            if (!pass.Pending[_frame]) { pass.Milliseconds *= .8; continue; }
            // Never wait: after a driver reset the answer does not come, and the game would stand still for it.
            gl.GetQueryObject(pass.Queries[_frame], QueryObjectParameterName.ResultAvailable, out int ready); if (ready == 0) continue;
            gl.GetQueryObject(pass.Queries[_frame], QueryObjectParameterName.Result, out ulong nanoseconds);
            double ms = nanoseconds / 1e6; sum += ms; pass.Milliseconds = pass.Seen ? pass.Milliseconds * .8 + ms * .2 : ms; pass.Seen = true; pass.Pending[_frame] = false;
        }
        LastFrame = sum;
    }
    /// <summary>Ends the running pass, if any, and starts a new one.</summary>
    internal void Begin(string name)
    {
        End(); if (!Enabled) return;
        var pass = _passes.Find(p => p.Name == name);
        if (pass is null) { var queries = new uint[Latency]; gl.CreateQueries(QueryTarget.TimeElapsed, Latency, queries); _passes.Add(pass = new(name, queries)); }
        if (pass.Pending[_frame]) return;
        gl.BeginQuery(QueryTarget.TimeElapsed, pass.Queries[_frame]); pass.Pending[_frame] = true; _open = true;
    }
    internal void End() { if (_open) gl.EndQuery(QueryTarget.TimeElapsed); _open = false; }
    internal IReadOnlyList<PassTiming> Read() => _passes.ConvertAll(p => new PassTiming(p.Name, p.Milliseconds));
    public void Dispose() { End(); foreach (var pass in _passes) gl.DeleteQueries(pass.Queries); }
}
