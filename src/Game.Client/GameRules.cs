using System;
using System.IO;
using System.Linq;
using Game.Client.Audio.Music;
using Game.Client.Audio.Synth;
using Game.Client.Screens;
using Game.Core.Content;
using Game.Rendering;
using static Game.Core.Content.ContentRules;

namespace Game.Client;

/// <summary>Everything a mod's content must satisfy: the rules of the simulation and the career, plus those for what is only seen or heard.</summary>
internal static class GameRules
{
    internal static ContentRules Create() => CoreRules.Create()
        .Add<PlanetAppearance>("planets", CheckLooks)
        .Add<SoundDefinition>("sounds", s => s.Validate())
        .Add<MusicDefinition>("music", m => m.Validate(null), (content, m) =>
        {
            var library = content.All<MusicDefinition>("music").ToDictionary(x => x.Id, StringComparer.Ordinal);
            m.Validate(name => MusicPlayer.Phrase(library, m, name));
        })
        .Add<CreditSection>("credits", c => Count("lines", c.Lines.Length, 1000))
        .Decor("planets", "sounds", "music", "credits");

    private static void CheckLooks(PlanetAppearance p)
    {
        Color("lowColor", p.LowColor); Color("midColor", p.MidColor); Color("highColor", p.HighColor); Color("cliffColor", p.CliffColor);
        Color("poleColor", p.PoleColor); Color("glow", p.Glow, 1000);
        Color("plainColor", p.PlainColor); Color("sandColor", p.SandColor); Color("crackColor", p.CrackColor); Color("volcanoColor", p.VolcanoColor);
        Range("poleLatitude", p.PoleLatitude, 0, 90); Range("cityLights", p.CityLights, 0, 100); Range("craters", p.Craters, 0, 10);
        Range("fractures", p.Fractures, 0, 10); Range("relief", p.Relief, 0, 20);
        Range("bands", p.Bands, 0, 20); Range("storms", p.Storms, 0, 20); Range("strata", p.Strata, 0, 10); Range("boulders", p.Boulders, 0, 10);
        Range("gloss", p.Gloss, 0, 1); Require(p.Stones is not null && p.Ground is not null, "\"stones\" and \"ground\" may be left out, but not null.");
        Require(Enum.IsDefined(p.Stones!.Shape), "\"stones.shape\" is not known."); Range("stones.largest", p.Stones.Largest, 1, 30); Range("stones.clusters", p.Stones.Clusters, 0, 1); Range("stones.dust", p.Stones.Dust, 0, 1); Color("stones.color", p.Stones.Color, 1);
        Count("ground", p.Ground!.Length, PlanetAppearance.MostPatterns);
        foreach (var g in p.Ground)
        {
            Require(g is not null && Enum.IsDefined(g.Pattern) && Enum.IsDefined(g.On), "\"ground.pattern\" or \"ground.on\" is not known.");
            Range("ground.size", g!.Size, .05, 200); Range("ground.strength", g.Strength, 0, 3); Range("ground.echoes", g.Echoes, 0, 8); Range("ground.tone", g.Tone, 0, 1);
            Color("ground.color", g.Color, 1); Range("ground.cover", g.Cover, 0, 1); Range("ground.bare", g.Bare, 0, 1); Range("ground.glow", g.Glow, 0, 10);
        }
        if (p.Ocean is { } o)
        {
            Color("ocean.shallowColor", o.ShallowColor); Color("ocean.deepColor", o.DeepColor); Range("ocean.levelMeters", o.LevelMeters, -1e6, 1e6);
            Range("ocean.roughness", o.Roughness, 0, 1); Range("ocean.wind", o.Wind, 0, 30); Range("ocean.waves", o.Waves, 0, 3); Range("ocean.swell", o.Swell, 0, 10); Range("ocean.foam", o.Foam, 0, 1); Range("ocean.clarity", o.Clarity, .1, 200);
            if (o.FreezesBelow is { } cold) { Range("ocean.freezesBelow", cold, -200, 100); Require(p.Climate is not null, "\"ocean.freezesBelow\" needs a \"climate\" that says how cold it is."); }
        }
        if (p.Star is { } star)
        {
            Range("star.temperature", star.Temperature, 1700, 1e6); Range("star.spots", star.Spots, 0, 1); Range("star.grain", star.Grain, .1, 10); Range("star.prominences", star.Prominences, 0, 1); Range("star.corona", star.Corona, 0, 5);
        }
        if (p.Atmosphere is { } a)
        {
            Color("atmosphere.rayleigh", a.Rayleigh, 1); Color("atmosphere.mieColor", a.MieColor, 1); Color("atmosphere.absorption", a.Absorption, 1);
            Range("atmosphere.mie", a.Mie, 0, 1);
            Range("atmosphere.heightMeters", a.HeightMeters, 100, 1e8); Range("atmosphere.scaleHeightMeters", a.ScaleHeightMeters, 10, 1e8);
            Range("atmosphere.mieScaleHeightMeters", a.MieScaleHeightMeters, 10, 1e8);
            Range("atmosphere.mieAnisotropy", a.MieAnisotropy, -.99, .99); Range("atmosphere.groundHaze", a.GroundHaze, 0, 1);
            Range("atmosphere.sunsetDepth", a.SunsetDepth, 0, 100); Range("atmosphere.aureole", a.Aureole, 0, 1); Range("atmosphere.evenness", a.Evenness, 0, 1);
        }
        if (p.Clouds is { } c)
        {
            Color("clouds.color", c.Color); Range("clouds.coverage", c.Coverage, 0, 10); Range("clouds.altitudeMeters", c.AltitudeMeters, 0, 1e7);
            Range("clouds.windSpeed", c.WindSpeed, -1e5, 1e5);
        }
        if (p.Rings is { } r)
        {
            Color("rings.color", r.Color); Range("rings.innerRadius", r.InnerRadius, 1, 1000); Range("rings.outerRadius", r.OuterRadius, 1, 1000);
            Range("rings.opacity", r.Opacity, 0, 1);
            Require(r.OuterRadius > r.InnerRadius, "\"rings.outerRadius\" must be larger than \"rings.innerRadius\".");
        }
        if (p.Climate is not { } w) return;
        Color("climate.forest", w.Forest); Color("climate.grass", w.Grass); Color("climate.steppe", w.Steppe); Color("climate.desert", w.Desert);
        Color("climate.beach", w.Beach); Color("climate.tundra", w.Tundra);
        Range("climate.equatorCelsius", w.EquatorCelsius, -273, 1e4); Range("climate.poleCelsius", w.PoleCelsius, -273, 1e4);
        Range("climate.lapsePerKilometre", w.LapsePerKilometre, -1000, 1000);
        Range("climate.moistureScale", w.MoistureScale, 100, 1e9); Range("climate.moistureBias", w.MoistureBias, -10, 10);
    }

    private static void Color(string name, float[]? rgb, double most = 100)
    {
        if (rgb is null) return; if (rgb.Length != 3) throw new InvalidDataException($"\"{name}\" needs three numbers: red, green and blue.");
        foreach (float v in rgb) Range(name, v, 0, most);
    }
}
