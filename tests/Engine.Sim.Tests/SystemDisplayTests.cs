using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Demo.Common;
using Xunit;

public sealed class SystemDisplayTests
{
    private static IReadOnlyDictionary<string, BodyDisplay> Load(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".json");
        try { File.WriteAllText(path, json); return SystemDisplay.Load(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_ReadsTintAndTexture_AbsentFieldsAreNull()   // pin (g)
    {
        var d = Load("""
            { "name": "Root", "mu": 1e20, "radius": 5e8, "tint": [0.8, 0.7, 0.6],
              "children": [ { "name": "P", "mu": 1e12, "radius": 1e6,
                "texture": "textures/p.png",
                "orbit": { "a": 1e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        Assert.Equal(new Vector3(0.8f, 0.7f, 0.6f), d["Root"].Tint);
        Assert.Null(d["Root"].TexturePath);
        Assert.Equal("textures/p.png", d["P"].TexturePath);
        Assert.Null(d["P"].Tint);
        Assert.False(d.ContainsKey("Nobody"));
    }

    [Fact]
    public void Load_SimInvalidFile_StillYieldsDisplayData()   // pin (g): report panel owns errors
    {
        var d = Load("""
            { "name": "Root", "mu": -5, "radius": 5e8, "tint": [0.1, 0.2, 0.3] }
            """);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), d["Root"].Tint);
    }

    [Fact]
    public void Load_SyntaxBrokenOrMissingFile_YieldsEmpty()
    {
        Assert.Empty(Load("{ \"name\": "));
        Assert.Empty(SystemDisplay.Load(Path.Combine(Path.GetTempPath(), "no-such-file.json")));
    }
}
