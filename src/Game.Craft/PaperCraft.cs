using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Craft;

/// <summary>A fuelled craft whose staging sequence is played forward on paper: what is lit, what has gone, and what is left in the tanks.</summary>
internal sealed class PaperCraft
{
    private readonly CraftAssembly _craft; private readonly double[] _dry, _fuel, _flows, _masses; private readonly bool[] _lit, _gone, _open;
    /// <summary>Blueprint stage fired last; -1 before the first.</summary>
    internal int Stage { get; private set; } = -1;
    /// <summary>The shape that meets the air now.</summary>
    internal AeroGeometry Aero { get; private set; }
    /// <summary>Length over width of what is left of the stack, as flight reckons it for bending.</summary>
    internal double Slenderness { get; private set; }

    internal PaperCraft(CraftAssembly craft)
    {
        _craft = craft; int parts = craft.Blueprint.Parts.Count; _dry = new double[parts]; for (int i = 0; i < parts; i++) _dry[i] = PartRules.LoadedMass(craft.DefinitionAt(i));
        var state = craft.CreateInitialState(); _fuel = state.Tanks.Select(t => t.MassKg).ToArray(); _lit = state.Engines.Select(e => e.Armed).ToArray();
        _gone = new bool[parts]; _open = new bool[parts]; _masses = new double[parts]; _flows = new double[_fuel.Length]; Aero = new(craft); Slenderness = Slender();
    }
    private double Slender()
    {
        double high = double.NegativeInfinity, low = double.PositiveInfinity, hull = 0;
        for (int i = 0; i < _gone.Length; i++)
        {
            if (_gone[i]) continue; var (bottom, top) = _craft.SpanOf(i); high = Math.Max(high, top); low = Math.Min(low, bottom);
            if (!PartDimensions.IsSurfacePart(_craft.DefinitionAt(i))) hull = Math.Max(hull, PartDimensions.Radius(_craft.DefinitionAt(i)));
        }
        return (high - low) / (2 * (hull > 0 ? hull : .3));
    }

    internal bool IsGone(int part) => _gone[part];
    internal bool HasMoreStages => Stage + 1 < _craft.Blueprint.Stages.Count;
    /// <summary>Per part, propellant with the tank it is in. Good until the next call.</summary>
    internal double[] Masses()
    {
        Array.Clear(_masses);
        for (int i = 0; i < _masses.Length; i++) if (!_gone[i]) _masses[i] = _dry[i];
        for (int t = 0; t < _fuel.Length; t++) if (!_gone[_craft.TankParts[t]]) _masses[_craft.TankParts[t]] += _fuel[t];
        return _masses;
    }
    internal double MassKg { get { double sum = 0; foreach (double m in Masses()) sum += m; return sum; } }

    /// <summary>What has to burn out before the next stage; it changes only when one is fired.</summary>
    private HashSet<int>? _awaited;
    private double Available(in CraftAssembly.EngineSlot e)
    { double sum = 0; foreach (int t in _craft.Pool(e.Pool)) if (!_gone[_craft.TankParts[t]]) sum += _fuel[t]; return sum; }
    internal bool Runs(in CraftAssembly.EngineSlot e) => _lit[e.Group] && !_gone[e.Part] && Available(e) > 1e-6;

    /// <summary>Whether what burns now is worth waiting for: the engines that leave with the next stage, or any where none do.</summary>
    internal bool Burning()
    {
        for (int t = 0; t < _fuel.Length; t++) if (_fuel[t] < 1e-6) _fuel[t] = 0;
        var next = _awaited ??= StagePlanner.Awaited(_craft, Stage + 1, _lit, _gone);
        foreach (var e in _craft.EngineSlots) if (Runs(e) && (next.Count == 0 || next.Contains(e.Part))) return true;
        return false;
    }

