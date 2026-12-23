using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Core;
using Game.Core.Content;
using Game.Craft;

namespace Game.Core.Vehicles;

/// <summary>One installed part with its resolved definition and craft-local pose.</summary>
public sealed record InstalledPart(string Id, PartDefinition Definition, PartPose Pose)
{
    /// <summary>Position in <see cref="CraftLoadout.Parts"/> and <see cref="CraftLoadout.Status"/>.</summary>
    public int Index { get; init; }
}

/// <summary>How full something is.</summary>
public readonly record struct Level(double Now, double Capacity) { public double Room => Math.Max(0, Capacity - Now); public double Share => Capacity > 0 ? Now / Capacity : 0; }

/// <summary>What one craft of a docked group carries. Kilograms, and joules for the charge.</summary>
public sealed record SectionStores(int Section, string Name, Level Propellant, Level Monopropellant, Level Charge, int Seats)
{ public Level Of(Flight.StoreKind kind) => kind == Flight.StoreKind.Propellant ? Propellant : Monopropellant; }

/// <summary>A compiled design plus its live resources, device states and staging.</summary>
/// <remarks>Layout-dependent answers are computed once; resources live in flat arrays because flight touches
/// them every tick. <see cref="State"/> is the immutable view of the propellant part of that.</remarks>
public sealed class CraftLoadout
{
    public CraftAssembly Assembly { get; }
    public IReadOnlyList<InstalledPart> Parts { get; }
    /// <summary>Live per-part condition, index-aligned with <see cref="Parts"/>. Treat as read-only outside flight rules.</summary>
    public PartStatus[] Status { get; }
    private readonly Dictionary<string, InstalledPart> _byId;

    internal readonly double[] Fuel; internal readonly bool[] Armed; internal readonly double[] Throttles; internal readonly EngineOutput[] Outputs;
    private readonly double[] _dry, _masses; private readonly bool[] _resting; private double _throttle; private int _nextStage; private CraftState? _state; private AeroGeometry? _aero;

    public CraftLoadout(CraftBlueprint blueprint, CraftState? state = null, IReadOnlyList<PartStatus>? status = null)
    {
        Assembly = CraftAssembly.Compile(blueprint);
        var definitions = Assembly.Blueprint.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        Parts = Assembly.Blueprint.Parts.Select((p, i) => new InstalledPart(p.Id, definitions[p.DefinitionId], Assembly.Poses[i]) { Index = i }).ToArray();
        _byId = Parts.ToDictionary(p => p.Id, StringComparer.Ordinal);
        if (status is not null && status.Count != Parts.Count) throw new InvalidDataException("Part condition does not match the craft.");
        Status = status?.ToArray() ?? Parts.Select(p => new PartStatus { MonopropellantKg = p.Definition.MonopropellantKg, ChargeJoules = p.Definition.ChargeJoules, AblatorKg = p.Definition.Ablator?.MassKg ?? 0 }).ToArray();
        for (int i = 0; i < Status.Length; i++) Check(Parts[i].Definition, Status[i]);
        Fuel = new double[Assembly.TankParts.Length]; Armed = new bool[Assembly.Blueprint.EngineGroups.Count]; _resting = new bool[Armed.Length];
        Throttles = new double[Assembly.EngineSlots.Length]; Outputs = new EngineOutput[Throttles.Length];
        _dry = Parts.Select(p => p.Definition.DryMassKg).ToArray(); _masses = new double[_dry.Length];
        State = state ?? Assembly.CreateInitialState();

        DryMassKg = _dry.Sum(); FuelCapacityKg = Parts.Sum(p => p.Definition.FuelKg);
        MonopropellantCapacityKg = Parts.Sum(p => p.Definition.MonopropellantKg); ChargeCapacityJoules = Parts.Sum(p => p.Definition.ChargeJoules);
        AblatorCapacityKg = Parts.Sum(p => p.Definition.Ablator?.MassKg ?? 0); CrewCapacity = Parts.Sum(p => PartRules.Crew(p.Definition));
        HeightMeters = Parts.Max(p => Assembly.SpanOf(p.Index).High); LowestMeters = Math.Min(0, Parts.Min(p => Assembly.SpanOf(p.Index).Low));
        RadiusMeters = Aero.MaxRadius;
        HasLandingGear = Parts.Any(p => p.Definition.Kind is PartKind.LandingGear or PartKind.LandingLeg);
        HasCommand = Parts.Any(p => p.Definition.IsCommand);
        int[] Where(Func<PartDefinition, bool> test) => Parts.Where(p => test(p.Definition)).Select(p => p.Index).ToArray();
        CommandParts = Where(d => d.IsCommand); WheelParts = Where(d => d.Wheel is not null); RcsParts = Where(d => d.Rcs is not null); ChuteParts = Where(d => d.Parachute is not null);
        PowerParts = Where(d => d.Solar is not null || d.GeneratorWatts > 0); AntennaParts = Where(d => d.Antenna is not null);
        _batteries = Where(d => d.ChargeJoules > 0); _bottles = Where(d => d.MonopropellantKg > 0);
        IdleWatts = Parts.Sum(p => p.Definition.Command?.IdleWatts ?? 0); LightWatts = Parts.Sum(p => p.Definition.Light?.Watts ?? 0);
        double hull = Parts.Where(p => !PartDimensions.IsSurfacePart(p.Definition)).Select(p => PartDimensions.Radius(p.Definition)).DefaultIfEmpty(.3).Max();
        Slenderness = (HeightMeters - LowestMeters) / (2 * hull); _heatLimits = Parts.Select(p => PartRules.MaxTemperature(p.Definition)).ToArray();
        _faceAreas = Parts.Select(p => Math.PI * PartDimensions.Radius(p.Definition) * PartDimensions.Radius(p.Definition)).ToArray();
        Warm = Status.Any(s => s.TemperatureK > 295);
    }

