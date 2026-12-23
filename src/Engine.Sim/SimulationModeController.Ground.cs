using System;
using System.Collections.Generic;
using Engine.Core;
namespace Engine.Sim;

public sealed partial class SimulationModeController
{
    /// <summary>Replaces local-meter footprint samples. Empty restores point contact.
    /// A landed vessel is reseated immediately without changing its pose or touchdown speed.</summary>
    public void SetGroundContactPoints(Vessel vessel, IReadOnlyList<Vec3d> points)
    {
        RequireRegistered(vessel); ArgumentNullException.ThrowIfNull(points);
        Vec3d before = HullOrigin(vessel);
        vessel.SetGroundContactPointsInternal(points);
        if (points.Count == 0 && vessel.Mode == VesselMode.Landed && vessel.RestsOn.Count == 0)
        {
            var direction = vessel.LandedBodyFixedPosition.Normalized();
            vessel.EnterLanded(direction * vessel.Parent.SurfaceRadiusAt(direction),
                vessel.TouchdownSpeed, vessel.LandedBodyFixedOrientation);
        }
        else ReseatGround(vessel);
        LetFallIfMoved(vessel, before);
        RescheduleTransition(vessel);
    }
    /// <summary>Moves a landed vessel over the surface, as a hull drifts in water, and seats it again where it gets to.
    /// It keeps its attitude, so this is for metres and not for journeys. Tick-boundary operation.</summary>
    /// <param name="offset">Metres, parent-inertial axes. What points up or down in it is lost.</param>
    /// <exception cref="InvalidOperationException">The vessel is not landed, or lies on another one.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset is longer than 100 m or not finite.</exception>
    public void Drift(Vessel vessel, in Vec3d offset)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Landed || vessel.RestsOn.Count > 0) throw new InvalidOperationException($"'{vessel.Name}' does not stand on the surface, so it cannot drift over it.");
        if (!(offset.Length <= 100)) throw new ArgumentOutOfRangeException(nameof(offset));
        Vec3d before = HullOrigin(vessel), at = vessel.LandedBodyFixedPosition, moved = (at + (vessel.Parent.Rotation?.ToBodyFixed(offset, _clock.CurrentSeconds) ?? offset)).Normalized();
        vessel.MoveLandedInternal(moved * (vessel.GroundContactPoints.Count > 0 ? at.Length : vessel.Parent.SurfaceRadiusAt(moved)));
        ReseatGround(vessel); LetFallIfMoved(vessel, before); RescheduleTransition(vessel);
    }
    private static double GroundEntryRadius(Vessel vessel) => vessel.GroundContactPoints.Count == 0
        ? 0 : vessel.Parent.HighestSurfaceRadius + vessel.GroundContactExtent + vessel.CenterOfMass.Length + 1;
    private static double GroundClearance(Vessel vessel, Vec3d position, QuatD orientation,
        double time, out Vec3d arm)
    {
        arm = Vec3d.Zero;
        double radius = position.Length;
        // Conservative whole-body bound avoids transforming samples at orbital altitude.
        double ceiling = vessel.Parent.HighestSurfaceRadius;
        double extent = vessel.GroundContactExtent + vessel.CenterOfMass.Length;
        if (radius > ceiling + extent + 1) return radius - ceiling - extent;
        double minimum = double.PositiveInfinity;
        foreach (var point in vessel.GroundContactPoints)
        {
            Vec3d offset = orientation.Rotate(point - vessel.CenterOfMass);
            Vec3d contact = position + offset;
            Vec3d fixedPoint = vessel.Parent.Rotation?.ToBodyFixed(contact, time) ?? contact;
            double clearance = contact.Length - vessel.Parent.SurfaceRadiusAt(fixedPoint);
            if (clearance < minimum) { minimum = clearance; arm = offset; }
        }
        return minimum;
    }
    private static Vec3d SeatGround(Vessel vessel, Vec3d position, QuatD orientation, double time)
    {
        Vec3d radial = position.Normalized();
        // Fixed iteration count: deterministic even at terrain/rim boundaries.
        for (int i = 0; i < 12; i++)
        {
            double clearance = GroundClearance(vessel, position, orientation, time, out _);
            if (Math.Abs(clearance) < 1e-8) break;
            position -= radial * clearance;
        }
        return position;
    }
    private void ReseatGround(Vessel vessel)
    {
        if (vessel.Mode != VesselMode.Landed || vessel.GroundContactPoints.Count == 0 || vessel.RestsOn.Count > 0) return;
        double time = _clock.CurrentSeconds;
        var state = vessel.ParentRelativeState(time);
        var orientation = vessel.ParentRelativeAttitude(time).Orientation;
        var seat = SeatGround(vessel, state.Position, orientation, time);
        vessel.EnterLanded(vessel.Parent.Rotation?.ToBodyFixed(seat, time) ?? seat,
            vessel.TouchdownSpeed, vessel.LandedBodyFixedOrientation);
    }
}
