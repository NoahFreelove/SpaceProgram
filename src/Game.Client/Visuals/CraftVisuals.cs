using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Vehicle meshes, exhaust and other craft effects.</summary>
internal sealed class CraftVisuals(GameServices services) : IDisposable
{
    private readonly Dictionary<(PartDefinition, bool), (Mesh Mesh, SurfaceMaterial Material)[]> _meshes = [];

    internal void Draw(FlightSession session, FlightCraft craft, FlightCamera camera, double alpha)
    {
        var vessel = session.VesselOf(craft);
        Vec3d position = FlightView.RenderPosition(session, vessel, alpha);
        if ((position - camera.Position).Length > craft.Loadout.HeightMeters * 10000) return;
        QuatD orientation = vessel.ParentRelativeAttitude(session.Clock.CurrentSeconds).Orientation;
        Vec3d origin = position - orientation.Rotate(vessel.CenterOfMass);
        DrawLoadout(craft.Loadout, origin, orientation, craft.GearDeployed);
        double pressure = craft.IsDebris ? 0 : session.Telemetry.PressureAtm;
        foreach (var engine in craft.Engines)
            services.Renderer.DrawPlume(new(origin + orientation.Rotate(engine.Position), -orientation.Rotate(engine.Direction),
                (float)(PartRules.Diameter(engine.Part.Definition.Bottom) * .34), (float)engine.Throttle, (float)(1 - Math.Min(1, pressure)), new Vector3(1, .72f, .4f), engine.Part.Id.GetHashCode(StringComparison.Ordinal)));
    }

    /// <summary>Draws a vehicle anywhere: flight, hangar or menu backdrop.</summary>
    internal void DrawLoadout(CraftLoadout loadout, in Vec3d origin, in QuatD orientation, bool gearDeployed)
    {
        foreach (var part in loadout.Parts)
            DrawPart(part.Definition, new WorldTransform(origin + orientation.Rotate(part.Pose.Position), orientation * part.Pose.Orientation, 1), gearDeployed);
    }
    internal void DrawPart(PartDefinition part, in WorldTransform transform, bool gearDeployed)
    {
        bool deployed = part.Kind == PartKind.LandingGear && gearDeployed;
        if (!_meshes.TryGetValue((part, deployed), out var sections))
            _meshes[(part, deployed)] = sections = PartModels.Create(part, deployed).Select(s => (services.Renderer.CreateMesh(s.Mesh), new SurfaceMaterial(s.Color))).ToArray();
        foreach (var (mesh, material) in sections) services.Renderer.DrawMesh(mesh, material, transform);
    }
    public void Dispose() { foreach (var sections in _meshes.Values) foreach (var (mesh, _) in sections) mesh.Dispose(); _meshes.Clear(); }
}
