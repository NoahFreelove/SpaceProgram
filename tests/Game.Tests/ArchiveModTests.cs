using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Mods that are still in the .zip they came in. Whoever made one may have meant harm.</summary>
public sealed class ArchiveModTests : HostileMods
{
    private const string Manifest = """{ "id": "bad", "name": "Bad", "version": "1" }""", Tank = """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }""";
    private string Archive => At("bad.zip");
    private static ZipArchiveEntry Put(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name); using var writer = new StreamWriter(entry.Open()); writer.Write(text); return entry;
    }
    /// <summary>An archive with a mod that changes a tank, and whatever else is asked for.</summary>
    private void Zip(Action<ZipArchive>? more = null, string top = "", string file = "bad.zip")
    {
        using var zip = ZipFile.Open(At(file), ZipArchiveMode.Create); Put(zip, top + "pack.json", Manifest); Put(zip, top + "parts/tank.json", Tank); more?.Invoke(zip);
    }
    /// <summary>Changes the finished archive, byte by byte. The list at its end starts at <paramref name="work"/>'s second argument.</summary>
    private void Forge(Action<byte[], int> work)
    {
        byte[] bytes = File.ReadAllBytes(Archive); work(bytes, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(bytes.AsSpan().LastIndexOf("PK\x05\x06"u8) + 16))); File.WriteAllBytes(Archive, bytes);
    }
    /// <summary>Where the line for a file starts in the list.</summary>
    private static int Line(byte[] bytes, int list, string name) => list + bytes.AsSpan(list).IndexOf(Encoding.UTF8.GetBytes(name)) - 46;

    /// <summary>The game runs without the archive, says so under its name, nothing was unpacked, and it took neither long nor much.</summary>
    private void Refused(string because)
    {
        long before = GC.GetTotalAllocatedBytes(); var content = Load(); long took = GC.GetTotalAllocatedBytes() - before; Playable(content);
        Assert.InRange(took, 0, 300L << 20); Assert.Single(content.Packs); Problem(content, because, "bad.zip"); Unpacked();
    }
    private void Unpacked() => Assert.All(Directory.EnumerateFileSystemEntries(Mods, "*", SearchOption.AllDirectories), f => Assert.EndsWith(".zip", f, StringComparison.Ordinal));
    private ContentDatabase Works(double fuel = 2500)
    {
        var content = Load(); Playable(content); Assert.Equal(["core", "bad"], content.Packs.Select(p => p.Manifest.Id)); Assert.Equal(fuel, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
        Unpacked(); return content;
    }

    [Theory] [InlineData("")] [InlineData("tea-trolley-main/")]
    public void AnArchiveIsAsGoodAsAFolder(string top)
    {
        Zip(z => { Put(z, top + "assets/note.txt", "hello"); Put(z, top + "README.md", "read me"); Put(z, "__MACOSX/._pack.json", "junk"); Put(z, top + ".git/config", "junk"); z.CreateEntry(top + "sounds/"); }, top);
        var content = Works(); Assert.Empty(content.Issues); Assert.Equal("hello"u8, content.ResolveAsset("note.txt")!.Read()); Assert.True(content.Packs[1].IsArchive);
        Assert.Equal(Path.Combine(Archive, "parts", "tank.json"), content.Find("parts", "tank-S")!.SourcePath);
    }

    [Theory]
    [InlineData("../outside.json")] [InlineData("parts/../../outside.json")] [InlineData("/etc/passwd")] [InlineData("//server/share.json")] [InlineData("parts/./x.json")]
    [InlineData("C:/windows/x.json")] [InlineData("parts\\..\\..\\x.json")] [InlineData("parts//x.json")] [InlineData("parts/x\n.json")] [InlineData("parts/x\u202Enosj.json")]
    [InlineData("parts/x\0.json")] [InlineData("parts/... /x.json")] [InlineData("..")] [InlineData("assets/x?.wav")]
    public void NamesThatLeadElsewhereEndIt(string name) { Zip(z => Put(z, name, "[]")); Refused("no file in a mod can be called"); }

    [Fact]
    public void AVeryLongNameEndsIt() { Zip(z => Put(z, "parts/" + new string('x', 60_000) + ".json", "[]")); Refused("no file in a mod can be called"); }

    [Theory] [InlineData("parts/tank.json")] [InlineData("Parts/TANK.json")] [InlineData("pack.json")] [InlineData("parts")] [InlineData("parts/tank.json/x.json")]
    public void OneNameForTwoFilesEndsIt(string name) { Zip(z => Put(z, name, "[]")); Refused("two files called"); }

    [Fact]
    public void LinksInAnArchiveAreNotFollowed()
    {
        Zip(z =>
        {
            Put(z, "parts/link.json", "/etc/passwd").ExternalAttributes = 0xA1FF << 16; Put(z, "assets/pipe.wav", "x").ExternalAttributes = 0x11FF << 16;
            Put(z, "assets/fine.txt", "x").ExternalAttributes = 0x81A4 << 16;
        });
        var content = Works(); Problem(content, "link.json"); Problem(content, "pipe.wav"); Assert.Equal(2, content.Issues.Count); Assert.NotNull(content.ResolveAsset("fine.txt"));
    }

    [Fact]
    public void AnArchiveThatGrowsWithoutEndIsNotUnpacked()
    {
        // A thousand to one, which is as far as this way of packing goes.
        Zip(z =>
        {
            byte[] nothing = new byte[1 << 20];
            foreach (string name in new[] { "assets/bomb.wav", "parts/bomb.json" }) { using var stream = z.CreateEntry(name, CompressionLevel.SmallestSize).Open(); for (int i = 0; i < 30; i++) stream.Write(nothing); }
        });
        long before = GC.GetTotalAllocatedBytes(); var content = Works(); Assert.InRange(GC.GetTotalAllocatedBytes() - before, 0, 500L << 20);
        Problem(content, "times larger"); Problem(content, "bomb.wav"); Problem(content, "bomb.json"); Assert.Null(content.ResolveAsset("bomb.wav"));
    }

    [Fact]
    public void ManySmallBombsAddUp()
    {
        Zip(z => { string filler = "[]" + new string(' ', ModLimits.JsonFileBytes - 10); for (int i = 0; i <= ModLimits.JsonBytes / ModLimits.JsonFileBytes; i++) Put(z, $"parts/{i}.json", filler); });
        Refused("add up to more than");
    }

    [Theory] [InlineData(1000)] [InlineData(5)]
    public void ASizeThatIsALieIsNotBelieved(int claimed)
    {
        Zip(z => Put(z, "assets/note.txt", "what it really says")); Forge((bytes, list) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(Line(bytes, list, "assets/note.txt") + 24), claimed));
        var content = Works(); Assert.Throws<InvalidDataException>(() => content.ResolveAsset("note.txt")!.Read());
    }

    [Fact]
    public void AFileThatWasDamagedOnTheWayIsNotUsed()
    {
        Zip(); Forge((bytes, list) => bytes[Line(bytes, list, "parts/tank.json") + 16] ^= 1);
        var content = Load(); Playable(content); Problem(content, "damaged"); Assert.NotEqual(2500, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
    }

    [Fact]
    public void FilesOnTopOfEachOtherEndIt()
    {
        // Every line of the list points at the same packed bytes, and claims all of them for itself.
        Zip(z => { for (int i = 0; i < 50; i++) Put(z, $"assets/{i}.txt", new string('x', 40)); });
        Forge((bytes, list) => { for (int i = 0; i < 50; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(Line(bytes, list, $"assets/{i}.txt") + 20), 4000); });
        Refused("more room than it has");
    }

    [Fact]
    public void ThousandsOfFilesEndIt()
    {
        Zip(z => { for (int i = 0; i <= ModLimits.Files; i++) z.CreateEntry($"notes/{i}"); }); Refused("more than 5,000 files");
        // A list that says it is short, and goes on.
        Forge((bytes, list) => { int end = bytes.AsSpan().LastIndexOf("PK\x05\x06"u8); bytes[end + 8] = bytes[end + 10] = 2; bytes[end + 9] = bytes[end + 11] = 0; }); Refused("not a whole .zip");
    }

    [Fact]
    public void AnArchiveInAnArchiveStaysShut()
    {
        Zip(file: "x/inner.zip"); File.Move(At("x/inner.zip"), At("inner")); Directory.Delete(At("x"), true);
        byte[] inner = File.ReadAllBytes(At("inner")); File.Delete(At("inner"));
        void Nest(ZipArchive z, string name) { using var stream = z.CreateEntry(name).Open(); stream.Write(inner); }
        Zip(z => { Nest(z, "assets/inner.zip"); Nest(z, "inner.zip"); Nest(z, "parts/inner.zip"); }); Assert.Empty(Works().Issues);
        File.Delete(Archive); using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create)) Nest(zip, "bad.zip"); Refused("only another archive");
        File.Delete(Archive); using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create)) { Put(zip, "a/pack.json", Manifest); Put(zip, "b/pack.json", Manifest); } Refused("several mods");
        File.Delete(Archive); using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create)) Put(zip, "readme.txt", "hello"); Refused("no pack.json");
    }

    [Theory]
    [InlineData("half", "not a whole .zip")] [InlineData("empty", "empty")] [InlineData("text", "not a whole .zip")] [InlineData("huge", "too large")] [InlineData("password", "password")]
    [InlineData("method", "cannot be unpacked")] [InlineData("parts", "cut into several")] [InlineData("zip64", "very large files")]
    public void WhatIsNotAnOrdinaryArchiveIsSaidToBeSo(string what, string because)
    {
        Zip();
        if (what == "half") File.WriteAllBytes(Archive, File.ReadAllBytes(Archive)[..200]); else if (what == "empty") File.WriteAllBytes(Archive, []); else if (what == "text") File.WriteAllText(Archive, new string('x', 9000));
        else if (what == "huge") using (var file = File.OpenWrite(Archive)) file.SetLength(3L << 30);
        else Forge((bytes, list) =>
        {
            int end = bytes.AsSpan().LastIndexOf("PK\x05\x06"u8), line = Line(bytes, list, "pack.json"), local = 0;
            if (what == "password") bytes[line + 8] |= 1; else if (what == "method") bytes[line + 10] = bytes[local + 8] = 14; else if (what == "parts") bytes[end + 4] = 1; else bytes.AsSpan(end + 16, 4).Fill(255);
        });
        Refused(because);
    }

    /// <summary>Anything at all may be in the file, as long as the game starts and says what it did not like.</summary>
    [Fact]
    public void AnyByteMayBeWrong()
    {
        Zip(z => Put(z, "assets/note.txt", "hello")); byte[] whole = File.ReadAllBytes(Archive); var random = new Random(5); string shipped = ContentDatabase.FindShippedContent();
        Soon(() =>
        {
            for (int i = 0; i < 400; i++)
            {
                byte[] bytes = (byte[])whole.Clone(); for (int n = random.Next(1, 6); n > 0; n--) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                File.WriteAllBytes(Archive, bytes); var found = FoundMods.In([Mods]); Assert.True(found.Packs.Count + found.Issues.Count > 0); foreach (var pack in found.Packs) _ = pack.Fingerprint;
                if (i % 40 == 0) Assert.Equal("core", ContentDatabase.Load(shipped, found).Packs[0].Manifest.Id);
            }
            return true;
        }, 60);
    }

    [Fact]
    public void WhatWasPutInTheWrongWayIsNoticed()
    {
        File.WriteAllText(At("trolley.rar"), "x"); File.WriteAllText(At("pack.json"), Manifest); File.WriteAllText(At("readme.txt"), "x"); Zip(); File.Copy(Archive, At("copy.zip"));
        if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(At("linked.zip"), Archive);
        var content = Load(); Playable(content); Problem(content, "Get the mod as a .zip", "trolley.rar"); Problem(content, "folder of its own", "pack.json"); Problem(content, "already uses the id", "copy.zip");
        if (!OperatingSystem.IsWindows()) Problem(content, "link", "linked.zip"); Assert.DoesNotContain(content.Issues, i => i.Path.Contains("readme", StringComparison.Ordinal));
    }

    [Fact]
    public void AnArchiveThatChangesUnderneathIsNoLongerRead()
    {
        Zip(z => Put(z, "assets/note.txt", "hello")); var content = Works(); var note = content.ResolveAsset("note.txt")!; File.Delete(Archive); Zip(z => Put(z, "assets/note.txt", "goodbye, and thanks"));
        Assert.Throws<IOException>(() => note.Read());
    }
}

