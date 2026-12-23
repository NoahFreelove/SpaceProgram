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
