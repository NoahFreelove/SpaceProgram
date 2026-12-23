using System;
using System.Collections.Generic;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Average GPU cost of one render pass.</summary>
/// <param name="Longest">Longest single draw or dispatch of the newest frame, if <see cref="SceneRenderer.TimePieces"/> is set; otherwise the whole pass.</param>
public readonly record struct PassTiming(string Name, double Milliseconds, double Longest = 0);

/// <summary>GL_TIME_ELAPSED queries read back a few frames late so they never stall the pipeline.</summary>
internal sealed class GpuTimers(GL gl) : IDisposable
{
    private const int Latency = 5;
    private sealed class Pass(string name)
    {
        internal readonly string Name = name; internal readonly List<uint>[] Queries = [[], [], [], [], []]; internal readonly int[] Used = new int[Latency];
        internal double Milliseconds, Longest; internal bool Seen;
    }
    private readonly List<Pass> _passes = [];
    private Pass? _open;
    private int _frame;
    internal bool Enabled { get; set; }
    /// <summary>Times every draw by itself instead of whole passes.</summary>
    internal bool Pieces { get; set; }
    /// <summary>Waits for the card before each frame, so that the answers are there even when frames follow each other at full speed.</summary>
    internal bool Waits { get; set; }
    internal double LastFrame { get; private set; }

    internal void NextFrame()
    {
        End(); if (Waits) gl.Finish(); _frame = (_frame + 1) % Latency; double sum = 0;
        foreach (var pass in _passes)
        {
            int used = pass.Used[_frame]; pass.Used[_frame] = 0; if (used == 0) { pass.Milliseconds *= .8; pass.Longest = 0; continue; }
            double ms = 0, longest = 0; bool ready = true;
            for (int i = 0; i < used && ready; i++)
            {
                // Never wait: after a driver reset the answer does not come, and the game would stand still for it.
                uint query = pass.Queries[_frame][i]; gl.GetQueryObject(query, QueryObjectParameterName.ResultAvailable, out int done); if (done == 0) { ready = false; break; }
                gl.GetQueryObject(query, QueryObjectParameterName.Result, out ulong nanoseconds); ms += nanoseconds / 1e6; longest = Math.Max(longest, nanoseconds / 1e6);
            }
            if (!ready) continue;
            sum += ms; pass.Milliseconds = pass.Seen ? pass.Milliseconds * .8 + ms * .2 : ms; pass.Longest = longest; pass.Seen = true;
        }
        LastFrame = sum;
    }
    /// <summary>Ends the running pass, if any, and starts a new one. A pass may run several times in a frame.</summary>
    internal void Begin(string name)
    {
        End(); if (!Enabled) return;
        var pass = _passes.Find(p => p.Name == name); if (pass is null) _passes.Add(pass = new(name));
        Start(pass);
    }
    /// <summary>Marks the start of the next draw of the running pass.</summary>
    internal void NextPiece() { if (!Pieces || _open is not { } pass) return; End(); Start(pass); }
    private void Start(Pass pass)
    {
        // With other work still in the pipeline a timer also counts the wait for it.
        if (Pieces) gl.Finish();
        var queries = pass.Queries[_frame]; int i = pass.Used[_frame]++; if (i == queries.Count) { gl.CreateQueries(QueryTarget.TimeElapsed, 1, out uint made); queries.Add(made); }
        gl.BeginQuery(QueryTarget.TimeElapsed, queries[i]); _open = pass;
    }
    internal void End() { if (_open is not null) gl.EndQuery(QueryTarget.TimeElapsed); _open = null; }
    internal IReadOnlyList<PassTiming> Read() => _passes.ConvertAll(p => new PassTiming(p.Name, p.Milliseconds, p.Longest));
    public void Dispose() { End(); foreach (var pass in _passes) foreach (var queries in pass.Queries) foreach (uint query in queries) gl.DeleteQuery(query); }
}