    internal void Fire()
    {
        var stage = _craft.Blueprint.Stages[++Stage]; _awaited = null;
        foreach (int i in StagePlanner.Dropped(_craft, stage, _gone)) _gone[i] = true;
        foreach (string id in stage.DeployInstanceIds ?? [])
        {
            int i = _craft.IndexOf(id);
            if (_craft.DefinitionAt(i).Fairing is not { } shell) continue;
            _open[i] = true; _dry[i] = Math.Max(0, _dry[i] - shell.ShellMassKg);
        }
        for (int g = 0; g < _lit.Length; g++) _lit[g] |= stage.ArmEngineGroupIds.Contains(_craft.Blueprint.EngineGroups[g].Id);
        Aero = new(_craft, i => _open[i], i => _gone[i]); Slenderness = Slender();
    }

    /// <summary>Thrust in newtons, from engines that can be throttled and from solid motors that cannot.</summary>
    internal (double Throttled, double Solid) Thrust(double pressure)
    {
        double throttled = 0, solid = 0;
        foreach (var e in _craft.EngineSlots)
        {
            if (!Runs(e)) continue; var engine = _craft.DefinitionAt(e.Part); double force = CraftAssembly.Performance(engine, pressure).Thrust;
            if (engine.IsSolid) solid += force; else throttled += force;
        }
        return (throttled, solid);
    }

    /// <summary>What turns the craft, in newton metres: the strength of its steering, and the push of the air on hull and fins at a slip, over sin·cos and over sin² of it. Above zero it turns the nose further out of the wind. Drag is what the air has against turning, for every radian a second and every kilogram a square metre and second that goes by.</summary>
    /// <param name="share">Of full throttle. Engines that are throttled back steer less.</param>
    internal (double Steering, double Lift, double Broadside, double Drag) Balance(double pressure, double share, double q, double mach)
    {
        double middle = _craft.ComputeMass(Masses()).CenterOfMass.Y, steering = q * Aero.ControlArea * Math.Abs(Aero.ControlHeight - middle);
        foreach (var e in _craft.EngineSlots)
            if (Runs(e) && _craft.DefinitionAt(e.Part) is { IsSolid: false } engine) steering += CraftAssembly.Performance(engine, pressure).Thrust * share * Math.Abs(middle - _craft.Poses[e.Part].Position.Y) * AscentStability.GimbalRadians;
        for (int i = 0; i < _gone.Length; i++) if (!_gone[i] && _craft.DefinitionAt(i).Wheel is { } wheel) steering += wheel.TorqueNewtonMeters;
        return (steering, q * AscentStability.LiftRise(mach) * Math.Max(Aero.LiftSlopeX, Aero.LiftSlopeZ) * (Aero.LiftCenter.Y - middle), q * AscentStability.DragRise(mach) * Aero.CrossflowArea * (Aero.CrossflowCenter.Y - middle), Aero.PitchDamping(middle));
    }

    /// <summary>Takes from the tanks what the engines use in a step.</summary>
    internal void Drain(double throttle, double pressure, double seconds)
    {
        Array.Clear(_flows);
        foreach (var e in _craft.EngineSlots)
        {
            if (!Runs(e)) continue; var engine = _craft.DefinitionAt(e.Part); var (force, exhaust) = CraftAssembly.Performance(engine, pressure); double available = Available(e), share = engine.IsSolid ? 1 : throttle;
            foreach (int t in _craft.Pool(e.Pool)) if (!_gone[_craft.TankParts[t]]) _flows[t] += force * share / exhaust * _fuel[t] / available;
        }
        for (int t = 0; t < _fuel.Length; t++) _fuel[t] = Math.Max(0, _fuel[t] - _flows[t] * seconds);
    }

    /// <summary>What the tanks are still good for without air, m/s, the stages to come included.</summary>
    internal double DeltaVLeft(double gravity)
    {
        var dry = new double[_dry.Length]; for (int i = 0; i < dry.Length; i++) dry[i] = _gone[i] ? 0 : _dry[i];
        var fuel = new double[_fuel.Length]; for (int t = 0; t < fuel.Length; t++) fuel[t] = _gone[_craft.TankParts[t]] ? 0 : _fuel[t];
        return StagePlanner.Plan(_craft, dry, fuel, _lit, Stage + 1, gravity).Sum(s => s.DeltaVVacuum);
    }
}
