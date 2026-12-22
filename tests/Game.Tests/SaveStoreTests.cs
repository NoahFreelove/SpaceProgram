using System;
using System.IO;
using System.Linq;
using Game.Client.Screens;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

public sealed class SaveStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "save-store-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    [Fact]
    public void AFlightComesBackExactly()
    {
        var store = new SaveStore(_folder); Assert.Empty(store.List()); Assert.Null(store.Latest); var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Controls.Throttle = .4; for (int i = 0; i < 200; i++) flight.Tick();
        var entry = store.Write(flight, "Up there"); Assert.Equal(("Up there", "Pathfinder", (string?)null), (entry.Title, entry.Craft, entry.Problem)); Assert.EndsWith("up-there.json", entry.Path); Assert.StartsWith("Orbiting Terra", entry.Situation);
        Assert.Equal(flight.Save(), store.Read(TestWorld.Content, entry).Save());
    }

    [Fact]
    public void NamesNeverOverwriteOrEscapeTheFolder()
    {
        var store = new SaveStore(_folder); var flight = TestWorld.Flight(); var a = store.Write(flight, "../../Mün & back"); var b = store.Write(flight, "../../Mün & back"); var c = store.Write(flight, "  "); var d = store.Write(flight, "Quicksave"); var q = store.Write(flight, "Quicksave", SaveStore.QuickSave); store.Write(flight, "Quicksave", SaveStore.QuickSave);
        Assert.Equal(5, store.List().Count); Assert.All(store.List(), e => Assert.Equal(_folder, Path.GetDirectoryName(e.Path))); Assert.NotEqual(a.Path, b.Path); Assert.Equal("Pathfinder", c.Title); Assert.NotEqual(d.Path, q.Path); Assert.Equal(q.Path, store.Find(SaveStore.QuickSave)!.Path);
        store.Delete(a); Assert.Equal(4, store.List().Count); Assert.Equal("On the launch pad", q.Situation);
    }

    [Fact]
    public void BadFilesAreListedWithAReasonAndOldSavesStillOpen()
    {
        var store = new SaveStore(_folder); var flight = TestWorld.Flight(); Directory.CreateDirectory(_folder); File.WriteAllText(Path.Combine(_folder, "torn.json"), "{ \"flight\": "); File.WriteAllText(Path.Combine(_folder, "other.json"), "[1]"); File.WriteAllText(Path.Combine(_folder, "legacy.json"), flight.Save());
        File.WriteAllText(Path.Combine(_folder, "future.json"), "{\"format\":9,\"title\":\"Later\",\"savedUtc\":\"2030-01-01T00:00:00Z\",\"craft\":\"\",\"situation\":\"\",\"clock\":\"\",\"flight\":\"\"}");
        var list = store.List().ToDictionary(e => Path.GetFileNameWithoutExtension(e.Path)); Assert.Equal("This file is damaged", list["torn"].Problem); Assert.Equal("Not a save file", list["other"].Problem); Assert.Contains("newer", list["future"].Problem); Assert.Null(list["legacy"].Problem);
        Assert.Equal("legacy", store.Latest!.Title); Assert.Equal(flight.Save(), store.Read(TestWorld.Content, list["legacy"]).Save());
    }

    [Fact]
    public void DatesReadNaturally()
    {
        var now = new DateTime(2026, 3, 5, 18, 0, 0, DateTimeKind.Local); Assert.Equal("Today, 09:05", SaveStore.When(new DateTime(2026, 3, 5, 9, 5, 0, DateTimeKind.Local).ToUniversalTime(), now)); Assert.StartsWith("Yesterday", SaveStore.When(now.AddDays(-1).ToUniversalTime(), now)); Assert.Equal("1 Feb 2026, 18:00", SaveStore.When(new DateTime(2026, 2, 1, 18, 0, 0, DateTimeKind.Local).ToUniversalTime(), now));
    }
}
