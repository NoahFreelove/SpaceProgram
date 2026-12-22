using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Screens.Hangar;

/// <summary>Draws the assembly hall, and the real launch site seen through its door.</summary>
/// <remarks>World axes are hall axes: +Y is up at the building and the planet's centre lies far below. The door faces the
/// pad, as it does on the site plan.</remarks>
internal sealed class HangarScene : IDisposable
{
    /// <summary>Late morning, square enough to the door that sunlight reaches the build stand.</summary>
    private static readonly Vec3d Sun = new Vec3d(.27, .60, -.83).Normalized();
    /// <summary>The floor is a slab: ground at the same level would show through it.</summary>
    private const double PadDistance = 716, FloorAboveGround = .3, DryLand = 4;
    private static readonly RoomLight Room = new(new(.06f, .06f, .062f), new(.13f, .128f, .122f), new(.05f, .05f, .052f), new(1.9f, 1.6f, 1.2f),
        new(1.0f, 1.1f, 1.25f), -Vector3.UnitZ, .43f);

    /// <summary>Other people's work, waiting along the walls: part, place, turn, and whether it lies on its side.</summary>
    private static readonly (string Part, double X, double Y, double Z, double Yaw, bool Lying)[] Stock =
    [
        ("tank-XL-long", -29, 3.1, 19, Math.PI / 2, true), ("tank-L", -27, 0, -16, .3, false), ("heavy-XL", -20, .9, -20, 0, false),
            ("tank-L-long", 27, 2.5, 39, Math.PI / 2, true),
        ("starter-L", 26, .9, 6, 0, false), ("nose-XL", 27, 0, -14, 1, false), ("solid-L", -24, 2.8, 38, 0, true), ("vacuum-M", 21, .9, 11, 0, false),
            ("command-L", 20, 0, -19, -.9, false),
    ];

    private readonly GameServices _services; private readonly List<(Mesh Mesh, SurfaceMaterial Material, HallSide Side)> _hall = [], _engineer = [], _pad = [];
    private readonly List<Texture2D> _textures = []; private readonly PlanetInstance _planet; private readonly double _padLevel;

    internal HangarScene(GameServices services)
    {
        _services = services; var renderer = services.Renderer; var textures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        Texture2D? Paint(string? name)
        {
            if (name is null) return null; if (textures.TryGetValue(name, out var known)) return known;
            var made = renderer.CreateTexture(HallGeometry.Texture(name)); _textures.Add(made); return textures[name] = made;
        }
        foreach (var piece in HallGeometry.Create())
            _hall.Add((renderer.CreateMesh(piece.Mesh), piece.Material with { Albedo = Paint(piece.Texture) }, piece.Side));
        foreach (var piece in HallGeometry.Engineer()) _engineer.Add((renderer.CreateMesh(piece.Mesh), piece.Material, piece.Side));
        _planet = Outside(services, out var pad, out _padLevel);
        foreach (var section in pad)
        {
            var texture = section.Skin is null ? null : renderer.CreateTexture(SiteSkins.Create(section.Skin)); if (texture is not null) _textures.Add(texture);
            _pad.Add((renderer.CreateMesh(section.Mesh), section.Material with { Albedo = texture, CastsShadow = false }, HallSide.Everywhere));
        }
    }

