using System;

namespace Game.Craft;

public enum AscentManner
{
    /// <summary>The air itself keeps the nose forward.</summary>
    Steady,
    /// <summary>The air pushes the nose aside, and the engines, wheels and fins have the strength to push it back.</summary>
    Steered,
    /// <summary>A small slip is more than the steering can correct.</summary>
    Unstable,
}

/// <summary>What there is to fly through on the way up.</summary>
/// <param name="Top">Height at which it ends, metres.</param>
public readonly record struct AscentAir(double SeaLevelDensity, double ScaleHeight, double Top)
{
    public static readonly AscentAir Terra = new(1.225, 5000, 70000);
    /// <summary>On the scale of the engines: 1 is Terra at sea level.</summary>
    internal double Pressure => SeaLevelDensity / Terra.SeaLevelDensity;
}

/// <summary>Whether a craft keeps its nose forward on the way up from Terra or another world, judged at the worst moment of the climb.</summary>
/// <remarks>
/// The balance on the pad says little: there is no wind there yet, and tanks drain and boosters leave before the air is
/// thickest. So the craft is flown on paper, full throttle along an ordinary gravity turn, and at every step the moment that
/// turns it away from the airflow is compared with what it can steer with.
/// </remarks>
/// <param name="HoldsDegrees">How far the nose can stray from the airflow before steering no longer brings it back; 90 when it needs none.</param>
/// <param name="MarginMeters">How far the centre of pressure trails the centre of mass at that moment.</param>
/// <param name="DynamicPressure">Pascals at that moment.</param>
/// <param name="Stage">Blueprint stage flying at that moment; -1 before the first.</param>
public sealed record AscentStability(AscentManner Manner, double HoldsDegrees, double MarginMeters, double DynamicPressure, int Stage)
{
    /// <summary>Largest deflection of a steerable engine, as in flight.</summary>
    internal const double GimbalRadians = .06;
    private const double SpeedOfSound = 340, StepSeconds = .5, MostSlip = .08, ThinAir = 2000, Slack = .01;
    /// <summary>Full-throttle figures. Craft that hold less than some twenty degrees swap ends as soon as the pilot throttles
    /// back or a stage separates untidily.</summary>
    private const double NeedsAtLeast = 25, NeedsNoHelp = 60;

    /// <summary>The same rises near Mach 1 that flight uses.</summary>
    internal static double DragRise(double mach) => mach switch
    {
        < .8 => 1,
        < 1.1 => 1 + (mach - .8) / .3 * .75,
        _ => 1.1 + .65 * Math.Exp(-(mach - 1.1) / 1.2),
    };
    internal static double LiftRise(double mach) => mach < .8 ? 1 : mach < 1 ? 1 + (mach - .8) : 1.2 / (1 + .35 * (mach - 1));

    /// <summary>Null for a craft that does not leave the pad.</summary>
    /// <param name="over">The air it climbs through; Terra's when not given.</param>
    public static AscentStability? Of(CraftAssembly craft, double gravity = 9.80665, AscentAir? over = null)
    {
        var sky = over ?? AscentAir.Terra; double space = sky.Top * 8 / 7;
        int parts = craft.Blueprint.Parts.Count; var paper = new PaperCraft(craft);
        double height = 0, along = 0, rise = 0, worst = 90, margin = 0, pressureAtWorst = 0; int stageAtWorst = -1;
        bool thick = false;

        for (int step = 0; step < 1200; step++)
        {
            double speed = Math.Sqrt(along * along + rise * rise), air = Math.Exp(-height / sky.ScaleHeight);
            double q = .5 * sky.SeaLevelDensity * air * speed * speed, mach = speed / SpeedOfSound;
            if (thick && q < ThinAir) break;
            thick |= q >= ThinAir;

            while (!paper.Burning() && paper.HasMoreStages) paper.Fire();
            if (!paper.Burning()) { if (step == 0) return null; break; }

            var aero = paper.Aero;
            var body = craft.ComputeMass(paper.Masses());
            double mass = body.MassKg, middle = body.CenterOfMass.Y, thrust = 0, steering = 0;
            foreach (var e in craft.EngineSlots)
            {
                if (!paper.Runs(e)) continue;
                var engine = craft.DefinitionAt(e.Part);
                double force = CraftAssembly.Performance(engine, air * sky.Pressure).Thrust;
                thrust += force;
                if (!engine.IsSolid) steering += force * Math.Abs(middle - craft.Poses[e.Part].Position.Y) * GimbalRadians;
            }
            if (step == 0 && thrust < mass * gravity) return null;

            if (q >= ThinAir)
            {
                for (int i = 0; i < parts; i++) if (!paper.IsGone(i) && craft.DefinitionAt(i).Wheel is { } wheel) steering += wheel.TorqueNewtonMeters;
                steering += q * aero.ControlArea * Math.Abs(aero.ControlHeight - middle);
                double lead = aero.LiftCenter.Y - middle, slope = LiftRise(mach) * Math.Max(aero.LiftSlopeX, aero.LiftSlopeZ);
                double turning = q * slope * (lead - Slack * aero.Length);
                double holds = turning <= 0 ? 90 : Math.Min(90, steering / turning * 180 / Math.PI);
                if (holds < worst || worst >= 90 && (pressureAtWorst == 0 || -lead < margin))
                    (worst, margin, pressureAtWorst, stageAtWorst) = (holds, -lead, q, paper.Stage);
            }

            // Straight up at first, then over towards the horizon as the air thins, never far from the airflow.
            double wanted = height < sky.ScaleHeight * .1 ? Math.PI / 2 : (90 - 87 * Math.Sqrt(Math.Min(1, (height - sky.ScaleHeight * .1) / (sky.ScaleHeight * 9)))) * Math.PI / 180;
            double course = speed < 1 ? Math.PI / 2 : Math.Atan2(rise, along), nose = course + Math.Clamp(wanted - course, -MostSlip, MostSlip);
            double drag = q * DragRise(mach) * aero.ForwardArea;
            along += (thrust * Math.Cos(nose) - drag * Math.Cos(course)) / mass * StepSeconds;
            rise += ((thrust * Math.Sin(nose) - drag * Math.Sin(course)) / mass - gravity) * StepSeconds;
            height += rise * StepSeconds;
            // From here it coasts out of the air, and nobody lights the next stage before that.
            if (height < 0 || height + rise * Math.Max(0, rise) / (2 * gravity) > space) break;
            paper.Drain(1, air * sky.Pressure, StepSeconds);
        }
        var manner = worst >= NeedsNoHelp ? AscentManner.Steady : worst >= NeedsAtLeast ? AscentManner.Steered : AscentManner.Unstable;
        return new(manner, worst, margin, pressureAtWorst, stageAtWorst);
    }
}