    // Index lists for the rules that run every tick.
    internal int[] CommandParts { get; }
    internal int[] WheelParts { get; }
    internal int[] RcsParts { get; }
    internal int[] ChuteParts { get; }
    internal int[] PowerParts { get; }
    internal int[] AntennaParts { get; }
    private readonly int[] _batteries, _bottles; private readonly double[] _heatLimits, _faceAreas;
    internal double IdleWatts { get; }
    internal double LightWatts { get; }
    /// <summary>Length over diameter of the hull, side parts ignored.</summary>
    public double Slenderness { get; }
    /// <summary>Whether any part is noticeably above ambient temperature.</summary>
    internal bool Warm { get; set; }
    internal double HeatLimit(int part) => _heatLimits[part];
    internal double FaceArea(int part) => _faceAreas[part];
    /// <summary>Highest temperature as a share of the part's own limit.</summary>
    internal double WorstHeat(out int part)
    {
        double worst = 0; part = 0;
        for (int i = 0; i < Status.Length; i++) { double share = (Status[i].TemperatureK - 290) / (_heatLimits[i] - 290); if (share > worst) { worst = share; part = i; } }
        return worst;
    }

    /// <summary>Sets the total charge, spreading the change so that every battery stays at a matching level.</summary>
    internal void SetCharge(double joules)
    {
        double now = ChargeJoules, room = ChargeCapacityJoules - now;
        foreach (int i in _batteries)
        {
            ref var s = ref Status[i]; double capacity = Parts[i].Definition.ChargeJoules;
            s.ChargeJoules = joules <= now ? (now > 0 ? s.ChargeJoules * (joules / now) : 0) : Math.Min(capacity, s.ChargeJoules + (capacity - s.ChargeJoules) * ((joules - now) / room));
        }
    }
    internal void DrainMonopropellant(double kg)
    {
        double now = MonopropellantKg; if (now <= 0) return;
        double left = now - kg <= 1e-9 ? 0 : (now - kg) / now;
        foreach (int i in _bottles) Status[i].MonopropellantKg *= left;
    }

    private static void Check(PartDefinition d, in PartStatus s)
    {
        static bool Within(double v, double max) => double.IsFinite(v) && v >= 0 && v <= max;
        if (!Within(s.MonopropellantKg, d.MonopropellantKg) || !Within(s.ChargeJoules, d.ChargeJoules) || !Within(s.AblatorKg, d.Ablator?.MassKg ?? 0) || !Within(s.TemperatureK, 1e5) || !Within(s.Opening, 1) || !Within(s.Cutback, 1) || !Enum.IsDefined(s.Phase))
            throw new InvalidDataException($"Invalid condition of part {d.Id}.");
    }