    /// <summary>The home world turned so that this building is on top of it, and the pad's own hardware.</summary>
    private static PlanetInstance Outside(GameServices services, out IReadOnlyList<PartModelSection> pad, out double padLevel)
    {
        var world = services.Content.Get<WorldDefinition>("systems", "sol"); var site = world.Site(); var body = world.Build()[site.Body];
        Vec3d up = site.BodyFixedDirection, east = Vec3d.Cross(Vec3d.UnitY, up).Normalized(), south = Vec3d.Cross(east, up);
        double ground = body.SurfaceRadiusAt(up);
        var look = services.Content.Get<PlanetAppearance>("planets", body.Name.ToLowerInvariant()); double sea = look.Ocean?.LevelMeters ?? -1e9;
        // Whatever the map says, nobody builds this below the high-water mark.
        double Shore(Vec3d d) => sea + DryLand * Math.Clamp(3 - (d - up).Length * body.Radius / 4000, 0, 1);
        ground = Math.Max(ground, body.Radius + sea + DryLand);
        double Height(double x, double z)
        {
            Vec3d d = (up * ground + east * x + south * z).Normalized();
            return Vec3d.Dot(d * Math.Max(body.SurfaceRadiusAt(d), body.Radius + Shore(d)), up) - ground;
        }
        var plan = new SitePlan(Height); plan.Compose(); pad = plan.Core.Build().Sections;
        // Hall +X is west and +Z is north, so that the door in the -Z wall looks south.
        QuatD turn = (FlightCameraFrame.Upright(up, Vec3d.UnitY) * QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI)).Conjugate();
        double floor = Height(0, -PadDistance) + FloorAboveGround; padLevel = -floor;
        Vec3d centre = turn.Rotate(up * -(ground + floor) + south * PadDistance);
        string name = body.Name;
        double radius = body.Radius, bound = (body.Terrain?.AmplitudeMeters ?? 0) + Math.Abs(body.SeaLevelAltitude ?? 0)
            + LaunchComplexVisuals.TerrainOffsetBound;
        return new(name, centre, turn, radius, look, d => Math.Max(body.SurfaceRadiusAt(d) - radius, Shore(d))
            + LaunchComplexVisuals.TerrainOffset(world, name, d, radius), bound + DryLand);
    }
    /// <summary>Starts the frame and draws the surroundings. The caller adds the craft and ends the frame.</summary>
    /// <param name="standBack">Radius of what is on the stand, so that people and lights keep clear of it.</param>
    internal void Begin(in HangarLens lens, double seconds, double standBack, double top, CraftVisuals parts)
    {
        var renderer = _services.Renderer;
        renderer.BeginFrame(new SceneView(new CameraState(lens.Position, lens.Orientation, lens.FieldOfView, .05), Sun * 1.5e11, 6.96e8, seconds,
            Exposure: 1, ExposureCeiling: 1.6f) { Room = Room });
        renderer.DrawPlanet(_planet); var still = new WorldTransform(Vec3d.Zero, QuatD.Identity, 1);
        foreach (var (mesh, material, side) in _hall) if (!Behind(side, lens.Position)) renderer.DrawMesh(mesh, material, still);
        var turned = new WorldTransform(new(0, _padLevel, -PadDistance), QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI), 1);
        foreach (var (mesh, material, _) in _pad) renderer.DrawMesh(mesh, material, turned);
        double beside = Math.Max(2.1, standBack + 1.3);
        var stands = new WorldTransform(new(beside * .55, 0, beside * -.84), QuatD.FromAxisAngle(Vec3d.UnitY, -.5), 1);
        foreach (var (mesh, material, _) in _engineer) renderer.DrawMesh(mesh, material, stands);
        foreach (var (id, x, y, z, yaw, lying) in Stock)
            if (_services.Parts.Find(id) is { } part)
            {
                var facing = QuatD.FromAxisAngle(Vec3d.UnitY, yaw); if (lying) facing *= QuatD.FromAxisAngle(Vec3d.UnitZ, -Math.PI / 2);
                parts.DrawPart(part, new WorldTransform(new(x, y, z), facing, 1), new PartPresentation(0));
            }
        foreach (var lamp in HallGeometry.WorkLights) renderer.AddLight(new(lamp.X, lamp.Y, lamp.Z), new Vector3(1, .80f, .55f) * .34f, 62);
        // Two floods on stands follow the size of the craft, one warm and one cool.
        double reach = standBack + 7 + top * .22;
        renderer.AddLight(new(reach, 2.5 + top * .55, reach * .9), new Vector3(1, .83f, .62f) * .75f, (float)(reach * 3.6));
        renderer.AddLight(new(-reach, 2 + top * .7, reach * .5), new Vector3(.72f, .86f, 1) * .4f, (float)(reach * 3.6));
    }

    private static bool Behind(HallSide side, in Vec3d eye) => side switch
    {
        HallSide.Left => eye.X < -HallGeometry.HalfWidth + 5, HallSide.Right => eye.X > HallGeometry.HalfWidth - 5,
        HallSide.Front => eye.Z < HallGeometry.Front + 4, HallSide.Back => eye.Z > HallGeometry.Back - 5, _ => false,
    };

    public void Dispose()
    { foreach (var (mesh, _, _) in _hall.Concat(_engineer).Concat(_pad)) mesh.Dispose(); foreach (var texture in _textures) texture.Dispose(); }
}
