using System;
using System.IO;
using Engine.Sim;
namespace Demo.Sandbox;
internal enum MissionPhase { Launch, Orbit, Coast, Return, Complete, Failed }
internal sealed record MissionProgress(MissionPhase Phase, long StartedTick, long LastTick,
    long CoastTicks = 0, double MaximumAltitude = 0, double LandingSpeed = 0, string Debrief = "");
internal sealed partial class SandboxSession
{
    internal MissionProgress? Mission { get; private set; }
    internal void BeginMission()
    {
        if (Ship.Mode != VesselMode.Landed || Condition != CraftCondition.Intact)
            throw new InvalidOperationException("Begin the mission with an intact craft on the surface.");
        Mission = new(MissionPhase.Launch, Clock.TickCount, Clock.TickCount);
        Status = "First Flight: launch, reach an 80–200 km orbit, coast for 30 seconds, then return safely.";
    }
    internal bool TargetOrbit()
    {
        if (Ship.Parent.Name != "Terra" || Ship.Mode == VesselMode.Landed) return false;
        var state = Ship.ParentRelativeState(Clock.CurrentSeconds);
        var orbit = OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, Ship.Parent.GravitationalParameter, Clock.CurrentSeconds);
        return orbit.Eccentricity < 1 && orbit.SemiMajorAxis * (1 - orbit.Eccentricity) - Ship.Parent.Radius >= 80000
            && orbit.SemiMajorAxis * (1 + orbit.Eccentricity) - Ship.Parent.Radius <= 200000;
    }
    private void UpdateMission()
    {
        if (Mission is not { } m || m.Phase is MissionPhase.Complete or MissionPhase.Failed) return;
        long elapsed = Clock.TickCount - m.LastTick;
        m = m with { LastTick = Clock.TickCount, MaximumAltitude = Math.Max(m.MaximumAltitude, Altitude) };
        if (Condition != CraftCondition.Intact)
            m = m with { Phase = MissionPhase.Failed, LandingSpeed = Ship.TouchdownSpeed,
                Debrief = $"Flight ended: {Condition}; touchdown {Ship.TouchdownSpeed:N1} m/s. Peak altitude {m.MaximumAltitude / 1000:N1} km." };
        else switch (m.Phase)
        {
            case MissionPhase.Launch:
                if (Altitude > 100 && Ship.Mode != VesselMode.Landed) m = m with { Phase = MissionPhase.Orbit };
                break;
            case MissionPhase.Orbit:
                if (TargetOrbit()) m = m with { Phase = MissionPhase.Coast, CoastTicks = 0 };
                break;
            case MissionPhase.Coast:
                // Only unpowered time inside the target orbit counts; leaving it resets the coast.
                m = m with { CoastTicks = Throttle == 0 && TargetOrbit() ? m.CoastTicks + elapsed : 0 };
                if (m.CoastTicks * Clock.FixedDeltaTime >= 30 && System["Terra"].Craters.Count > 0)
                    m = m with { Phase = MissionPhase.Return };
                break;
            case MissionPhase.Return:
                if (Ship.Mode == VesselMode.Landed && Ship.Parent.Name == "Terra")
                    m = m with { Phase = MissionPhase.Complete, LandingSpeed = Ship.TouchdownSpeed,
                        Debrief = $"First Flight complete! Orbit and asteroid observation achieved. Returned intact at {Ship.TouchdownSpeed:N1} m/s; {Fuel:N0} kg fuel left. Elapsed {(Clock.TickCount - m.StartedTick) * Clock.FixedDeltaTime:N0} s." };
                break;
        }
        Mission = m;
    }
    private void ValidateMission()
    {
        if (Mission is not { } m) return;
        if (!Enum.IsDefined(m.Phase) || m.StartedTick < 0 || m.LastTick < m.StartedTick || m.LastTick > Clock.TickCount ||
            m.CoastTicks < 0 || m.CoastTicks > m.LastTick - m.StartedTick || !double.IsFinite(m.MaximumAltitude) || m.MaximumAltitude < 0 ||
            !double.IsFinite(m.LandingSpeed) || m.LandingSpeed < 0 || m.Debrief is null)
            throw new InvalidDataException("Invalid mission progress.");

    }
}
