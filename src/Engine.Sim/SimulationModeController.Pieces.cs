using System;
using Engine.Core;
namespace Engine.Sim;

public sealed partial class SimulationModeController
{
    /// <summary>
    /// Moves a PHYSICS vessel's tracked point by a body-frame offset, taking the ω × r difference in velocity
    /// with it. <see cref="Separate"/> leaves both halves on the old centre of mass; a caller that knows where
    /// each half's own centre lies uses this to put them where they really are. Applied to every piece with
    /// offsets measured from the common centre of mass, it conserves linear momentum, because Σ m·r = 0.
    /// </summary>
    /// <exception cref="InvalidOperationException">The vessel is not in PHYSICS mode.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset is not finite or exceeds 10 km.</exception>
    public void ShiftTrackedPoint(Vessel vessel, in Vec3d bodyOffset)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Physics)
            throw new InvalidOperationException($"'{vessel.Name}' is not in physics mode; only integrated vessels can be moved to a new centre of mass.");
        if (!(bodyOffset.Length <= 10000)) throw new ArgumentOutOfRangeException(nameof(bodyOffset));
        vessel.ShiftInternal(vessel.Orientation.Rotate(bodyOffset), vessel.PreviousOrientation.Rotate(bodyOffset),
            vessel.Orientation.Rotate(Vec3d.Cross(vessel.AngularVelocityBody, bodyOffset)));
    }
}
