using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>Relation to the selected target, inertial axes.</summary>
/// <param name="Offset">From the craft to the target.</param>
/// <param name="RelativeVelocity">The craft's velocity as seen from the target.</param>
public sealed record TargetReadout(string Name, CelestialBody? Body, Vessel? Vessel, Vec3d Offset, Vec3d RelativeVelocity)
{
    public double Distance => Offset.Length;
    public CelestialBody? Parent => Body?.Parent ?? Vessel?.Parent;
    public double Period => Body?.Orbit?.Period ?? (Vessel?.Mode == VesselMode.Rails ? Vessel.Orbit.Period : double.PositiveInfinity);
    public OrbitalState StateAt(double time) => Body?.ParentRelativeState(time) ?? (Vessel!.Mode == VesselMode.Rails ? OrbitalMechanics.ToStateVectors(Vessel.Orbit, time) : Vessel.ParentRelativeState(time));
    /// <summary>Orbit around <see cref="Parent"/>, when there is one.</summary>
    public OrbitalElements? Orbit => Body is not null ? Body.Orbit : Vessel?.Mode == VesselMode.Rails ? Vessel.Orbit : null;
}

public sealed partial class FlightSession
{
    /// <summary>Live reading of <see cref="Target"/>, or null when nothing valid is selected.</summary>
    public TargetReadout? TargetInfo
    {
        get
        {
            if (Target is null || Target == Active.VesselName) return null;
            double time = Clock.CurrentSeconds; var body = System.Bodies.FirstOrDefault(b => b.Name == Target); var vessel = body is null ? Controller.Vessels.FirstOrDefault(v => v.Name == Target) : null;
            if (body is null && vessel is null) return null;
            var parent = Vessel.Parent.AbsoluteState(time); var own = Vessel.ParentRelativeState(time);
            var other = body?.AbsoluteState(time) ?? Compose(vessel!.Parent.AbsoluteState(time), vessel.ParentRelativeState(time));
            return new(Target, body, vessel, other.Position - parent.Position - own.Position, parent.Velocity + own.Velocity - other.Velocity);
            static OrbitalState Compose(in OrbitalState a, in OrbitalState b) => new(a.Position + b.Position, a.Velocity + b.Velocity);
        }
    }
}