/// <summary>Whether a mod is still the one that was switched on.</summary>
public sealed class FingerprintTests : HostileMods
{
    private string Print(string where = "bad") => FoundMods.In([Mods]).Packs.Single(p => p.Directory == Path.Combine(Mods, where)).Fingerprint;
    private readonly (string Name, string Text)[] _files = [("pack.json", """{ "id": "bad", "name": "Bad", "version": "1" }"""), ("parts/a.json", "[]"), ("parts/b.json", "[ ]"), ("assets/note.txt", "hello")];

    [Fact]
    public void TheSameFilesAreTheSameMod()
    {
        foreach (var (name, text) in _files) Write("bad/" + name, text); string first = Print(); Assert.Matches("^[0-9a-f]{64}$", first); Assert.Equal(first, Print());
        // Another name for the folder, another order, other dates, other files that mean nothing to the game.
        foreach (var (name, text) in _files.Reverse()) { Write("zz other/" + name, text); File.SetLastWriteTimeUtc(At("zz other/" + name), new DateTime(2001, 1, 1)); }
        Write("zz other/notes.txt", "todo"); Write("zz other/.git/config", "x"); Directory.Delete(At("bad"), true); Assert.Equal(first, Print("zz other")); Directory.Delete(At("zz other"), true);
        foreach (string top in new[] { "", "bad-1.0/" })
        {
            using (var zip = ZipFile.Open(At("bad.zip"), ZipArchiveMode.Create)) foreach (var (name, text) in _files.Reverse()) { using var writer = new StreamWriter(zip.CreateEntry(top + name).Open()); writer.Write(text); }
            Assert.Equal(first, Print("bad.zip")); File.Delete(At("bad.zip"));
        }
    }

    [Fact]
    public void OneByteMakesAnotherMod()
    {
        foreach (var (name, text) in _files) Write("bad/" + name, text); var seen = new HashSet<string> { Print() };
        void Different() => Assert.True(seen.Add(Print()));
        Write("bad/assets/note.txt", "hellO"); Different(); Write("bad/assets/note.txt", "hello"); Write("bad/parts/c.json", "[]"); Different();
        File.Delete(At("bad/parts/c.json")); File.Move(At("bad/parts/b.json"), At("bad/parts/bb.json")); Different(); File.Move(At("bad/parts/bb.json"), At("bad/parts/b.json")); Assert.False(seen.Add(Print()));
        // What moves from one file to the next is noticed as well.
        Write("bad/parts/a.json", "[] "); Write("bad/parts/b.json", "[]"); Different(); Write("bad/parts/a.json", "[]"); Write("bad/parts/b.json", " []"); Different();
        // It is about the files as they were found, until somebody asks again.
        var pack = FoundMods.In([Mods]).Packs.Single(); string was = pack.Fingerprint; Write("bad/parts/a.json", "[  ]"); Assert.Equal(was, pack.Fingerprint); Assert.NotEqual(was, pack.FingerprintNow());
    }
}