    public InstalledPart this[string instanceId] => _byId[instanceId];
    public bool Has(string instanceId) => _byId.ContainsKey(instanceId);
    public double DryMassKg { get; }
    public double FuelCapacityKg { get; }
    public double MonopropellantCapacityKg { get; }
    public double ChargeCapacityJoules { get; }
    public double AblatorCapacityKg { get; }
    public int CrewCapacity { get; }
    public double HeightMeters { get; }
    /// <summary>How far anything docked reaches below the craft's own lowest part; zero or negative.</summary>
    public double LowestMeters { get; }
    public double RadiusMeters { get; }
    public bool HasLandingGear { get; }
    public bool HasThrusters => RcsParts.Length > 0;
    public int PackedParachutes => ChuteParts.Count(i => Status[i] is { Broken: false, Phase: PartPhase.Stowed or PartPhase.Armed });
    public bool HasLights => LightWatts > 0 || Parts.Any(p => p.Definition.Light is not null);
    public bool HasFoldingPanels => Parts.Any(p => p.Definition.Solar is { Deployable: true });
    /// <summary>Whether anything aboard can fly the craft.</summary>
    public bool HasCommand { get; }
    public double FuelKg { get { double m = 0; foreach (double f in Fuel) m += f; return m; } }
    public double MonopropellantKg { get { double m = 0; foreach (ref readonly var s in Status.AsSpan()) m += s.MonopropellantKg; return m; } }
    public double ChargeJoules { get { double m = 0; foreach (ref readonly var s in Status.AsSpan()) m += s.ChargeJoules; return m; } }
    public double AblatorKg { get { double m = 0; foreach (ref readonly var s in Status.AsSpan()) m += s.AblatorKg; return m; } }
    /// <summary>Frontal area, used as the craft's collision size.</summary>
    public double DragArea => Math.PI * RadiusMeters * RadiusMeters;

    /// <summary>Drag, lift and exposure of the current layout.</summary>
    public AeroGeometry Aero => _aero ??= new(Assembly, i => Status[i].Phase == PartPhase.Deployed, i => Status[i].Broken);
    /// <summary>Call after a fairing opens or a part breaks.</summary>
    internal void LayoutChanged() => _aero = null;

    /// <summary>Propellant, arming and staging as an immutable snapshot. Setting it replaces the live values.</summary>
    public CraftState State
    {
        get => _state ??= new(Fuel.Select((m, t) => new TankFuel(Parts[Assembly.TankParts[t]].Id, m)).ToArray(),
            Armed.Select((a, g) => new EngineGroupState(Assembly.Blueprint.EngineGroups[g].Id, a, a ? _throttle : 0) { Resting = _resting[g] }).ToArray(), _nextStage);
        set
        {
            Assembly.ValidateState(value); _state = value; _nextStage = value.NextStage;
            for (int i = 0; i < Fuel.Length; i++) Fuel[i] = value.Tanks[i].MassKg;
            for (int i = 0; i < Armed.Length; i++) { Armed[i] = value.Engines[i].Armed; _resting[i] = value.Engines[i].Resting; }
            _throttle = value.Engines.Where(e => e.Armed).Select(e => e.Throttle).DefaultIfEmpty(0).Max(); _active = null;
        }
    }
    internal void SetThrottle(double throttle) { if (_throttle != throttle) { _throttle = throttle; _state = null; } }

    public bool HasNextStage => _nextStage < Assembly.Blueprint.Stages.Count;
    /// <summary>Fires a stage that only arms or deploys, without rebuilding the craft.</summary>
    internal void AdvanceStage(StageDefinition stage)
    {
        for (int g = 0; g < Armed.Length; g++) Armed[g] |= stage.ArmEngineGroupIds.Contains(Assembly.Blueprint.EngineGroups[g].Id);
        _nextStage++; _state = null; _active = null;
    }
    /// <summary>Crushes a part. It stays aboard as dead weight and spills whatever it held.</summary>
    internal void Break(int part)
    {
        ref var s = ref Status[part]; s.Broken = true; s.MonopropellantKg = s.ChargeJoules = 0;
        for (int t = 0; t < Fuel.Length; t++) if (Assembly.TankParts[t] == part) Fuel[t] = 0;
        _state = null; LayoutChanged();
    }
    /// <summary>Whether a craft of a docked group can still be flown, i.e. has a command part that works.</summary>
    internal bool Works(CraftSection section) => section.Parts.Any(i => Parts[i].Definition.IsCommand && !Status[i].Broken);
    /// <summary>Stages not fired yet, next first.</summary>
    public IReadOnlyList<StageDefinition> RemainingStages => Assembly.Blueprint.Stages.Skip(_nextStage).ToArray();

