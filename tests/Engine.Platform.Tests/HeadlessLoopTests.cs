using System;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

public class HeadlessLoopTests
{
    private sealed class RecordingApp : IEngineApp
    {
        public int InitializeCalls;
        public long FixedTicks;
        public int FrameUpdates;
        public int Renders;
        public int Shutdowns;
        public IPlatformContext? Context;

        public double FixedDeltaTime => 0.02;

        public void Initialize(IPlatformContext context)
        {
            InitializeCalls++;
            Context = context;
        }

        public void FixedTick() => FixedTicks++;
        public void FrameUpdate(double frameDeltaSeconds) => FrameUpdates++;
        public void Render(double alpha) => Renders++;
        public void Shutdown() => Shutdowns++;
    }

    [Fact]
    public void Constructor_InitializesWithHeadlessContext()
    {
        var app = new RecordingApp();
        using var loop = new HeadlessLoop(app);

        Assert.Equal(1, app.InitializeCalls);
        Assert.NotNull(app.Context);
        Assert.True(app.Context!.IsHeadless);
        Assert.Null(app.Context.Window);
        Assert.Null(app.Context.Gl);
        Assert.Null(app.Context.Input);
    }

    [Fact]
    public void RunTicks_RunsExactCount_AndOnlyFixedTicks()
    {
        var app = new RecordingApp();
        using var loop = new HeadlessLoop(app);

        loop.RunTicks(1000);
        loop.RunTicks(0);
        loop.RunTicks(234);

        Assert.Equal(1234L, app.FixedTicks);
        Assert.Equal(0, app.FrameUpdates);   // never called headless
        Assert.Equal(0, app.Renders);        // never called headless
    }

    [Fact]
    public void RunTicks_Negative_Throws()
    {
        using var loop = new HeadlessLoop(new RecordingApp());
        Assert.Throws<ArgumentOutOfRangeException>(() => loop.RunTicks(-1));
    }

    [Fact]
    public void Dispose_CallsShutdownExactlyOnce()
    {
        var app = new RecordingApp();
        var loop = new HeadlessLoop(app);

        loop.Dispose();
        loop.Dispose();   // idempotent

        Assert.Equal(1, app.Shutdowns);
    }

    [Fact]
    public void RunTicks_AfterDispose_Throws()
    {
        var loop = new HeadlessLoop(new RecordingApp());
        loop.Dispose();
        Assert.Throws<ObjectDisposedException>(() => loop.RunTicks(1));
    }
}
