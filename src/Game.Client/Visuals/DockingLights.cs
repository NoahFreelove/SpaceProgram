using System;
using System.Numerics;
using Engine.Core;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Visuals;

/// <summary>Lamps in the collars of docking ports. They come on by themselves while another craft is close, and stay on over a joint,
/// so that two craft can be told from the night behind them.</summary>
internal static class DockingLights
{
    internal const double Reach = 150;
    private static readonly Vector3 White = new(1, .95f, .87f);

    /// <summary>0..1: how brightly the ports of a craft are lit.</summary>
    internal static float Of(FlightSession session, FlightCraft craft)
    {
        if (craft.IsDebris || !HasPort(craft)) return 0;
        if (craft.Loadout.Assembly.Blueprint.Docks is { Count: > 0 }) return 1;
        var vessel = session.VesselOf(craft); double time = session.Clock.CurrentSeconds, nearest = double.MaxValue;
        Vec3d here = vessel.ParentRelativeState(time).Position;
        foreach (var other in session.Crafts)
            if (other != craft && !other.IsDebris && session.VesselOf(other) is var v && v.Parent == vessel.Parent && HasPort(other))
                nearest = Math.Min(nearest, (v.ParentRelativeState(time).Position - here).Length);
        return Fade(nearest);
    }
    internal static float Fade(double distance) => (float)Math.Clamp((Reach - distance) / 40, 0, 1);
    private static bool HasPort(FlightCraft craft)
    {
        foreach (var part in craft.Loadout.Parts.Each()) if (part.Definition.Docking is not null) return true;
        return false;
    }

    /// <summary>Light on the hull around every port in use, and a beam ahead of the free ones that look at another craft.</summary>
    internal static void Draw(SceneRenderer renderer, FlightSession session, FlightCraft craft, in Vec3d origin, in QuatD orientation, float strength)
    {
        if (strength <= 0) return; var assembly = craft.Loadout.Assembly;
        foreach (var part in craft.Loadout.Parts.Each())
        {
            if (part.Definition.Docking is null || craft.Loadout.Status[part.Index].Broken || assembly.FaceOf(part.Index) is not { } face) continue;
            var joint = assembly.JointAt(part.Id); if (joint is not null && joint.HostPortId != part.Id) continue;
            Vec3d at = origin + orientation.Rotate(face.Position), axis = orientation.Rotate(face.Axis), up = orientation.Rotate(face.Up);
            if (joint is null && !Faces(session, craft, axis)) continue;
            double r = Game.Craft.PartRules.Diameter(part.Definition.Top) / 2; float reach = (float)(16 + 12 * r);
            for (int side = -1; side <= 1; side += 2)
                EffectLight.Add(renderer, at + up * (side * (r * 1.2 + 1.5)) + axis * (joint is null ? .4 : 0), White * (.8f * strength), reach);
            if (joint is null) EffectLight.Add(renderer, at + axis * 3, White * (.65f * strength), 90);
        }
    }

    private static bool Faces(FlightSession session, FlightCraft craft, in Vec3d axis)
    {
        var vessel = session.VesselOf(craft); double time = session.Clock.CurrentSeconds; Vec3d here = vessel.ParentRelativeState(time).Position;
        foreach (var other in session.Crafts)
        {
            if (other == craft || other.IsDebris || session.VesselOf(other) is not { } v || v.Parent != vessel.Parent) continue;
            Vec3d to = v.ParentRelativeState(time).Position - here; if (to.Length < Reach && Vec3d.Dot(to, axis) > .2 * to.Length) return true;
        }
        return false;
    }
}
