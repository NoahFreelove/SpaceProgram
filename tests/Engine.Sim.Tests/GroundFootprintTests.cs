using Engine.Core;
using Xunit;
namespace Engine.Sim.Tests;
public class GroundFootprintTests
{
    [Fact]
    public void FootprintForcesPhysicsBeforeContactOnTinyAirlessWorldDuringWarp()
    {
        var system = StarSystem.LoadFromJson("""{"name":"Rock","mu":1000000,"radius":1000,"physicsAltitude":1}""");
        var body = system.Root; var clock = new SimClock(.02); var controller = new SimulationModeController(clock);
        var orbit = OrbitalMechanics.FromStateVectors(new Vec3d(0, 1006, 0), new Vec3d(1, -2, 0), body.GravitationalParameter, 0);
        var ship = new Vessel("lander", body, orbit); controller.Register(ship);
        controller.SetMassProperties(ship, new MassProperties(1000, Vec3d.Zero, InertiaTensor.FromPrincipalMoments(1000, 1000, 1000)));
        controller.SetGroundContactPoints(ship, [new Vec3d(0, -5, 0)]);
        for (int i = 0; i < 100 && ship.Mode != VesselMode.Landed; i++) controller.Advance(1000);
        Assert.Equal(VesselMode.Landed, ship.Mode);
        Assert.InRange(ship.ParentRelativeState(clock.CurrentSeconds).Position.Length, 1004.99, 1005.01);
        var contact = ship.ParentRelativeState(clock.CurrentSeconds).Position - Vec3d.UnitY * 5;
        Assert.InRange(contact.Length - body.Radius, -1e-7, 1e-7);
    }
}