    // ---- propulsion ----------------------------------------------------

    /// <summary>Engines whose group is armed right now.</summary>
    public IEnumerable<InstalledPart> ActiveEngines { get { for (int e = 0; e < Throttles.Length; e++) if (Armed[Assembly.EngineSlots[e].Group]) yield return Parts[Assembly.EngineSlots[e].Part]; } }
    private (int[] Tanks, HashSet<string> Ids, double Capacity)? _active;
    private (int[] Tanks, HashSet<string> Ids, double Capacity) ActiveTanks
    {
        get
        {
            if (_active is { } known) return known;
            var tanks = new SortedSet<int>();
            foreach (var e in Assembly.EngineSlots) if (Armed[e.Group]) foreach (int t in Assembly.Pool(e.Pool)) tanks.Add(t);
            var made = (tanks.ToArray(), tanks.Select(t => Parts[Assembly.TankParts[t]].Id).ToHashSet(StringComparer.Ordinal), tanks.Sum(t => Assembly.DefinitionAt(Assembly.TankParts[t]).FuelKg));
            _active = made; return made;
        }
    }
    /// <summary>Tanks feeding an armed engine.</summary>
    public IReadOnlySet<string> ActiveTankIds => ActiveTanks.Ids;
    public double ActiveFuelKg { get { double m = 0; foreach (int t in ActiveTanks.Tanks) m += Fuel[t]; return m; } }
    public double ActiveFuelCapacityKg => ActiveTanks.Capacity;
    public double NominalExhaustVelocity => (ActiveEngines.FirstOrDefault() ?? Parts.FirstOrDefault(p => p.Definition.HasEngine))?.Definition.ExhaustVelocity ?? 3000;

    /// <summary>Thrust the armed, fuelled engines would make at a throttle; solid motors ignore the throttle.</summary>
    internal double ThrustAt(double throttle, double pressure)
    {
        double total = 0;
        foreach (var e in Assembly.EngineSlots)
        {
            if (!Armed[e.Group] || Status[e.Part].Broken || !HasFuel(e.Pool)) continue;
            var d = Assembly.DefinitionAt(e.Part); total += CraftAssembly.Performance(d, pressure).Thrust * (d.IsSolid ? 1 : throttle * (1 - Status[e.Part].Cutback));
        }
        return total;
    }
    /// <summary>Fuel that the same engines take at full throttle, kg/s.</summary>
    internal double FlowAt(double pressure)
    {
        double total = 0;
        foreach (var e in Assembly.EngineSlots)
        {
            if (!Armed[e.Group] || Status[e.Part].Broken || !HasFuel(e.Pool)) continue;
            var d = Assembly.DefinitionAt(e.Part); var (thrust, exhaust) = CraftAssembly.Performance(d, pressure); total += thrust / exhaust * (d.IsSolid ? 1 : 1 - Status[e.Part].Cutback);
        }
        return total;
    }
    private bool HasFuel(int pool) { foreach (int t in Assembly.Pool(pool)) if (Fuel[t] > 1e-9) return true; return false; }

    /// <summary>Burns one step: debits tanks and leaves the engine outputs in <see cref="Outputs"/>.</summary>
    internal void Burn(double throttle, double dt, double pressure)
    {
        for (int e = 0; e < Throttles.Length; e++)
        {
            var slot = Assembly.EngineSlots[e];
            Throttles[e] = !Armed[slot.Group] || Status[slot.Part].Broken ? 0 : Assembly.DefinitionAt(slot.Part).IsSolid ? 1 : throttle * (1 - Status[slot.Part].Cutback);
        }
        Assembly.Burn(Fuel, Throttles, dt, pressure, Outputs); _throttle = throttle; _state = null;
    }

