using System;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

// What the air does to a craft: forces, parachutes, heat and loads.
public sealed partial class FlightSession
{
    private const double SeaLevelDensity = 1.225; internal const double SpeedOfSound = 340, AmbientTemperature = 290;
    /// <summary>Convective heating per √ρ·v³, W/m²; sized so a bare capsule fails on return from low orbit and a shielded one does not.</summary>
    internal const double HeatingScale = 6.2e-4;
    /// <summary>Radiated power per T⁴ (emissivity 0.8) and heat stored per kelvin, both per square metre of skin.</summary>
    private const double Radiated = .8 * 5.670374e-8, SkinHeat = 15000;
    /// <summary>Bending load q·sinα·(length/diameter)² a stack stands, Pa, and the felt acceleration its joints stand, g.</summary>
    internal const double BendingLimit = 8e5, AccelerationLimit = 30;
    internal const string SpunApart = "Spun apart";

    private double _dynamicPressure; private Vec3d _airForce, _airTorque; private double _stress, _spinLoad;

    /// <summary>Drag rise near Mach 1, easing off above it.</summary>
    internal static double DragRise(double mach) => mach switch
    {
        < .8 => 1,
        < 1.1 => 1 + (mach - .8) / .3 * .75,
        _ => 1.1 + .65 * Math.Exp(-(mach - 1.1) / 1.2),
    };
    /// <summary>Lift slope peaks at Mach 1 and fades above it, so a stable subsonic rocket is less so at speed.</summary>
    internal static double LiftRise(double mach) => mach < .8 ? 1 : mach < 1 ? 1 + (mach - .8) : 1.2 / (1 + .35 * (mach - 1));

    private readonly record struct Airflow(double Density, double Speed, Vec3d Velocity, double Altitude)
    {
        public double DynamicPressure => .5 * Density * Speed * Speed;
        /// <summary>Unit direction of travel in body axes.</summary>
        public Vec3d Direction => Speed > 1e-6 ? Velocity / Speed : Vec3d.UnitY;
    }
    private Airflow FlowPast(Vessel vessel)
    {
        double time = Clock.CurrentSeconds; var state = vessel.ParentRelativeState(time); double altitude = state.Position.Length - vessel.Parent.Radius;
        double density = vessel.Parent.Atmosphere?.DensityAt(altitude) ?? 0;
        Vec3d air = state.Velocity - Vec3d.Cross(vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero, state.Position);
        return new(density, air.Length, vessel.ParentRelativeAttitude(time).Orientation.Conjugate().Rotate(air), altitude);
    }

