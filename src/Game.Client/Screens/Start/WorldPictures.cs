using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Screens.Start;

/// <summary>A small picture of every world, painted by the game's own renderer: one in a frame, the first time somebody looks at the list, as soon as
/// what it needs has been worked out elsewhere, and kept until the game ends. Until its picture is there a world is a disc of its own colour.</summary>
internal sealed class WorldPictures
{
    private const int Size = 128, Oversampled = 2, Patience = 40;
    private static readonly ConditionalWeakTable<UiHost, WorldPictures> Kept = [];
    private readonly GameServices _services; private readonly GlobeView _globe; private readonly Dictionary<(string System, string Body), nint> _images = []; private int _tries;

    private WorldPictures(GameServices services) { _services = services; _globe = new(services) { Turning = false, Heaven = false, Starlight = .2f }; }
    internal static WorldPictures For(GameServices services) => Kept.GetValue(services.Ui, _ => new(services));

    private Task<IReadOnlyList<SystemWorlds>>? _systems; private Task? _spots;
    /// <summary>Has other threads work out what the pictures and the first look at a world need. The main menu asks for it in every frame, so that nobody has to wait later.</summary>
    internal void ThinkAhead()
    {
        if (_spots is not null || _services.Renderer.WaitForTerrain) return; var content = _services.Content;
        _systems ??= Task.Run(() => StartChoice.SystemsOf(content)); if (!_systems.IsCompleted) return; var systems = _systems.GetAwaiter().GetResult();
        foreach (var system in systems) foreach (var body in system.System.Bodies) _services.Renderer.Prepare(FlightView.AppearanceOf(content, body), body.Radius);
        _spots = Task.Run(() => { foreach (var system in systems) foreach (var body in system.System.Bodies) StartChoice.BestSide(content, body); });
    }
    /// <summary>Whether a world can be painted without anybody waiting for it.</summary>
    private bool Ready(CelestialBody body) => _services.Renderer.WaitForTerrain || _spots is { IsCompleted: true } && _services.Renderer.Prepare(FlightView.AppearanceOf(_services.Content, body), body.Radius);

    /// <summary>For <see cref="Canvas.Image"/>, or 0 while there is none yet.</summary>
    internal nint this[string system, string body] => _images.GetValueOrDefault((system, body));

    /// <summary>Paints the next picture that is missing. Draws over the whole window, so it comes before the frame that shall be seen.</summary>
    /// <returns>Whether there is more to paint.</returns>
    internal bool PaintNext(IReadOnlyList<SystemWorlds> systems)
    {
        bool more = false; ThinkAhead();
        foreach (var system in systems) foreach (var group in system.Groups) foreach (var body in group.Worlds)
        {
            var key = (system.Definition.Id, body.Name); if (_images.ContainsKey(key)) continue;
            more = true; if (!Ready(body)) continue; Paint(system.Definition, body, key); return true;
        }
        return more;
    }

    private void Paint(WorldDefinition world, CelestialBody body, (string, string) key)
    {
        var renderer = _services.Renderer; int side = Size * Oversampled; bool ringed = FlightView.AppearanceOf(_services.Content, body).Rings is not null;
        double share = (ringed ? .30 : .47) * side / renderer.Height; _globe.Share = share; _globe.Show(world, body, StartChoice.BestSide(_services.Content, body)); _globe.Render();
        // The ground arrives a tile at a time.
        if (renderer.TilesMissing > 0 && ++_tries < Patience) return;
        _tries = 0; var pixels = renderer.ReadSquare(renderer.Width / 2, renderer.Height / 2, side, Size); CutOut(pixels, (float)(share * renderer.Height / Oversampled), ringed || body.Atmosphere is not null || FlightStart.IsStar(body));
        _images[key] = _services.Ui.CreateImage(Size, Size, pixels);
    }

    /// <summary>Takes the sky away. What glows beside the globe, air and rings, keeps as much of itself as it is bright.</summary>
    private static void CutOut(byte[] pixels, float radius, bool glows)
    {
        for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++)
        {
            int i = (y * Size + x) * 4; float away = Vector2.Distance(new(x + .5f, y + .5f), new(Size / 2f)), solid = Math.Clamp(radius + .5f - away, 0, 1);
            float bright = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) / 255f, edge = Math.Clamp((Size / 2f - away) / 5, 0, 1), beside = glows ? Math.Clamp((bright - .08f) * 1.6f, 0, 1) * edge : 0; pixels[i + 3] = (byte)(255 * Math.Max(solid, beside));
        }
    }
}