    // ---- mass ----------------------------------------------------------

    private void FillMasses()
    {
        for (int i = 0; i < _masses.Length; i++)
        {
            ref readonly var s = ref Status[i]; var d = Assembly.DefinitionAt(i);
            _masses[i] = _dry[i] + s.MonopropellantKg + s.AblatorKg + (d.Fairing is { } f && s.Phase == PartPhase.Stowed ? f.ShellMassKg : 0);
        }
    }
    /// <summary>Everything aboard, right now.</summary>
    public double MassKg => Mass().MassKg;
    /// <summary>Rigid-body properties of everything aboard, right now.</summary>
    public MassProperties Mass()
    {
        FillMasses(); for (int t = 0; t < Fuel.Length; t++) _masses[Assembly.TankParts[t]] += Fuel[t];
        return Assembly.ComputeMass(_masses);
    }
    /// <summary>Remaining stages at an ambient pressure, starting with whatever is burning now (index -1 relative to the next stage).</summary>
    /// <param name="restarted">Counts engines that were shut down by hand as if they were running again.</param>
    public IReadOnlyList<StageStats> PlanStages(double ambientPressure = 1, double gravity = 9.80665, bool restarted = false)
    {
        FillMasses(); var shares = new double[Throttles.Length];
        for (int e = 0; e < shares.Length; e++) { ref readonly var s = ref Status[Assembly.EngineSlots[e].Part]; shares[e] = s.Broken ? 0 : restarted && s.Cutback >= 1 ? 1 : 1 - s.Cutback; }
        double[] about = [.. _masses, .. Fuel, .. Armed.Select(a => a ? 1.0 : 0), .. shares, _nextStage, gravity, ambientPressure]; ref var known = ref _plans[restarted ? 1 : 0];
        if (known is null || !Same<double>(known.About, about)) known = new(about, StagePlanner.Plan(Assembly, _masses, Fuel, Armed, _nextStage, gravity, ambientPressure, shares));
        return known.Stages;
    }

    /// <summary>The last plan and everything that went into it. Instruments and scripts ask far more often than anything changes, and a tall rocket takes a while.</summary>
    private sealed record KnownPlan(double[] About, IReadOnlyList<StageStats> Stages) { internal byte[]? State; internal IReadOnlyList<StageReadout>? Readouts; }
    private readonly KnownPlan?[] _plans = new KnownPlan?[2];
    private static bool Same<T>(T[] one, T[] other) where T : struct => MemoryMarshal.AsBytes(one.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(other.AsSpan()));

    /// <summary>The plan for people to read; see <see cref="StageAnalysis.Describe"/>.</summary>
    internal IReadOnlyList<StageReadout> Describe(double pressure, IReadOnlyList<StageStats> plan)
    {
        if (Array.Find(_plans, k => ReferenceEquals(k?.Stages, plan)) is not { } known) return StageAnalysis.Describe(this, pressure, plan);
        var state = new byte[Status.Length + 1]; for (int i = 0; i < Status.Length; i++) state[i] = (byte)((int)Status[i].Phase << 1 | (Status[i].Broken ? 1 : 0)); state[^1] = pressure > 0 ? (byte)1 : (byte)0;
        if (known.Readouts is null || !Same(known.State!, state)) (known.State, known.Readouts) = (state, StageAnalysis.Describe(this, pressure, plan)); return known.Readouts;
    }

    // ---- ground --------------------------------------------------------

    /// <summary>Outline of the hull and, when deployed, landing feet: the engine's ground-contact footprint.</summary>
    public Vec3d[] ContactPoints(bool gearDeployed) => ContactPoints(gearDeployed, out _);