    /// <summary>Gives the integrator this tick's coefficients: layout, Mach number and open canopies.</summary>
    private void Shape(FlightCraft craft, double dt)
    {
        var vessel = craft.Vessel; var flow = FlowPast(vessel); bool active = craft == Active;
        if (active) { _dynamicPressure = 0; _airForce = _airTorque = Vec3d.Zero; }
        if (flow.Density <= 0 && vessel.Aerodynamics is not null) return;
        var aero = craft.Loadout.Aero; Vec3d com = vessel.CenterOfMass; double mach = flow.Speed / SpeedOfSound, drag = DragRise(mach), lift = LiftRise(mach);
        double cloth = 0; Vec3d risers = Vec3d.Zero;
        foreach (int i in craft.Loadout.ChuteParts)
        {
            double area = CanopyArea(craft.Loadout, i); if (area <= 0) continue;
            var part = craft.Loadout.Parts[i]; cloth += area; risers += (part.Pose.Position + part.Pose.Orientation.Rotate(new Vec3d(0, PartDimensions.Height(part.Definition), 0))) * area;
        }
        if (cloth > 0)
        {
            risers /= cloth;
            // A canopy cannot stop a craft within one step however light the craft is.
            cloth = Math.Min(cloth, vessel.MassKg / Math.Max(1e-9, flow.Density * flow.Speed * Clock.FixedDeltaTime));
        }
        Vec3d side = aero.CrossflowCenter, wing = aero.LiftCenter; double pitching = aero.PitchDamping(com.Y), rolling = aero.RollDamping;
        if (vessel.Inertia is { } inertia && flow.Density > 0 && flow.Speed > 0)
        {
            double swing = Math.Min(inertia.Ixx, inertia.Izz), step = .5 * flow.Density * flow.Speed * Clock.FixedDeltaTime;
            side = WithinStep(side, com, aero.CrossflowArea * drag, swing, flow); wing = WithinStep(wing, com, Math.Max(aero.LiftSlopeX, aero.LiftSlopeZ) * lift, swing, flow);
            risers = WithinStep(risers, com, cloth, swing, flow); pitching = Math.Min(pitching, swing / step); rolling = Math.Min(rolling, inertia.Iyy / step);
        }
        var shape = new AerodynamicShape(aero.ForwardArea * drag, aero.BackwardArea * drag, aero.CrossflowArea * drag, aero.LiftSlopeX * lift, aero.LiftSlopeZ * lift,
            aero.AxialCenter, side, wing, pitching, rolling, cloth, risers);
        vessel.Aerodynamics = shape;
        if (!active || flow.Density <= 0) return;
        _dynamicPressure = flow.DynamicPressure;
        (_airForce, _airTorque) = shape.Evaluate(flow.Density, flow.Velocity, vessel.AngularVelocityBody, com);
    }

    /// <summary>Shortens the arm a force acts on where the swing it causes would outrun the fixed step, as it does for a scrap
    /// of a few kilograms in thick air. The force itself stays; whole craft are far too heavy to get here.</summary>
    private Vec3d WithinStep(in Vec3d point, in Vec3d com, double area, double inertia, in Airflow flow)
    {
        double dt = Clock.FixedDeltaTime, drag = .5 * flow.Density * flow.Speed * area; Vec3d arm = point - com; double length = arm.Length; if (drag <= 0 || length <= 0) return point;
        double longest = Math.Min(inertia / (drag * flow.Speed * dt * dt), Math.Sqrt(inertia / (drag * dt))); return length <= longest ? point : com + arm * (longest / length);
    }

    // ---- parachutes ----------------------------------------------------

    private static double CanopyArea(CraftLoadout loadout, int part)
    {
        var s = loadout.Status[part]; var c = loadout.Parts[part].Definition.Parachute!;
        return s.Phase switch { PartPhase.Reefed => c.ReefedArea * s.Opening, PartPhase.Deployed => c.ReefedArea + (c.DragArea - c.ReefedArea) * s.Opening, _ => 0 };
    }

    private void Canopies(FlightCraft craft, in Airflow flow, double dt)
    {
        var loadout = craft.Loadout; if (loadout.ChuteParts.Length == 0) return;
        double q = flow.DynamicPressure, pressure = flow.Density / SeaLevelDensity; double? height = null;
        foreach (int i in loadout.ChuteParts)
        {
            ref var s = ref loadout.Status[i]; var part = loadout.Parts[i]; var c = part.Definition.Parachute!;
            if (s.Phase is not (PartPhase.Armed or PartPhase.Reefed or PartPhase.Deployed)) continue;
            if (s.Phase == PartPhase.Armed)
            {
                if (pressure < c.MinPressure) continue;
                s.Phase = PartPhase.Reefed; s.Opening = 0;
                Raise(FlightEventKind.ParachuteDeployed, craft.VesselName, $"{part.Definition.Name} open", flow.Speed, part.Id);
            }
            double limit = s.Phase == PartPhase.Reefed ? c.MaxReefedPressure : c.MaxFullPressure;
            // A canopy still filling carries only its share of the load.
            if (q * Math.Max(.25, s.Opening) > limit)
            {
                s.Phase = PartPhase.Lost; s.Opening = 0;
                Raise(FlightEventKind.ChuteTorn, craft.VesselName, $"{part.Definition.Name} tore off at {flow.Speed:N0} m/s", flow.Speed, part.Id);
                continue;
            }
            s.Opening = Math.Min(1, s.Opening + dt / (s.Phase == PartPhase.Reefed ? 1.0 : 3.0));
            if (s.Phase == PartPhase.Reefed && s.Opening >= 1 && q < .9 * c.MaxFullPressure && (height ??= HeightAboveGround(craft.Vessel)) < c.FullAltitude)
            { s.Phase = PartPhase.Deployed; s.Opening = 0; Raise(FlightEventKind.ParachuteDeployed, craft.VesselName, $"{part.Definition.Name} fully open", flow.Speed, part.Id); }
        }
    }

