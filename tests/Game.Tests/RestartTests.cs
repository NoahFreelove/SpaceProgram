using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>Starting the game again from within, and what is there afterwards.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class RestartTests : HostileMods
{
    private string Home => Path.Combine(Mods, "mods"); private string Choices => Path.Combine(Mods, "state", "mods.json");
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private ModCare Care() => new(FoundMods.In([Home]), [Home], Choices);
    private static ContentDatabase Content(ModCare care) => PlayableContent.Load(care.Found, GameRules.Create(), care.Idle);
    private MainMenuScreen Menu(ScreenProbe probe) => new(probe.Services, new SaveStore(Path.Combine(Mods, "saves")), new CareerStore(Path.Combine(Mods, "careers")));
    private void Urn(string version = "1") { Write("mods/urn/pack.json", $$"""{ "id": "urn", "name": "Tea Urn", "version": "{{version}}" }"""); Write("mods/urn/parts/p.json", """{ "id": "tank-S", "$patch": true, "cost": 5 }"""); }

    [Fact]
    public async Task TheNewRunWaitsForTheOldOneAndHasItsOptions()
    {
        Assert.Null(Restart.From(AppContext.BaseDirectory, ["--list-scenes"], null, Patience)); var next = Restart.Next!; var rest = next.StandardOutput.ReadToEndAsync();
        await Task.Delay(700); Assert.False(next.HasExited); Assert.False(rest.IsCompleted);
        next.StandardInput.Close(); Assert.Contains("hud-", await rest.WaitAsync(Patience)); await next.WaitForExitAsync().WaitAsync(Patience); Assert.Equal(0, next.ExitCode);
    }

    [Fact]
    public void AGameThatCannotStartAgainSaysSo()
    {
        string folder = Path.Combine(Mods, "game"), program = Path.Combine(folder, "SpaceProgram"); Directory.CreateDirectory(folder); string? Try(double seconds) => Soon(() => Restart.From(folder, [], null, TimeSpan.FromSeconds(seconds)));
        Assert.Contains("could not start itself again", Try(5)); if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(program, "#!/bin/sh\nexit 3\n"); Assert.NotNull(Try(5)); File.SetUnixFileMode(program, (UnixFileMode)0b111_101_101); Assert.NotNull(Try(5));
        File.WriteAllText(program, "#!/bin/sh\nsleep 60\n"); Assert.NotNull(Try(.4));
    }

    [Fact]
    public void OptionsStayAsTheyWereButForThoseOfOneRun()
    {
        var to = new Resume(true, "tea: with milk", new(638_000_000_000_000_001, DateTimeKind.Utc)); string[] options = Restart.Options(["--mods", "a b", "--no-mods", "--windowed", "800x600"], to); Assert.Equal(["--mods", "a b", "--windowed", "800x600"], options[..^2]);
        Assert.Equal(to, Resume.Parse(options[^1])); foreach (string bad in new[] { "", "career", "career:1", "career:1:", "career:x:y", "car:1:y", "flight:-5:y", "flight:99999999999999999999:y" }) Assert.Null(Resume.Parse(bad));
        Assert.Equal(["--again"], Restart.Begun(["--again"], out _)); Assert.Equal(["a", "b"], Restart.Begun(["a", "b"], out _));
    }

    [Fact]
    public void ThePageOffersItOnlyWhenTheNextStartIsDifferent()
    {
        Urn(); var care = Care(); using var probe = new ScreenProbe(Content(care), mods: care); var menu = Menu(probe); Resume? asked = null; int times = 0; string? answer = "It cannot."; probe.App.Again = to => { asked = to; times++; return answer; };
        menu.Overlays.Push(new ModsOverlay(probe.Services)); probe.Frame(menu, 5); Assert.DoesNotContain("Restart now", probe.Said); Assert.True(probe.Click(menu, "Switch it on")); probe.Frame(menu, 2); Assert.Contains("Restart now", probe.Said);
        Assert.True(probe.Click(menu, "use")); probe.Frame(menu, 2); Assert.DoesNotContain("Restart now", probe.Said); Assert.True(probe.Click(menu, "use"));
        // When it does not work out, everything stays, and the choice is kept.
        Assert.True(probe.Click(menu, "Restart now")); probe.Frame(menu); Assert.Contains("It cannot.", probe.Said); Assert.True(menu.Overlays.Any); Assert.Empty(Care().Idle); answer = null; Assert.True(probe.Click(menu, "Restart now")); Assert.Equal(2, times); Assert.Null(asked);
    }

    [Fact]
    public void AModThatIsBeingWrittenCanBeTriedAgainAtOnce()
    {
        Urn(); var care = Care(); care.WorkOn(care.Found.Packs.Single(), true); care.Save(); care = Care(); using var probe = new ScreenProbe(Content(care), mods: care); var menu = Menu(probe);
        menu.Overlays.Push(new ModsOverlay(probe.Services)); probe.Frame(menu, 5); Assert.DoesNotContain("Restart now", probe.Said); menu.Overlays.Clear(); Write("mods/urn/parts/p.json", """{ "id": "tank-S", "$patch": true, "cost": 6 }""");
        menu.Overlays.Push(new ModsOverlay(probe.Services)); probe.Frame(menu, 5); Assert.Contains("Restart now", probe.Said);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void TheGameGoesBackToTheSaveThatMissedAMod(bool career)
    {
        Urn(); var care = Care(); care.Use(care.Found.Packs.Single(), true); care.Save(); var with = Content(Care()); Assert.Equal(2, with.Packs.Count); var saves = new SaveStore(Path.Combine(Mods, "saves"));
        if (career) Career.Begin(with, new(Path.Combine(Mods, "careers")), "Meridian", 5); else saves.Write(new FlightSession(with, TestWorld.World, TestWorld.Launcher(), LaunchKind.Orbit), "Orbit");
        care = Care(); care.Use(care.Found.Packs.Single(), false); care.Save(); care = Care(); Resume? asked = null; string text;
        using (var probe = new ScreenProbe(Content(care), mods: care))
        {
            var menu = Menu(probe); probe.App.Again = to => { asked = to; return null; }; Assert.True(probe.Click(menu, "Continue")); probe.Frame(menu, 2); Assert.True(probe.Click(menu, "Choose mods")); probe.Frame(menu, 2);
            Assert.True(probe.Click(menu, "use")); probe.Frame(menu, 2); Assert.Contains("The game does what you chose here from its next start on, and goes back to your save.", probe.Said); Assert.True(probe.Click(menu, "Restart now")); text = asked!.ToString(); menu.Overlays.Clear();   // the end of the game lets go of a career, and so does this
        }
        care = Care(); using (var probe = new ScreenProbe(Content(care), mods: care)) { var menu = Menu(probe); menu.GoOn(Resume.Parse(text)!); var next = probe.Next(); if (career) Assert.IsType<SpaceCentreScreen>(next).Career.Store.LetGo(); else Assert.IsType<FlightScreen>(next); Assert.False(menu.Overlays.Any); }
        // Without the mod after all, the question is there again; and a save that is gone is said to be.
        care.Use(care.Found.Packs.Single(), false); care.Save(); care = Care(); using (var probe = new ScreenProbe(Content(care), mods: care)) { var menu = Menu(probe); menu.GoOn(Resume.Parse(text)!); Assert.IsType<ModQuestionOverlay>(menu.Overlays.Top); Assert.Null(probe.Next()); }
        using (var probe = new ScreenProbe(Content(care), mods: care)) { var menu = Menu(probe); menu.GoOn(Resume.Parse(text)! with { Name = "../elsewhere" }); probe.Frame(menu, 2); Assert.Contains("not there any more", string.Join(' ', probe.Said)); }
    }

    [Fact]
    public void AStateOfACareerIsFoundWhereverItHasBeenPutSince()
    {
        var clock = DateTime.UtcNow; var store = new CareerStore(Path.Combine(Mods, "careers")) { Now = () => clock }; var career = Career.Begin(ContentDatabase.LoadDefault(), store, "Meridian", 5); var first = store.Find("meridian", CareerStore.Current)!;
        clock = clock.AddHours(1); career.Wait(career.Calendar.DaySeconds); Assert.True(career.Save()); var found = store.Written("meridian", first.Written); Assert.NotNull(found); Assert.NotEqual(CareerStore.Current, found.File); Assert.Equal(first.Date, found.Date); Assert.Null(store.Written("meridian", first.Written.AddTicks(1)));
    }
}