    /// <param name="owners">Part index behind each point.</param>
    internal Vec3d[] ContactPoints(bool gearDeployed, out int[] owners)
    {
        var points = new List<Vec3d>(); var parts = new List<int>();
        int sides = Parts.Count > 60 ? 4 : 8;
        foreach (var part in Parts)
        {
            var d = part.Definition; double r = PartDimensions.Radius(d), h = PartDimensions.Height(d);
            void Add(in Vec3d local) { points.Add(part.Pose.Position + part.Pose.Orientation.Rotate(local)); parts.Add(part.Index); }
            if (PartDimensions.IsSurfacePart(d))
            {
                double depth = d.Solar is { Deployable: true } ? .15 : PartDimensions.Depth(d);
                Add(new(depth, 0, 0)); Add(new(depth, h, 0));
                if (d.Leg is { } leg && gearDeployed && !Status[part.Index].Broken) Add(new(leg.ReachMeters, -leg.DropMeters, 0));
                continue;
            }
            // Rims hidden between two stack neighbours can never touch first.
            foreach (bool top in new[] { false, true })
                if (Exposed(part, top)) for (int k = 0; k < sides; k++) { double a = 2 * Math.PI * k / sides, rim = top ? Math.Max(.05, PartDimensions.SkinRadius(d, h)) : r; Add(new(rim * Math.Cos(a), top ? h : 0, rim * Math.Sin(a))); }
            if (d.Kind == PartKind.LandingGear && gearDeployed && !Status[part.Index].Broken)
                for (int k = 0; k < 4; k++) Add(new Vec3d(Math.Cos(k * Math.PI / 2), 0, Math.Sin(k * Math.PI / 2)) * (1.64 * r) - Vec3d.UnitY * (2.8 * r));
        }
        owners = parts.ToArray(); return points.ToArray();
    }
    private bool Exposed(InstalledPart part, bool top)
    {
        double r = PartDimensions.Radius(part.Definition); if (Assembly.Blueprint.Docks is not null) return ExposedAnyhow(part, top, r);
        double y = part.Pose.Position.Y + (top ? PartDimensions.Height(part.Definition) : 0);
        foreach (var other in Parts)
        {
            if (other.Index == part.Index || PartDimensions.IsSurfacePart(other.Definition) || PartDimensions.Radius(other.Definition) < r - .01) continue;
            double x = other.Pose.Position.X - part.Pose.Position.X, z = other.Pose.Position.Z - part.Pose.Position.Z;
            if (x * x + z * z > .01) continue;
            double low = other.Pose.Position.Y, high = low + PartDimensions.Height(other.Definition);
            if (top ? Math.Abs(low - y) < .02 : Math.Abs(high - y) < .02) return false;
        }
        return true;
    }

    /// <summary>The same for craft whose parts do not all stand upright.</summary>
    private bool ExposedAnyhow(InstalledPart part, bool top, double r)
    {
        Vec3d axis = Assembly.AxisOf(part.Index), face = part.Pose.Position + axis * (top ? PartDimensions.Height(part.Definition) : 0);
        foreach (var other in Parts)
        {
            if (other.Index == part.Index || PartDimensions.IsSurfacePart(other.Definition) || PartDimensions.Radius(other.Definition) < r - .01) continue;
            Vec3d along = Assembly.AxisOf(other.Index); if (Math.Abs(Vec3d.Dot(along, axis)) < .99) continue;
            for (int end = 0; end < 2; end++)
            {
                Vec3d gap = other.Pose.Position + along * (end * PartDimensions.Height(other.Definition)) - face; double off = Vec3d.Dot(gap, axis);
                if (Math.Abs(off) < .02 && (gap - axis * off).LengthSquared <= .01 && Vec3d.Dot(along, axis) * (end == 0 ? 1 : -1) * (top ? 1 : -1) > 0) return false;
            }
        }
        return true;
    }

    // ---- docked craft --------------------------------------------------

    /// <summary>What one craft of a docked group carries.</summary>
    public SectionStores StoresOf(int section)
    {
        var s = Assembly.Sections[section]; double fuel = 0, tanks = 0, gas = 0, bottles = 0, charge = 0, batteries = 0; int seats = 0;
        for (int t = 0; t < Fuel.Length; t++) if (Pumpable(t, section)) { fuel += Fuel[t]; tanks += Parts[Assembly.TankParts[t]].Definition.FuelKg; }
        foreach (int i in s.Parts)
        {
            var d = Parts[i].Definition; ref readonly var now = ref Status[i]; seats += PartRules.Crew(d); if (now.Broken) continue;
            gas += now.MonopropellantKg; bottles += d.MonopropellantKg; charge += now.ChargeJoules; batteries += d.ChargeJoules;
        }
        return new(section, s.Name ?? "", new(fuel, tanks), new(gas, bottles), new(charge, batteries), seats);
    }
    private bool Pumpable(int tank, int section) { int part = Assembly.TankParts[tank]; return !Status[part].Broken && !Parts[part].Definition.IsSolid && Assembly.SectionAt(part) == section; }