    private double HeightAboveGround(Vessel vessel)
    {
        double time = Clock.CurrentSeconds; var position = vessel.ParentRelativeState(time).Position;
        return position.Length - vessel.Parent.SurfaceRadiusAt(vessel.Parent.Rotation?.ToBodyFixed(position, time) ?? position);
    }

    private ChuteSafety ChutesNow(CraftLoadout loadout, double q, double pressure)
    {
        var worst = ChuteSafety.None;
        foreach (int i in loadout.ChuteParts)
        {
            if (loadout.Status[i].Phase is not (PartPhase.Stowed or PartPhase.Armed)) continue;
            var c = loadout.Parts[i].Definition.Parachute!;
            var one = pressure < c.MinPressure ? ChuteSafety.Waiting : q > c.MaxReefedPressure ? ChuteSafety.Unsafe : q > .7 * c.MaxReefedPressure ? ChuteSafety.Risky : ChuteSafety.Safe;
            if (one > worst) worst = one;
        }
        return worst;
    }

    // ---- heat ----------------------------------------------------------

    /// <summary>Kelvin a second for skin at a temperature under a load, W/m².</summary>
    internal static double Warming(double t, double load) => (load - Radiated * (t * t * t * t - AmbientTemperature * AmbientTemperature * AmbientTemperature * AmbientTemperature)) / SkinHeat;
    /// <summary>Heats, cools and ablates every exposed part. Returns the first part past its limit, or -1.</summary>
    private static int Heat(CraftLoadout loadout, in Airflow flow, double dt)
    {
        double flux = HeatingScale * AtmospherePhysics.HeatFluxProxy(flow.Density, flow.Speed);
        if (flux < 200 && !loadout.Warm) return -1;
        int failed = -1; double hottest = AmbientTemperature; var aero = loadout.Aero; Vec3d direction = flow.Direction;
        var status = loadout.Status;
        for (int i = 0; i < status.Length; i++)
        {
            ref var s = ref status[i]; double t = s.TemperatureK, load = flux * aero.Exposure(i, direction);
            t += Warming(t, load) * dt;
            var d = loadout.Parts[i].Definition;
            if (d.Ablator is { } a && s.AblatorKg > 0 && t > a.TemperatureK)
            {
                double boiled = (t - a.TemperatureK) * SkinHeat * loadout.FaceArea(i) / a.JoulesPerKg;
                s.AblatorKg = Math.Max(0, s.AblatorKg - boiled); t = a.TemperatureK;
            }
            s.TemperatureK = t; hottest = Math.Max(hottest, t);
            if (t > loadout.HeatLimit(i) && failed < 0) failed = i;
        }
        loadout.Warm = hottest > AmbientTemperature + 5;
        return failed;
    }

