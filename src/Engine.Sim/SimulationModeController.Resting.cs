using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
namespace Engine.Sim;

// Lying on something that is not the ground: a spent stage, a wreck, another craft.
public sealed partial class SimulationModeController
{
    /// <summary>How far a craft may shift before what lies on it is let go, metres. Reseating on unchanged ground moves it by nanometres.</summary>
    private const double Stirred = 1e-3;

    /// <summary>
    /// Physics → landed for a vessel that has come to rest on top of others: it is fixed to the rotating ground exactly where
    /// it is, not set down on the terrain below. When it has come to rest is a game rule, like whether a landing was survived.
    /// </summary>
    /// <remarks>
    /// It stays LANDED for as long as everything it rests on does. When one of those takes off, is removed or is moved in any way,
    /// it goes back to PHYSICS there and then and falls. Ground that gives way under all of them takes it along
    /// (<see cref="ReseatLandedVessels"/>). Tick-boundary operation.
    /// </remarks>
    /// <param name="supports">What it lies on; all of them landed on the same body.</param>
    /// <param name="touchdownSpeed">Kept as <see cref="Vessel.TouchdownSpeed"/>, m/s.</param>
    /// <exception cref="InvalidOperationException">The vessel is not in PHYSICS mode, or a support is not landed on its body.</exception>
    /// <exception cref="ArgumentException">There is no support.</exception>
    public void SettleOn(Vessel vessel, IReadOnlyList<Vessel> supports, double touchdownSpeed)
    {
        RequireFree(vessel); ArgumentNullException.ThrowIfNull(supports);
        if (supports.Count == 0) throw new ArgumentException("A vessel has to rest on something.", nameof(supports));
        if (!double.IsFinite(touchdownSpeed) || touchdownSpeed < 0) throw new ArgumentOutOfRangeException(nameof(touchdownSpeed));
        foreach (var support in supports)
        {
            RequireRegistered(support);
            if (support.Mode != VesselMode.Landed || !ReferenceEquals(support.Parent, vessel.Parent))
                throw new InvalidOperationException($"'{vessel.Name}' cannot rest on '{support.Name}', which has not landed on {vessel.Parent.Name}.");
        }
        double time = _clock.CurrentSeconds; var rotation = vessel.Parent.Rotation;
        vessel.EnterLanded(rotation?.ToBodyFixed(vessel.PhysicsPosition, time) ?? vessel.PhysicsPosition, touchdownSpeed,
            rotation is { } spin ? spin.OrientationAt(time).Conjugate() * vessel.Orientation : vessel.Orientation);
        vessel.RestOnInternal(supports);
        RescheduleTransition(vessel);
    }

    /// <summary>Where the hull of a landed vessel is, whatever its centre of mass does.</summary>
    private static Vec3d HullOrigin(Vessel vessel) => vessel.LandedBodyFixedPosition - vessel.LandedBodyFixedOrientation.Rotate(vessel.CenterOfMass);

    /// <summary>Whatever lies on a vessel falls: it is no longer there, or no longer where it was.</summary>
    private void LetFall(Vessel support)
    {
        foreach (Vessel vessel in _vessels)
            if (vessel.Mode == VesselMode.Landed && vessel.RestsOn.Contains(support)) SwitchToPhysics(vessel, engineManaged: true);
    }
    private void LetFallIfMoved(Vessel support, in Vec3d before)
    {
        if (support.Mode == VesselMode.Landed && (HullOrigin(support) - before).LengthSquared > Stirred * Stirred) LetFall(support);
    }

    /// <summary>The ground went up or down under everything that stands on it; what lies on top goes with it.</summary>
    /// <param name="sunk">Change of radius of the vessels standing on the ground itself, metres. Filled in for the others.</param>
    private int CarryAlong(CelestialBody body, Dictionary<Vessel, double> sunk)
    {
        double Of(Vessel vessel)
        {
            if (sunk.TryGetValue(vessel, out double by)) return by;
            by = vessel.RestsOn.Max(Of); double radius = vessel.LandedBodyFixedPosition.Length;
            vessel.MoveLandedInternal(vessel.LandedBodyFixedPosition * ((radius + by) / radius));
            return sunk[vessel] = by;
        }
        int moved = 0;
        foreach (Vessel vessel in _vessels) if (vessel.RestsOn.Count > 0 && ReferenceEquals(vessel.Parent, body)) { Of(vessel); moved++; }
        return moved;
    }

    /// <summary>Restores what rests on what from a save. What was left with nothing below it falls.</summary>
    internal void RestoreResting(IReadOnlyDictionary<Vessel, IReadOnlyList<string>> named)
    {
        var waiting = named.Keys.ToList();
        // From the ground up, so that a chain is whole before it is trusted and one that goes round in a circle never is.
        for (bool more = true; more;)
        {
            more = false;
            foreach (var vessel in waiting.ToArray())
            {
                var supports = named[vessel].Select(name => _vessels.FirstOrDefault(v => v.Name == name)).ToArray();
                if (supports.Length == 0 || supports.Any(s => s is null || s.Mode != VesselMode.Landed || s.Parent != vessel.Parent || waiting.Contains(s))) continue;
                vessel.RestOnInternal(supports!); waiting.Remove(vessel); more = true;
            }
        }
        foreach (var vessel in waiting) SwitchToPhysics(vessel, engineManaged: true);
    }
}
