using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
namespace Demo.Sandbox;
internal enum CraftCondition { Intact, Damaged, Wrecked }
internal sealed partial class SandboxSession
{
    private static Vec3d East(Vec3d radial)
    {
        var east = Vec3d.Cross(Vec3d.UnitY, radial);
        return east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX;
    }
    internal bool ToggleGear()
    {
        if (!Craft.Parts.Any(p => p.Kind == PartKind.LandingGear) || Condition != CraftCondition.Intact)
        { Status = "No working landing gear."; return false; }
        GearDeployed = !GearDeployed;
        Controller.SetGroundContactPoints(Ship, Craft.ContactPoints(GearDeployed));
        Status = GearDeployed ? "Landing gear deployed." : "Landing gear retracted.";
        return true;
    }
    private bool HasLandingSupport()
    {
        if (!GearDeployed || !Craft.Parts.Any(p => p.Kind == PartKind.LandingGear)) return false;
        Vec3d radial = Ship.ParentRelativeState(Clock.CurrentSeconds).Position.Normalized();
        QuatD q = Ship.ParentRelativeAttitude(Clock.CurrentSeconds).Orientation;
        if (Vec3d.Dot(q.Rotate(Vec3d.UnitY), radial) < .85) return false;
        double hull = Craft.ContactPoints(false).Min(p => Vec3d.Dot(q.Rotate(p), radial));
        return Craft.ContactPoints(true).Min(p => Vec3d.Dot(q.Rotate(p), radial)) < hull - .01;
    }
    private void GuideLanding()
    {
        RequestedWarp = 1;
        if (Ship.Mode == VesselMode.Landed || Condition != CraftCondition.Intact)
        { LandingAssist = false; Throttle = 0; return; }
        // Velocity feedback with a braking-distance descent envelope. Real fuel/force only.
        var state = Ship.ParentRelativeState(Clock.CurrentSeconds);
        var radial = state.Position.Normalized();
        double clearance = Math.Max(0, Altitude - Craft.Height);
        double gravity = Ship.Parent.GravitationalParameter / state.Position.LengthSquared;
        double available = MaximumThrust / Ship.MassKg;
        double targetDown = Math.Min(180, Math.Max(1, Math.Sqrt(2 * Math.Max(.1, available - gravity) * clearance) * .55));
        targetDown = Math.Min(targetDown, Math.Max(1, clearance * .25));
        Vec3d air = state.Velocity - Vec3d.Cross(Ship.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero, state.Position);
        Vec3d desired = -radial * targetDown;
        Vec3d acceleration = (desired - air) * .8 + radial * gravity;
        double up = Vec3d.Dot(acceleration, radial);
        if (up <= 0) { Throttle = 0; return; }
        // Pitch heading is fixed east; landing guidance supplies its full vector directly.
        LandingDirection = acceleration.Normalized();
        Throttle = Math.Clamp(acceleration.Length / Math.Max(1e-9, available), 0, 1);
    }
    private Vec3d LandingDirection = Vec3d.UnitY;
    private void MigrateFootprints(bool migrate)
    {
        foreach (var pair in new[] { new DetachedCraft("Ranger", Craft) }.Concat(Detached))
        {
            var vessel = Controller.Vessels.Single(v => v.Name == pair.VesselName);
            var expected = pair.Craft.ContactPoints(pair.VesselName == "Ranger" && GearDeployed);
            if (migrate) Controller.SetGroundContactPoints(vessel, expected);
            else if (!vessel.GroundContactPoints.SequenceEqual(expected)) throw new InvalidDataException("Craft and contact footprint disagree.");
        }
        if (Condition != CraftCondition.Intact && (Throttle != 0 || LandingAssist)) throw new InvalidDataException("Damaged craft commands thrust.");
    }
}