    /// <summary>Radiative cooling over any length of time, from the closed form of dT/dt = -k·T⁴.</summary>
    private static void Cool(FlightCraft craft, double dt)
    {
        var loadout = craft.Loadout; if (!loadout.Warm) return;
        double hottest = 0;
        for (int i = 0; i < loadout.Status.Length; i++)
        {
            ref var s = ref loadout.Status[i]; double t = s.TemperatureK;
            s.TemperatureK = Math.Max(AmbientTemperature, Math.Min(t, Math.Pow(1 / (t * t * t) + 3 * Radiated / SkinHeat * dt, -1.0 / 3)));
            hottest = Math.Max(hottest, s.TemperatureK);
        }
        loadout.Warm = hottest > AmbientTemperature + 5;
    }

    // ---- consequences --------------------------------------------------

    /// <summary>The g its ends may be flung out at before the joints part. The pull at the middle of a spinning
    /// body grows with its length as well as with the g, so a small craft can whirl where a tall stack tears.</summary>
    internal static double SpinLimit(CraftLoadout loadout) => AccelerationLimit * Math.Max(1, SpinReferenceHeight / loadout.HeightMeters);
    private const double SpinReferenceHeight = 12;

    /// <summary>Centrifugal load on the part furthest from the spin axis, in g.</summary>
    private static double SpinLoad(Vessel vessel, CraftLoadout loadout)
    {
        Vec3d w = vessel.AngularVelocityBody, com = vessel.CenterOfMass; if (w.LengthSquared < 1) return 0;
        double worst = 0;
        foreach (var part in loadout.Parts) worst = Math.Max(worst, Vec3d.Cross(w, Vec3d.Cross(w, part.Pose.Position - com)).LengthSquared);
        return Math.Sqrt(worst) / StandardGravity;
    }

    /// <summary>Heat, canopies and structural load on the active craft after a tick in flight.</summary>
    private void Endure(FlightCraft craft, double dt)
    {
        var vessel = craft.Vessel; var loadout = craft.Loadout; var flow = FlowPast(vessel); double q = flow.DynamicPressure;
        double fling = _spinLoad = SpinLoad(vessel, loadout), spun = fling / SpinLimit(loadout);
        if (spun > 1 && Snap(craft, $"{SpunApart} at {fling:N0} g", spun)) return;
        if (flow.Density <= 0 && !loadout.Warm && craft.Engines.Count == 0) { _stress = spun; return; }
        Canopies(craft, flow, dt); Panels(craft, q);

        Vec3d thrust = Vec3d.Zero; foreach (var e in craft.Engines) thrust += e.Direction * e.ThrustNewtons;
        double g = (thrust + _airForce).Length / vessel.MassKg / StandardGravity, sideways = Math.Sqrt(Math.Max(0, 1 - flow.Direction.Y * flow.Direction.Y));
        double bending = q * sideways * loadout.Slenderness * loadout.Slenderness / BendingLimit;
        _stress = Math.Max(bending, Math.Max(g / AccelerationLimit, spun));
        if (Math.Max(bending, g / AccelerationLimit) > 1 && Snap(craft, bending >= g / AccelerationLimit ? "Broke up in the airflow" : $"Broke up at {g:N0} g", _stress)) return;
        if (_stress > .6 && !craft.StressWarned)
        { craft.StressWarned = true; Raise(FlightEventKind.Overstressed, craft.VesselName, bending >= Math.Max(g / AccelerationLimit, spun) ? "The airframe is bending. Point back into the airflow"
                : spun > g / AccelerationLimit ? $"Spinning hard: {fling:N0} g at the ends" : $"The airframe is straining at {g:N0} g", _stress); }
        else if (_stress < .4) craft.StressWarned = false;

        int failed = Heat(loadout, flow, dt); double worst = loadout.WorstHeat(out int hot);
        if (worst > .85 && !craft.HotWarned)
        { craft.HotWarned = true; Raise(FlightEventKind.Overheating, craft.VesselName, $"{loadout.Parts[hot].Definition.Name} is overheating", loadout.Status[hot].TemperatureK, loadout.Parts[hot].Id); }
        else if (worst < .7) craft.HotWarned = false;
        if (failed >= 0) Lose(craft, failed, "burned away");
    }
}
