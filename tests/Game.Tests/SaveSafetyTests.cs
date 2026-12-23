using System;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Screens.Hangar;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>What happens to a player's files when the disk, the folder, another copy of the game or an older mistake gets in the way.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class SaveSafetyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("spaceprogram-safety-").FullName;
    private readonly CareerStore _store;
    public SaveSafetyTests() => _store = new(Path.Combine(_folder, "careers"));
    public void Dispose()
    {
        foreach (string folder in Directory.EnumerateDirectories(_folder, "*", SearchOption.AllDirectories).Prepend(_folder)) Writable(folder, true);
        Directory.Delete(_folder, true);
    }
    private static void Writable(string folder, bool on)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, on ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b101_101_101);
    }

    private Career Begin(string title = "Meridian") => Career.Begin(CampaignWorld.Content, _store, title, 5);
    private Career Reopen(Career career, string file = CareerStore.Current) => _store.Read(CampaignWorld.Content, career.Folder, file);
    private static void Later(Career career, double days = 1) { career.Wait(days * career.Calendar.DaySeconds); Assert.True(career.Save()); }

    [Fact]
    public void CarryingOnFromTheBackupOfADamagedCareerDestroysNeither()
    {
        var career = Begin(); Later(career); double time = career.State.TimeSeconds; Later(career);
        const string torn = "{ \"format\": 1, \"title\": \"Meri"; File.WriteAllText(_store.FileOf(career.Folder), torn);
        var back = Reopen(career, CareerStore.Backup); Assert.Equal(time, back.State.TimeSeconds); Assert.True(back.Save());
        Assert.Equal(time, Reopen(career).State.TimeSeconds); Assert.Equal(time, Reopen(career, CareerStore.Backup).State.TimeSeconds);
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(_folder, "careers", career.Folder)), f => File.ReadAllText(f) == torn);
    }

    /// <summary>Before something that cannot be taken back a copy is made that nothing ever writes over, however long somebody plays on and however often they come back to it.</summary>
    [Fact]
    public void ACopyWithANameOfItsOwnStaysForGood()
    {
        var career = Begin(); var now = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc); _store.Now = () => now; Later(career); double time = career.State.TimeSeconds;
        _store.KeepAs(career.Folder, CareerStore.Current, "Before P.S."); _store.KeepAs(career.Folder, CareerStore.Current, "Before P.S.");
        CareerEntry[] Kept() => _store.Earlier(career.Folder).Where(e => CareerStore.NameOf(e.File) is not null).ToArray();
        string file = Assert.Single(Kept()).File, path = Path.Combine(_folder, "careers", career.Folder, file + ".json"), text = File.ReadAllText(path); Assert.Equal("Before P.S.", CareerStore.NameOf(file));
        for (int i = 0; i < 40; i++) { now = now.AddDays(1); Later(career); }
        // Somebody goes back to it, plays on, and gets to the same place again on another day.
        var back = _store.GoBack(CampaignWorld.Content, career.Folder, file); Assert.Equal(time, back.State.TimeSeconds); Later(back, 3); _store.KeepAs(back.Folder, CareerStore.Current, "Before P.S.");
        Assert.Equal(2, Kept().Length); Assert.Equal(text, File.ReadAllText(path)); Assert.Equal(time, Reopen(career, file).State.TimeSeconds);
        Assert.Null(CareerStore.NameOf(CareerStore.Current)); Assert.Null(CareerStore.NameOf("backups/20261223-090000"));
    }

    [Fact]
    public void AFolderThatCannotBeWrittenToStopsNothing()
    {
        var career = Begin(); Later(career); string folder = Path.GetDirectoryName(_store.FileOf(career.Folder))!; Writable(folder, false);
        Assert.False(career.Save()); Assert.NotNull(career.SaveProblem); Assert.NotNull(career.Launch(null!)); Assert.Null(career.Flight);
        _store.Remove(career.Folder, CareerStore.Current); Assert.True(_store.Has(career.Folder, CareerStore.Current));
        string settings = Path.Combine(_folder, "config", "settings.json"); Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        Writable(Path.GetDirectoryName(settings)!, false); new GameSettings().Save(settings); Assert.False(File.Exists(settings));
    }

    [Fact]
    public void AMistakeInTheMiddleOfADecisionIsNotSaved()
    {
        var career = Begin(); Later(career); string before = File.ReadAllText(_store.FileOf(career.Folder));
        Assert.Throws<NullReferenceException>(() => career.Do("half done", () => { career.State.Funds = -1; throw new NullReferenceException(); }));
        Assert.Equal(before, File.ReadAllText(_store.FileOf(career.Folder)));
    }

    // ---- a disk that is full ---------------------------------------------

    /// <summary>/dev/full takes no byte and says exactly what a full disk says.</summary>
    private static IDisposable FullDisk() { SafeFile.Opening.Value = _ => new FileStream("/dev/full", FileMode.Open, FileAccess.Write); return new Freed(); }
    private sealed class Freed : IDisposable { public void Dispose() => SafeFile.Opening.Value = null; }

    [Fact]
    public void AFullDiskIsSaidInPlainWordsAndCostsNothingThatWasSaved()
    {
        if (!OperatingSystem.IsLinux()) return;
        var career = Begin(); Later(career); Later(career); string[] before = Everything(); var flights = new SaveStore(Path.Combine(_folder, "saves"));
        using (FullDisk())
        {
            career.Wait(career.Calendar.DaySeconds); Assert.False(career.Save()); Assert.Equal("Could not save, because the disk is full", career.SaveProblem);
            Assert.Equal("Could not save, because the disk is full", career.Launch(null!)); Assert.Null(career.Flight);
            var refused = Assert.ThrowsAny<IOException>(() => flights.Write(TestWorld.Flight(), "Up there"));
            Assert.Equal("the disk is full", SafeFile.Say(refused));
            new GameSettings().Save(Path.Combine(_folder, "settings.json"));
        }
        Assert.Equal(before, Everything()); Assert.Empty(flights.List());
        Assert.True(career.Save()); Assert.Null(career.SaveProblem); Assert.Equal(career.State.TimeSeconds, Reopen(career).State.TimeSeconds);
    }
    private string[] Everything() => Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Order()
       .Select(f => $"{f} {File.ReadAllText(f).GetHashCode()}").ToArray();

    [Fact]
    public void AKeptFileIsNotTouchedWhenTheOriginalIsReplaced()
    {
        string file = Path.Combine(_folder, "a.json"), kept = Path.Combine(_folder, "older", "b.json"); SafeFile.Write(file, "one");
        SafeFile.Keep(file, kept); SafeFile.Keep(file, kept);
        SafeFile.Write(file, "two"); Assert.Equal("one", File.ReadAllText(kept)); SafeFile.Keep(file, kept); Assert.Equal("two", File.ReadAllText(kept));
        Assert.Equal(2, Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void AStateThatCannotBeWrittenDownIsReportedAndCostsNothing()
    {
        var career = Begin(); Later(career); Later(career); string[] before = Everything(); double funds = career.State.Funds; career.State.Funds = double.NaN;
        Assert.False(career.Save()); Assert.Equal("Could not save, because of a mistake in the game (ArgumentException)", career.SaveProblem);
        Assert.Equal(1, career.FailedSaves);
        var soon = career.SaveSoon().Result; Assert.True(soon.Tried); Assert.False(soon.Saved); Assert.NotNull(career.Launch(null!));
        Assert.Equal(before, Everything());
        career.State.Funds = funds; Assert.True(career.SaveSoon().Result.Saved); Assert.True(career.Save()); Assert.Null(career.SaveProblem);
    }

    [Fact]
    public void ADockedPairStaysTogetherThroughEveryKindOfSave()
    {
        var (campaign, flight, _) = CampaignDockingTests.Docked(); var career = new Career(_store, "pair", "Pair", campaign, new()) { Flight = flight };
        Assert.True(career.Keep(proven: true).Saved); Assert.True(career.SaveSoon().Result.Saved); Assert.True(career.Save(CareerStore.Quick));
        var saves = new SaveStore(Path.Combine(_folder, "saves")); saves.Write(flight, "Pair", SaveStore.AutoSave, proven: true);
        var alone = saves.Read(flight.Content, saves.Find(SaveStore.AutoSave)!);
        foreach (string file in new[] { CareerStore.Current, CareerStore.Backup, CareerStore.Quick })
        {
            var read = _store.Read(campaign.Content.Database, "pair", file); Assert.Equal("Caller", read.State.Vessels["Home Two"].DockedTo);
            Assert.Equal(flight.Save(), Assert.Single(read.Flight!.Crafts) is not null ? read.Flight.Save() : ""); Assert.Equal(flight.Save(), alone.Save());
        }
    }

    // ---- files from elsewhere ----------------------------------------------

    [Fact]
    public void ANewerCareerIsExplainedAndNeverWrittenOver()
    {
        var career = Begin(); Later(career); Later(career); string file = _store.FileOf(career.Folder), text = File.ReadAllText(file);
        string newer = text.Replace("{\"format\":3,", "{\"format\":9,\"shinyThing\":1,"); Assert.NotEqual(text, newer); File.WriteAllText(file, newer);
        var entry = Assert.Single(_store.List()); Assert.Equal(("Meridian", "Made by a newer version of the game"), (entry.Title, entry.Problem));
        Assert.Equal("Made by a newer version of the game.", Assert.Throws<InvalidDataException>(() => Reopen(career)).Message);
        var back = Reopen(career, entry.Earlier!.File); Assert.True(back.Save()); Assert.True(back.Save());
        Assert.Equal(newer, File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "career-newer.json")));
        Assert.Null(Assert.Single(_store.List()).Problem);
    }

    [Theory]
    [InlineData("\"rulesId\\u0022:", "\"rulesId\\u0022:7,\\u0022x\\u0022:")]
    [InlineData("\\u0022version\\u0022:1", "\\u0022version\\u0022:4")]
    [InlineData("\\u0022crew\\u0022:{", "\\u0022crew\\u0022:null,\\u0022visited\\u0022:{")]
    public void WhatLooksRightOutsideAndIsWrongInsideIsFoundOutByOpeningIt(string from, string to)
    {
        var career = Begin(); Later(career); Later(career); string file = _store.FileOf(career.Folder), text = File.ReadAllText(file);
        string wrong = text.Replace(from, to).Replace("\\u0022rulesId\\u0022:",
            from.StartsWith("\"rules", StringComparison.Ordinal) ? "\\u0022rulesId\\u0022:[],\\u0022y\\u0022:" : "\\u0022rulesId\\u0022:");
        Assert.NotEqual(text, wrong); File.WriteAllText(file, wrong); Assert.Null(Assert.Single(_store.List()).Problem);
        Assert.Throws<InvalidDataException>(() => Reopen(career)); var entry = Assert.Single(_store.List()); Assert.NotNull(entry.Problem);
        Assert.NotNull(entry.Earlier);
        Assert.True(Reopen(career, entry.Earlier.File).Save());
        Assert.Equal(wrong, File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "career-unreadable.json")));
    }

    [Fact]
    public void ASaveThatNeedsAModSaysWhichOne()
    {
        var career = Begin(); string file = _store.FileOf(career.Folder), text = File.ReadAllText(file);
        File.WriteAllText(file, text.Replace("\"mods\":[", "\"mods\":[\"tea-trolley\",").Replace("tea-trolley\",]", "tea-trolley\"]")
            .Replace("\\u0022rulesId\\u0022:\\u0022", "\\u0022rulesId\\u0022:\\u0022tea"));
        var refused = Assert.Throws<InvalidDataException>(() => Reopen(career));
        Assert.Contains("a mod that is not in use now: \"tea-trolley\" (not installed)", refused.Message);
    }

    [Fact]
    public void AFlightNobodyCanReadIsMovedWhenItsPlaceIsNeeded()
    {
        var store = new SaveStore(_folder); string quick = Path.Combine(_folder, "quicksave.json");
        File.WriteAllText(quick, "{ \"format\": 9, \"title\": \"Later\", \"warpDrive\": true }");
        Assert.Equal("Made by a newer version of the game", store.Find(SaveStore.QuickSave)!.Problem);
        store.Write(TestWorld.Flight(), "Quicksave", SaveStore.QuickSave);
        Assert.Null(store.Find(SaveStore.QuickSave)!.Problem); Assert.Contains("warpDrive", File.ReadAllText(Path.Combine(_folder, "quicksave-newer.json")));
        store.Write(TestWorld.Flight(), "Quicksave", SaveStore.QuickSave); Assert.Equal(2, store.List().Count);
    }

    [Fact]
    public void SettingsFromANewerVersionKeepWhatThisOneKnowsAndDamagedOnesAreKept()
    {
        string file = Path.Combine(_folder, "settings.json"); File.WriteAllText(file, """{ "musicVolume": 0.25, "holograms": true }"""); Assert.Equal(.25f, GameSettings.Load(file).MusicVolume);
        File.WriteAllText(file, "{ \"musicVolume\": 0.2"); Assert.Equal(.5f, GameSettings.Load(file).MusicVolume);
        Assert.Contains("0.2", File.ReadAllText(Path.Combine(_folder, "settings-unreadable.json")));
    }

    /// <summary>One word this version does not know once cost the player every other setting and key.</summary>
    [Theory]
    [InlineData("\"graphics\": \"ultra\"")] [InlineData("\"cameraShake\": \"a little\"")] [InlineData("\"learnedHints\": { \"first\": true }")] [InlineData("\"bindings\": { \"Stage\": \"Enter\", \"Pause\": 7 }")]
    public void OneSettingNobodyUnderstandsCostsNoOther(string strange)
    {
        string file = Path.Combine(_folder, "settings.json"), text = $$"""{ "musicVolume": 0.25, {{strange}}, "disabledMods": [ "moths" ] }"""; File.WriteAllText(file, text);
        var read = GameSettings.Load(file); Assert.Equal(.25f, read.MusicVolume); Assert.Equal(["moths"], read.DisabledMods); Assert.Equal(new GameSettings().Graphics, read.Graphics); Assert.Equal(text, File.ReadAllText(Path.Combine(_folder, "settings-unreadable.json")));
        Assert.Equal((.25f, 1), (GameSettings.Load(file).MusicVolume, Directory.GetFiles(_folder, "settings-unreadable*").Length));
    }

    /// <summary>"Interface size for this run" was kept for every run after it, by the first setting or lesson that was saved.</summary>
    [Fact]
    public void ASizeForOneRunIsNotWrittenDown()
    {
        string file = Path.Combine(_folder, "settings.json"); var settings = new GameSettings { UiScale = 1.25f, UiScaleForNow = 2 }; settings.Save(file); Assert.DoesNotContain("orNow", File.ReadAllText(file)); Assert.Equal((1.25f, null), (GameSettings.Load(file).UiScale, GameSettings.Load(file).UiScaleForNow));
    }

    [Fact]
    public void AKeyThatDoesNotExistIsNotBound()
    {
        var keys = new KeyMap(new() { Bindings = { ["Stage"] = "9999", ["Pause"] = "Q", ["Help"] = "nonsense" } });
        Assert.Equal((Silk.NET.Input.Key.Space, Silk.NET.Input.Key.Q, Silk.NET.Input.Key.F1), (keys[GameAction.Stage], keys[GameAction.Pause], keys[GameAction.Help]));
    }

    /// <summary>The title screen lists every save, so a file that made listing fail kept the game from starting.</summary>
    [Theory]
    [InlineData("")] [InlineData("null")] [InlineData("7")] [InlineData("{}")] [InlineData("{ \"format\": 1, \"format\": 2 }")] [InlineData("{ \"format\": \"two\" }")] [InlineData("{ \"format\": 2.5 }")] [InlineData("{ \"title\": 5, \"campaign\": 5, \"flight\": 5 }")]
    [InlineData("{ \"title\": \"a\", \"campaign\": \"\", \"flight\": \"\", \"savedUtc\": \"yesterday\", \"funds\": \"many\" }")] [InlineData("{ \"title\": \"a\", \"campaign\": \"b\", \"flight\": \"b\", \"savedUtc\": \"0001-01-01T00:00:00Z\", \"funds\": 1e999 }")]
    public void NoFileKeepsTheOthersFromBeingListed(string text)
    {
        var career = Begin(); string careers = Path.Combine(_folder, "careers"); Directory.CreateDirectory(Path.Combine(careers, "strange")); File.WriteAllText(Path.Combine(careers, "strange", "career.json"), text);
        Assert.Contains(_store.List(), e => e.Folder == career.Folder && e.Problem is null); Assert.Contains(_store.List(), e => e.Folder == "strange");
        var saves = new SaveStore(Path.Combine(_folder, "saves")); saves.Write(TestWorld.Flight(), "Fine"); File.WriteAllText(Path.Combine(_folder, "saves", "strange.json"), text); Assert.Equal(2, saves.List().Count); Assert.Contains(saves.List(), e => e.Title == "Fine" && e.Problem is null);
        foreach (var e in saves.List()) _ = SaveStore.When(e.Written, DateTime.Now); foreach (var e in _store.List()) _ = SaveStore.When(e.Written, DateTime.Now);
    }

    // ---- two copies of the game --------------------------------------------

    [Fact]
    public void ACareerIsPlayedByOneCopyOfTheGameAtATime()
    {
        var career = Begin(); var other = new CareerStore(Path.Combine(_folder, "careers")); Assert.True(_store.Take(career.Folder));
        Assert.True(_store.Take(career.Folder));
        Assert.False(other.Take(career.Folder)); Assert.Equal(CareerStore.Busy, other.Delete(other.Find(career.Folder)!)); Assert.True(career.Save());
        var second = Begin("Second"); Assert.True(_store.Take(second.Folder)); Assert.True(other.Take(career.Folder)); Assert.False(_store.Take(career.Folder));
        // Being refused another career does not cost the one being played.
        Assert.False(other.Take(second.Folder)); other.LetGo(); Assert.Null(other.Delete(other.Find(career.Folder)!)); Assert.Single(_store.List());
    }

    [Fact]
    public void WhatUnfinishedWritesLeftBehindIsClearedAway()
    {
        var career = Begin(); string folder = Path.GetDirectoryName(_store.FileOf(career.Folder))!, left = Path.Combine(folder, "career.json.99-1.tmp");
        File.WriteAllText(left, "{");
        SafeFile.Sweep(folder, TimeSpan.FromHours(1)); Assert.True(File.Exists(left)); Assert.True(_store.Take(career.Folder)); Assert.False(File.Exists(left));
    }

    // ---- going back --------------------------------------------------------

    [Fact]
    public void CopiesFromLongerAgoAreKeptAndThinnedOut()
    {
        var clock = new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc); _store.Now = () => clock; var career = Begin(); Later(career);
        for (int i = 0; i < 9; i++) { clock += TimeSpan.FromMinutes(1); Later(career, .1); }
        Assert.Equal(2, _store.Earlier(career.Folder).Count); Assert.Equal(1, Kept(career));
        for (int day = 0; day < 20; day++)
            for (int i = 0; i < 6; i++) { clock = new DateTime(2026, 5, 2, 18, 0, 0, DateTimeKind.Utc).AddDays(day).AddMinutes(i * 12); Later(career, .1); }
        Assert.Equal(12, Kept(career)); Assert.All(_store.Earlier(career.Folder), e => Assert.True(Reopen(career, e.File).State.TimeSeconds > 0));
        // A clock that was set back must not stop it.
        clock = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc); Later(career, .1); Assert.Contains(Directory.EnumerateFiles(Older(career)), f => f.Contains("20200101"));
        Assert.Equal(12, Kept(career));
    }
    /// <summary>Going back first keeps the present state, which failed with the system's own words and a path where nothing can be written.</summary>
    [Fact]
    public void GoingBackWorksWhereNothingCanBeWritten()
    {
        var career = Begin(); Later(career); double time = career.State.TimeSeconds; Later(career); string folder = Path.GetDirectoryName(_store.FileOf(career.Folder))!; string[] before = Everything();
        Writable(Older(career), false); Writable(folder, false);
        Assert.Equal(time, _store.GoBack(CampaignWorld.Content, career.Folder, CareerStore.Backup).State.TimeSeconds); Assert.Equal(before, Everything());
    }

    /// <summary>What could not be kept at that moment is kept as soon as something would take its place.</summary>
    [Fact]
    public void GoingBackWithoutRoomForACopyLosesNothingLater()
    {
        var career = Begin(); Later(career); double time = career.State.TimeSeconds; Later(career); double left = career.State.TimeSeconds;
        Directory.Delete(Older(career), true); File.WriteAllText(Older(career), "in the way"); var back = _store.GoBack(CampaignWorld.Content, career.Folder, CareerStore.Backup);
        Assert.Equal(time, back.State.TimeSeconds); File.Delete(Older(career)); Later(back, .1); Later(back, .1); Later(back, .1);
        Assert.Contains(_store.Earlier(career.Folder), e => Reopen(career, e.File).State.TimeSeconds == left);
    }

    [Fact]
    public void ACraftThatCannotBeDeletedSaysWhyInPlainWords()
    {
        string folder = Path.Combine(_folder, "crafts"); var library = new CraftLibrary(folder, CampaignWorld.Content); library.Save(new("a", "Kite", [new("pod", "command-XS")]));
        Writable(folder, false); Assert.Equal("It could not be deleted, because the game is not allowed to write in that folder.", library.Delete(Assert.Single(library.Own())));
        Writable(folder, true); Assert.Null(library.Delete(Assert.Single(library.Own()))); Assert.Empty(library.Own());
    }

    private string Older(Career career) => Path.Combine(Path.GetDirectoryName(_store.FileOf(career.Folder))!, "backups");
    private int Kept(Career career) => Directory.EnumerateFiles(Older(career)).Count();
}