    /// <summary>Pumps from one docked craft to another, emptying and filling every tank evenly. Returns the kilograms that went across.</summary>
    internal double Move(Flight.StoreKind kind, int from, int to, double kg)
    {
        Level source = StoresOf(from).Of(kind), sink = StoresOf(to).Of(kind); double moved = Math.Min(kg, Math.Min(source.Now, sink.Room)); if (!(moved > 0)) return 0;
        double keep = 1 - moved / source.Now, fill = moved / sink.Room;
        if (kind == Flight.StoreKind.Propellant)
        {
            for (int t = 0; t < Fuel.Length; t++)
                if (Pumpable(t, from)) Fuel[t] *= keep; else if (Pumpable(t, to)) { double room = Parts[Assembly.TankParts[t]].Definition.FuelKg; Fuel[t] = Math.Min(room, Fuel[t] + (room - Fuel[t]) * fill); }
            _state = null;
        }
        else foreach (int i in _bottles)
        {
            ref var s = ref Status[i]; if (s.Broken) continue; double room = Parts[i].Definition.MonopropellantKg; int section = Assembly.SectionAt(i);
            if (section == from) s.MonopropellantKg *= keep; else if (section == to) s.MonopropellantKg = Math.Min(room, s.MonopropellantKg + (room - s.MonopropellantKg) * fill);
        }
        return moved;
    }

    private HullShape? _hull; private int _hullStamp;
    /// <summary>The craft as something to bump into. Folding a panel or losing a part makes a new one.</summary>
    internal HullShape Hull(bool gearDeployed)
    {
        int stamp = gearDeployed ? 1 : 2; foreach (ref readonly var s in Status.AsSpan()) stamp = stamp * 31 + (int)s.Phase * 2 + (s.Broken ? 1 : 0);
        if (_hull is null || stamp != _hullStamp) { _hull = new(this, gearDeployed); _hullStamp = stamp; }
        return _hull;
    }

    // ---- files ---------------------------------------------------------

    public string SaveBlueprint() => JsonSerializer.Serialize(Assembly.Blueprint, GameJson.Indented);
    public static CraftLoadout LoadBlueprint(string json) =>
        new(JsonSerializer.Deserialize<CraftBlueprint>(json, GameJson.Options) ?? throw new InvalidDataException("Empty blueprint."));

    /// <summary>Top-to-bottom single stack: each engine burns the tanks above it, every
    /// decoupler becomes a stage, lowest first. The lowest engine is live from the start.</summary>
    public static CraftLoadout FromStack(IReadOnlyList<PartDefinition> parts)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] ids = parts.Select(p => { int n = counts[p.Id] = counts.GetValueOrDefault(p.Id) + 1; return $"{p.Id}#{n}"; }).ToArray();
        var nodes = parts.Select((p, i) => new PartInstanceDefinition(ids[i], p.Id,
            i == 0 ? null : new PartAttachment(ids[i - 1], AttachmentSocket.Bottom, AttachmentSocket.Top))).ToArray();
        var groups = new List<EngineGroupDefinition>(); var tanks = new List<string>(); var cuts = new List<(string Separator, int UpperGroup)>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Kind == PartKind.Tank) tanks.Insert(0, ids[i]);
            if (parts[i].Kind == PartKind.Engine) { groups.Add(new("engine:" + ids[i], [new(ids[i], tanks.ToArray())])); tanks.Clear(); }
            if (parts[i].Kind == PartKind.Decoupler) cuts.Add((ids[i], groups.Count - 1));
        }
        cuts.Reverse();
        var stages = cuts.Select((c, i) => new StageDefinition("stage-" + (i + 1), [c.Separator], c.UpperGroup >= 0 ? [groups[c.UpperGroup].Id] : [])).ToArray();
        return new(new CraftBlueprint(3, parts.Distinct().ToArray(), nodes, groups, stages));
    }
}
