using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using Demo.Common;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Engine.Sim;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Demo.Phase13b;

/// <summary>
/// Phase 13b demo — the phase's Invariant-11 deliverable, exercising every
/// 13b interface end to end THROUGH THE PUBLIC API ONLY (this project lives
/// outside Engine.Sim; nothing here reaches into an internal).
/// </summary>
/// <remarks>
/// <para>
/// Four beats, four keys:
/// </para>
/// <list type="bullet">
/// <item><b>X — shatter Luna.</b> One
/// <see cref="BodyStateController.BeginTransaction"/> stages
/// <see cref="BodyTransaction.RemoveBody"/>(Luna) plus
/// <see cref="BodyTransaction.SpawnDebrisFromPlan"/> of a
/// <see cref="DisruptionPlanner.PlanRing"/> solved AT THE COMMIT TICK, and
/// one <see cref="BodyStateController.Commit"/> either applies both or
/// refuses both. The panel prints planned Σm/ΣL from the plan record against
/// the achieved Σm/ΣL summed from the spawned field's own particles.</item>
/// <item><b>B — impactor.</b> Registers "Bolide" on the Phase 13a
/// steep-entry rails orbit (periapsis below the datum sphere) and lets the
/// existing round-7 auto-switching machinery fly it in. Its
/// <see cref="SimulationModeController.Touchdown"/> handler — which runs in
/// the post-step drain, where BodyStateController mutations are explicitly
/// legal (design record addendum §3.4) — commits ONE transaction cutting the
/// crater and spawning the ejecta field, then unregisters the impactor
/// through <see cref="SimulationModeController.Remove"/>.</item>
/// <item><b>H — intercept.</b> Puts Ranger on an exact collision course with
/// a chosen debris particle (rails retarget through
/// <see cref="SimulationModeController.SetRailsOrbit"/>, then
/// <see cref="SimulationModeController.SwitchToPhysics"/> so a collision
/// bubble exists at all) and the engine does the rest: broadphase promotion,
/// swept narrowphase, impulse, <see cref="SimulationModeController.DebrisImpact"/>.</item>
/// <item><b>Meteor shower.</b> No key — the ejecta field's low-periapsis
/// particles arm their own forced entries at spawn and burn up or strike the
/// ground on their own. The counter is a field-population delta (see
/// <see cref="AccountForRemovedParticles"/>).</item>
/// </list>
/// <para>
/// Camera is the map camera (Phase 3/4/9b/11/13a controls). Tint comes from
/// the same authored "tint" fields <see cref="SystemDisplay"/> reads for
/// Phase 11. No engine code was added for this demo.
/// </para>
/// </remarks>
public sealed partial class Phase13bApp : IEngineApp
{
    private const double VerticalFovRadians = Math.PI / 3.0;
    private const int OrbitLinePoints = 512;
    private const int ContextOrbitPoints = 256;

    /// <summary>Wide enough to frame Luna's whole orbit (a = 3.844e8 m) —
    /// and therefore the ring that replaces it — on the first frame.</summary>
    private const double InitialCameraDistance = 9.0e8;

    // ---- scenario authoring (this demo's own numbers, not derived) -------

    /// <summary>Ring particle count, pinned by the task brief.</summary>
    private const int RingParticleCount = 1200;

    /// <summary>Ring seed, pinned by the task brief (0x13B_0000).</summary>
    private const ulong RingSeed = 0x13B_0000UL;

    /// <summary>
    /// <see cref="DisruptionPlanner.PlanRing"/>'s band half-width for the
    /// pinned (seed, N, target) triple above. NOT a free choice: the planner
    /// refuses a draw whose conservation-corrected masses come out negative,
    /// and at this seed most band widths do exactly that. Swept offline over
    /// bandHalfWidthFraction ∈ {0.05, 0.10, … 0.95} against the shared
    /// system.json's Luna: only 0.30 and 0.35 produce a plan; every other
    /// value refuses with "non-positive particle mass". 0.30 is the lower
    /// (tighter, more ring-like) of the two. If Noah edits Luna's elements in
    /// system.json this may need re-sweeping — the refusal is loud, the panel
    /// prints it verbatim, and its remedy text ("try a different seed") is the
    /// planner's own.
    /// </summary>
    private const double RingBandHalfWidthFraction = 0.30;

    // Player: a Terra orbit that CROSSES Luna's (and therefore the ring the
    // disruption leaves behind) — periapsis well inside, apoapsis well
    // outside, so the debris-band warp rule engages the moment the ring
    // exists. Luna's own a = 3.844e8 m.
    private const double PlayerPeriapsisRadius = 2.0e8;
    private const double PlayerApoapsisRadius = 5.6e8;
    private const double PlayerMassKg = 4000.0;
    /// <summary>Cd·A, m². Also the ONLY source of the vessel's collision
    /// extent: <see cref="Vessel.CollisionRadius"/> is sqrt(A/π), so a vessel
    /// with no drag area cannot be struck by debris at all (13b B18).</summary>
    private const double PlayerDragArea = 12.0;

    // Impactor: Demo.Phase13a's reference impactor, verbatim (design record
    // §14's mass; the orbit is 13a's own scenario authoring).
    private const double ImpactorMassKg = 2.5e15;
    private const double ImpactorApoapsisAltitude = 5.0e5;   // 500 km
    private const double ImpactorPeriapsisDepth = 2.0e5;     // 200 km BELOW the datum surface

    // Ejecta thrown up by the impact — the meteor shower's source population.
    // Terra's atmosphere top is 140 km, so the band below (which starts 200 km
    // UNDER the surface) puts roughly a sixth of the draw on a conic that
    // reaches the air: those arm forced entries at spawn and come down.
    private const ulong EjectaSeedBase = 0x13B_E01AUL;
    private const int EjectaParticleCount = 400;
    private const double EjectaTotalMassKg = 4.0e6;          // 1e4 kg per rock
    private const double EjectaParticleRadius = 1.0;         // metre-scale rocks
    private const double EjectaPeriapsisDepth = 2.0e5;       // band floor, below the impact point
    private const double EjectaApoapsisAltitude = 3.6e6;     // band ceiling above the datum
    private const double EjectaMaxInclination = 1.2;         // rad; a broad, visibly 3-D spray

    // Intercept (H): where Ranger is placed relative to the target particle,
    // and how fast the two close. The offset stays inside
    // SimulationModeController.BubbleRadius (+ the particle's own radius) so
    // the broadphase promotes the particle on the very next chunk boundary.
    private const double InterceptOffsetMeters = 3.0e4;      // 30 km, inside the 50 km bubble
    private const double InterceptClosingSpeed = 300.0;      // m/s → ~100 s to contact

    /// <summary>
    /// Scalar fallback bound on |height| for Terra's composed surface, used
    /// only where <see cref="CraterAmplitudeGrid"/> is not consulted (it is
    /// the <c>heightAmplitude</c> argument the geometry requires alongside a
    /// height function). Carried over from Demo.Phase13a verbatim, including
    /// its reasoning: <see cref="CraterScaling.FromImpact"/>'s radius scales
    /// with (m·v²)^0.25 and the reference impactor tops out near 9 km of
    /// depth+rim relief (PRECISION §43's worked example). The LOD error metric
    /// subtracts the amplitude from every patch's camera distance, so an
    /// over-conservative bound pins the tessellator near a planet — which is
    /// exactly why the per-patch provider below exists.
    /// </summary>
    private const double CraterHeightAmplitude = 9.0e3;

    /// <summary>
    /// New non-root LOD patches uploaded per frame (13b B5). The library
    /// default is 8 and this demo keeps it: the ring adds particle draws, not
    /// patch churn, and the only burst of newly-needed patches here is the
    /// crater invalidation after an impact, which 8/frame absorbs in well
    /// under a second. Passed explicitly rather than defaulted so the knob is
    /// visible at the call site if Noah wants to tune it at UAT.
    /// </summary>
    private const int PatchBuildBudgetPerFrame = 8;

    /// <summary>
    /// Cube-face grid depth the per-patch amplitude provider bins craters
    /// into: 6·2^5·2^5 = 6144 cells, each about 0.044 rad of angular radius.
    /// Fine enough that a crater fattens only its own neighbourhood (a few
    /// tenths of a percent of the sphere), coarse enough that a rebuild is a
    /// few hundred thousand dot products.
    /// </summary>
    private const int AmplitudeGridDepth = 5;

    /// <summary>Master seed for BodyStateController's per-event substreams
    /// (design record §0.4). A literal, like every seed in this file —
    /// Invariant 6 admits no wall-clock input to the sim.</summary>
    private const ulong MasterSeed = 0x13BC0FFEEUL;

    /// <summary>Where the SOURCE copy of Demo.Phase11's system.json lives,
    /// relative to a repo root (see the csproj).</summary>
    private static readonly string SourceRelativeDirectory =
        Path.Combine("demos", "Demo.Phase11");

    private static readonly Vector4 SunTint = new(1.00f, 0.93f, 0.75f, 1f);
    private static readonly Vector4 DefaultBodyTint = new(0.50f, 0.55f, 0.60f, 1f);
    private static readonly Vector4 PlayerTint = new(0.30f, 0.85f, 0.95f, 1f);
    private static readonly Vector4 ImpactorTint = new(0.85f, 0.35f, 0.20f, 1f);
    private static readonly Vector4 PlayerOrbitColor = new(0.30f, 0.85f, 0.95f, 1f);
    private static readonly Vector4 ImpactorOrbitColor = new(0.95f, 0.45f, 0.25f, 1f);
    private static readonly Vector4 ContextOrbitColor = new(0.55f, 0.55f, 0.62f, 0.6f);
    private static readonly Vector4 RailsParticleColor = new(0.80f, 0.78f, 0.70f, 0.85f);
    private static readonly Vector4 PhysicsParticleColor = new(1.00f, 0.55f, 0.20f, 1f);
    private static readonly Vector4 ErrorColor = new(1.00f, 0.38f, 0.32f, 1f);
    private static readonly Vector4 GoodColor = new(0.45f, 0.90f, 0.55f, 1f);
    private const float RailsParticlePixels = 3f;
    private const float PhysicsParticlePixels = 7f;   // "slightly larger" (task brief)
    private const uint PlayerMarkerColor = 0xFFF0E050;
    private const uint ImpactorMarkerColor = 0xFF3050E0;   // ImGui ABGR

    /// <summary>
    /// Radial half-width, meters, of the shell around the camera that rails
    /// particles are evaluated in — see <see cref="DrawDebris"/>'s cull. Scaled
    /// with the map camera's zoom so a wide shot draws the whole ring and a
    /// close shot only evaluates what could plausibly be on screen, with a
    /// floor so a vessel-scale zoom still shows the band it is flying through.
    /// </summary>
    private const double ParticleCullZoomFactor = 4.0;
    private const double ParticleCullFloorMeters = 1.0e8;

    private enum FocusTarget { Terra, Player, Impactor }

    private sealed class OrbitLineCache
    {
        public OrbitalElements Elements;
        public CelestialBody? Parent;
        public double MaxRadius;
        public Vec3d[] Shape = [];
        public void Refresh(CelestialBody parent, in OrbitalElements elements)
        {
            double maxRadius = double.IsPositiveInfinity(parent.SoiRadius) ? elements.PeriapsisRadius * 50.0 : parent.SoiRadius;
            if (ReferenceEquals(Parent, parent) && Elements == elements && MaxRadius == maxRadius) return;
            Elements = elements; Parent = parent; MaxRadius = maxRadius;
            Shape = elements.IsHyperbolic
                ? OrbitSampler.SamplePositions(elements, OrbitLinePoints, maxRadius)
                : OrbitSampler.SamplePositions(elements, OrbitLinePoints);
        }
    }

    private readonly WindowLoop _loop;
    private readonly TimeWarp _warp = new();
    private readonly MapCamera _camera = new(InitialCameraDistance);
    private readonly string _resolvedPath;
    private readonly bool _resolvedFromSource;
    private readonly IReadOnlyDictionary<string, BodyDisplay> _display;
    private readonly List<(CelestialBody Body, Vec3d[] Shape)> _contextOrbits = [];
    private Vec3d[] _orbitWorldScratch = new Vec3d[OrbitLinePoints];
    private readonly OrbitLineCache _playerOrbitLine = new();
    private readonly OrbitLineCache _impactorOrbitLine = new();
    private readonly CraterAmplitudeGrid _amplitudes = new(AmplitudeGridDepth);
    /// <summary>Terra's crater list as of the last LOD-patch sync — see
    /// <see cref="SyncCraterPatches"/>.</summary>
    private readonly List<Crater> _knownCraters = [];

    // Mutable because F9 rebuilds the whole world from a save file (the
    // Demo.Phase5 pattern) — every one of these is replaced wholesale there.
    private SimClock _clock = new(fixedDeltaTime: 0.02);
    private StarSystem _system;
    private CelestialBody _terra;
    private SimulationModeController _controller;
    private BodyStateController _bodies;
    private Vessel _player;
    private Vessel? _impactor;

    private ForwardRenderer? _renderer;
    private ImGuiOverlay? _imgui;
    private LodSphereRenderer? _lodSphere;
    private Mesh? _sphereMesh;
    private Mesh? _cubeMesh;
    private double _lastFrameDelta;
    private int _framebufferHeight = 1080;
    private long _appliedWarp = 1;
    private string? _simError;
    private bool _showContext;
    private FocusTarget _focus = FocusTarget.Terra;
    private string _status =
        "Press B to drop an impactor on Terra, X to shatter Luna into a ring, H to fly into a rock.";

    // Ring bookkeeping (conservation readout).
    private int _ringFieldId = -1;
    private double _plannedMass;
    private Vec3d _plannedAngularMomentum;
    private double _achievedMass;
    private Vec3d _achievedAngularMomentum;
    private int _ringSpawnedCount;
    private double _ringEpochSeconds;
    private string? _lastRefusal;
    private string? _lastOrphaning;

    // Impact / hit / meteor bookkeeping.
    private int _ejectaFieldsSpawned;
    private bool _impactRecorded;
    private double _impactSpeed;
    private double _impactEnergyJoules;
    private DebrisImpactEventArgs? _lastHit;
    private int _hitCount;
    private int _hitsThisTick;
    private int _meteorCount;

    // Particle render scratch, reused across frames (no per-frame garbage).
    private Vector3[] _railsScratch = new Vector3[256];
    private Vector3[] _physicsScratch = new Vector3[64];

    private string SavePath => Path.Combine(AppContext.BaseDirectory, "phase13b-save.json");

    public Phase13bApp(WindowLoop loop)
    {
        _loop = loop;
        (_resolvedPath, _resolvedFromSource) = ResolvePath("system.json");
        Console.WriteLine($"Demo.Phase13b: resolved system.json -> {_resolvedPath} " +
                          $"(fromSource={_resolvedFromSource})");
        _system = StarSystem.LoadFromJsonFile(_resolvedPath);
        _display = SystemDisplay.Load(_resolvedPath);
        _terra = _system["Terra"];

        _controller = new SimulationModeController(_clock);
        _bodies = new BodyStateController(_system, _clock, _controller, MasterSeed);

        _player = new Vessel("Ranger", _terra, PlayerOrbit(_terra),
            massKg: PlayerMassKg, exhaustVelocity: 3200.0)
        {
            DragArea = PlayerDragArea,
        };
        _controller.Register(_player);
        GiveRangerRigidBody(_controller, _player);

        AttachWorld();
    }

    public double FixedDeltaTime => _clock.FixedDeltaTime;

    // ------------------------------------------------------------ scenario

    /// <summary>A Terra orbit crossing Luna's — the brief's "Luna-crossing"
    /// player. Its periapsis/apoapsis straddle the ring band the disruption
    /// leaves behind, which is what makes the debris-band warp rule
    /// (SimulationModeController.MaxDebrisWarpFactor) engage.</summary>
    private static OrbitalElements PlayerOrbit(CelestialBody terra)
    {
        double a = 0.5 * (PlayerPeriapsisRadius + PlayerApoapsisRadius);
        double e = (PlayerApoapsisRadius - PlayerPeriapsisRadius)
                 / (PlayerApoapsisRadius + PlayerPeriapsisRadius);
        return new OrbitalElements(
            SemiMajorAxis: a, Eccentricity: e, Inclination: 0.09,
            LongitudeOfAscendingNode: 2.18, ArgumentOfPeriapsis: 0.0,
            MeanAnomalyAtEpoch: 1.2, EpochSeconds: 0.0,
            GravitationalParameter: terra.GravitationalParameter);
    }

    /// <summary>Rails elements whose periapsis is deep below the datum sphere
    /// (Demo.Phase13a's impactor, verbatim): the apoapsis stays above the
    /// atmosphere top, so the orbit is an ordinary ellipse until the EXISTING
    /// auto-switching machinery forces PHYSICS at the atmosphere-top
    /// crossing.</summary>
    private static OrbitalElements ImpactorOrbit(CelestialBody terra, double epochSeconds)
    {
        double apoapsis = terra.Radius + ImpactorApoapsisAltitude;
        double periapsis = terra.Radius - ImpactorPeriapsisDepth;
        double a = 0.5 * (apoapsis + periapsis);
        double e = (apoapsis - periapsis) / (apoapsis + periapsis);
        return new OrbitalElements(
            SemiMajorAxis: a, Eccentricity: e, Inclination: 0.3,
            LongitudeOfAscendingNode: 0.6, ArgumentOfPeriapsis: 0.0,
            MeanAnomalyAtEpoch: 2.6, EpochSeconds: epochSeconds,
            GravitationalParameter: terra.GravitationalParameter);
    }

    /// <summary>Ranger needs an inertia tensor for a debris impulse to
    /// produce a TUMBLE rather than only a Δv — the engine applies angular
    /// impulse "only for a vessel that HAS rotational inertia" (13b B14).
    /// A 4 t, ~3 m craft; the numbers are demo authoring.</summary>
    private static void GiveRangerRigidBody(SimulationModeController controller, Vessel vessel) =>
        controller.SetMassProperties(vessel, new MassProperties(
            PlayerMassKg, Vec3d.Zero,
            InertiaTensor.FromPrincipalMoments(6.0e3, 6.0e3, 3.0e3)));

    /// <summary>Which copy of Demo.Phase11's <paramref name="fileName"/> this
    /// run reads — the same walk Phase11App and Phase13aApp perform.</summary>
    private static (string Path, bool FromSource) ResolvePath(string fileName)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, SourceRelativeDirectory, fileName);
            if (File.Exists(candidate))
                return (Path.GetFullPath(candidate), true);
        }
        return (Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, fileName)), false);
    }

    /// <summary>Subscribes to the current world's events and rebuilds the
    /// derived per-world caches. Called once from the constructor and again
    /// after every F9 load, which replaces every object these hang off.</summary>
    private void AttachWorld()
    {
        _controller.Touchdown += OnTouchdown;
        _controller.DebrisImpact += OnDebrisImpact;
        _bodies.VesselOrphaned += OnVesselOrphaned;

        _contextOrbits.Clear();
        if (_terra.Parent is { } helios)
            foreach (CelestialBody body in FlightOrbitContext.BodiesInContext(helios))
                if (body.Orbit is { } orbit)
                    _contextOrbits.Add((body, OrbitSampler.SamplePositions(orbit, ContextOrbitPoints)));

        _playerOrbitLine.Parent = null;
        _impactorOrbitLine.Parent = null;
        _amplitudes.Invalidate();
        // The LOD renderer below is built fresh with an empty patch cache, so
        // there is nothing stale to invalidate: seed the crater watcher with
        // whatever this world already has rather than making it diff against
        // the previous world's list.
        _knownCraters.Clear();
        _knownCraters.AddRange(_terra.Craters);
        RebuildLodSphere();
    }

    // ------------------------------------------------- transactions (X, B)

    /// <summary>
    /// THE headline: one transaction removes Luna and spawns the
    /// conservation-corrected ring that replaces it (design record §8/§10,
    /// spec pin (h)). The plan is solved AT the commit tick — the transaction
    /// refuses a stale plan by design, because the per-particle masses conserve
    /// the angular momentum evaluated at that exact instant.
    /// </summary>
    private void ShatterLuna()
    {
        if (_ringFieldId >= 0)
        {
            _status = "Luna is already a ring — there is nothing left to shatter.";
            return;
        }

        if (!LunaExists())
        {
            _status = "No body named 'Luna' in this system — nothing to disrupt.";
            return;
        }
        CelestialBody luna = _system["Luna"];

        double t = _clock.CurrentSeconds;
        Vec3d burstOrigin = luna.AbsolutePosition(t) - _terra.AbsolutePosition(t);
        DisruptionPlan plan;
        try
        {
            plan = DisruptionPlanner.PlanRing(
                luna, RingParticleCount, RingSeed, RingBandHalfWidthFraction, t);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            // The planner's refusals lead with "try a different seed" — they
            // are architect-facing text, so they go on the panel verbatim.
            _lastRefusal = e.Message;
            _status = "PlanRing refused — see the refusal below.";
            return;
        }

        int fieldsBefore = _bodies.DebrisFields.Count;
        BodyTransaction transaction = _bodies.BeginTransaction();
        transaction.RemoveBody(luna);
        transaction.SpawnDebrisFromPlan(plan);
        try
        {
            _bodies.Commit(transaction);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            _lastRefusal = e.Message;
            _status = "Commit refused — Luna is still there and no debris was spawned.";
            return;
        }

        _burstOrigin = burstOrigin;
        _burstEpoch = t;
        _lastRefusal = null;
        _plannedMass = plan.PlannedTotalMass;
        _plannedAngularMomentum = plan.PlannedAngularMomentum;
        _ringEpochSeconds = t;
        if (NewestSpawnedField(fieldsBefore) is not { } ring)
        {
            // A spawn CAN be culled away entirely and the commit still succeeds
            // (BodyTransaction's own remarks); Luna is gone either way.
            _status = "Luna is gone, but the ring was fully culled by the " +
                      $"{BodyStateController.MaxDebrisParticles:N0}-particle cap — no field exists.";
            return;
        }
        _ringFieldId = ring.Id;
        _ringSpawnedCount = ring.Particles.Count;
        (_achievedMass, _achievedAngularMomentum) = SumMassAndAngularMomentum(ring, t);
        _status = $"Luna is gone. Ring field {ring.Id}: {ring.Particles.Count} particles, " +
                  $"r = [{ring.MinRadius:0.###e0}, {ring.MaxRadius:0.###e0}] m.";
    }

    /// <summary>
    /// The field a just-committed spawn appended, or null if it was culled away
    /// entirely. Fields appear in <see cref="BodyStateController.DebrisFields"/>
    /// in staging order (a spawn returns nothing — game code reads the list
    /// afterwards), but a spawn whose every particle loses the
    /// <see cref="BodyStateController.MaxDebrisParticles"/> cull leaves NO field
    /// behind and the commit still succeeds, so "last element" is only valid
    /// once the list is known to have grown.
    /// </summary>
    private DebrisField? NewestSpawnedField(int countBeforeCommit) =>
        _bodies.DebrisFields.Count > countBeforeCommit ? _bodies.DebrisFields[^1] : null;

    /// <summary>Registers the impactor on the steep-entry rails orbit and lets
    /// the engine fly it in — no per-tick help from this demo. Forced
    /// atmosphere entry, descent, and touchdown are all existing machinery
    /// (Phase 7 / Phase 13a).</summary>
    private void LaunchImpactor()
    {
        if (_impactor is not null)
        {
            _status = $"Bolide is already inbound ({_impactor.Mode}). Warp with '.'.";
            return;
        }
        var bolide = new Vessel("Bolide", _terra, ImpactorOrbit(_terra, _clock.CurrentSeconds),
            massKg: ImpactorMassKg, exhaustVelocity: 3000.0);
        _controller.Register(bolide);
        _impactor = bolide;
        _impactorOrbitLine.Parent = null;
        _focus = FocusTarget.Impactor;
        _status = "Bolide inbound on a sub-surface periapsis. Warp with '.' and watch it come in.";
    }

    /// <summary>
    /// Raised post-step with every vessel's state and SOI parent already
    /// settled (design record addendum §3.4) — which is exactly why calling
    /// BodyStateController mutators and SimulationModeController.Remove from
    /// here is legal. Noah's ratified UAT note 3: the impact commits ONE
    /// transaction that cuts the crater AND spawns the ejecta field, then the
    /// impactor is unregistered.
    /// </summary>
    private void OnTouchdown(TouchdownEventArgs args)
    {
        if (!ReferenceEquals(args.Vessel, _impactor))
        {
            _status = $"{args.Vessel.Name} touched down at {args.TouchdownSpeed:N1} m/s.";
            return;
        }

        double g = _terra.GravitationalParameter / (_terra.Radius * _terra.Radius);
        Crater crater = CraterScaling.FromImpact(
            args.BodyFixedDirection, args.VesselMassKg, args.TouchdownSpeed, g);

        int fieldsBefore = _bodies.DebrisFields.Count;
        BodyTransaction transaction = _bodies.BeginTransaction();
        transaction.AddCrater(_terra, crater);
        transaction.SpawnDebris(EjectaSpec(args.BodyFixedDirection));
        try
        {
            _bodies.Commit(transaction);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            _lastRefusal = e.Message;
            _status = "Impact transaction refused — no crater, no ejecta (see the refusal below).";
            return;
        }

        // Only now is the impactor gone: a refused commit above leaves it in
        // place so the refusal is inspectable against a live scene.
        _controller.Remove(args.Vessel);
        _impactor = null;
        _ejectaFieldsSpawned++;
        _lastRefusal = null;

        // The crater's own patch invalidation is handled by the shared
        // Generation watcher in Render (SyncCraterPatches) — which also covers
        // the craters the ENGINE cuts when a meteor hits the ground, and which
        // this handler has no other hook for.

        _impactRecorded = true;
        _impactSpeed = args.TouchdownSpeed;
        _impactEnergyJoules = 0.5 * args.VesselMassKg * args.TouchdownSpeed * args.TouchdownSpeed;
        _focus = FocusTarget.Terra;
        DebrisField? ejecta = NewestSpawnedField(fieldsBefore);
        _status = $"IMPACT — crater R={crater.RadiusMeters:N0} m, " +
                  (ejecta is { } field
                      ? $"ejecta field {field.Id} spawned. Meteors start coming down on their own."
                      : "ejecta fully culled by the particle cap — no field exists.");
    }

    /// <summary>
    /// The ejecta thrown up by one impact. <see cref="DebrisFieldSpec"/> has
    /// no positional anchor — it describes a radial/inclination BAND around
    /// the parent and draws Ω, ω and M₀ uniformly — so "at the impact site" is
    /// as literal as the public spawn surface allows: the band FLOOR is the
    /// surface radius under the impact point (so periapsis can dip below the
    /// ground there) and the spawn tick is the impact tick.
    /// </summary>
    private DebrisFieldSpec EjectaSpec(in Vec3d impactDirection) => new(
        Parent: _terra,
        Seed: EjectaSeedBase + (ulong)_ejectaFieldsSpawned,
        ParticleCount: EjectaParticleCount,
        TotalMassKg: EjectaTotalMassKg,
        MinPeriapsis: _terra.SurfaceRadiusAt(impactDirection) - EjectaPeriapsisDepth,
        MaxApoapsis: _terra.Radius + EjectaApoapsisAltitude,
        MaxInclination: EjectaMaxInclination,
        MeanParticleRadius: EjectaParticleRadius,
        DragArea: Math.PI * EjectaParticleRadius * EjectaParticleRadius);

    private void OnVesselOrphaned(VesselOrphanedEventArgs args) =>
        _lastOrphaning = $"{args.Vessel.Name} orphaned from '{args.FormerParentName}' " +
                         $"({args.Cause}) — now around {args.Vessel.Parent.Name} at " +
                         $"{args.NewParentRelativeState.Position.Length:0.###e0} m.";

    private void OnDebrisImpact(DebrisImpactEventArgs args)
    {
        _lastHit = args;
        _hitCount++;
        _hitsThisTick++;
    }

    // ---------------------------------------------------------- intercept

    /// <summary>
    /// Puts Ranger on an exact collision course with one debris particle, then
    /// switches it to PHYSICS — which is what creates the collision bubble in
    /// the first place (a rails vessel has none). Everything after that is the
    /// engine: broadphase promotion at the next chunk boundary, swept
    /// narrowphase per substep, impulse, DebrisImpact.
    /// </summary>
    /// <remarks>
    /// Geometry: place Ranger at <c>p + û·D</c> with velocity
    /// <c>v_p − û·c</c>, where û is the particle's own velocity direction.
    /// Their relative velocity is then exactly <c>û·c</c> pointing from Ranger
    /// to the particle, so the closest approach is zero up to the (nearly
    /// identical) gravity both feel over the ~100 s of closing.
    /// </remarks>
    private void InterceptDebris()
    {
        if (SelectInterceptTarget() is not var (field, particle))
        {
            _status = "No debris to intercept — press X (ring) or B (ejecta) first.";
            return;
        }
        if (!ReferenceEquals(field.Parent, _player.Parent))
        {
            _status = $"Ranger is around {_player.Parent.Name}; the debris is around " +
                      $"{field.Parent.Name}. Nothing to intercept from here.";
            return;
        }

        double t = _clock.CurrentSeconds;
        OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
        Vec3d along = state.Velocity.Normalized();
        Vec3d position = state.Position + along * InterceptOffsetMeters;
        Vec3d velocity = state.Velocity - along * InterceptClosingSpeed;

        try
        {
            if (_player.Mode == VesselMode.Physics)
                _controller.SwitchToRails(_player);
            _controller.SetRailsOrbit(_player, OrbitalMechanics.FromStateVectors(
                position, velocity, _player.Parent.GravitationalParameter, t));
            _controller.SwitchToPhysics(_player);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            _status = $"Intercept refused: {e.Message}";
            return;
        }

        _status = $"Ranger set up {InterceptOffsetMeters / 1000.0:N0} km ahead of field " +
                  $"{field.Id} particle {particle.Id} ({particle.MassKg:0.###e0} kg, " +
                  $"R={particle.RadiusMeters:0.###e0} m), closing at " +
                  $"{InterceptClosingSpeed:N0} m/s. Warp with '.'.";
    }

    /// <summary>
    /// The particle H aims at: the LOWEST-MASS rails particle whose periapsis
    /// clears its parent's atmosphere (so the intercept happens in vacuum
    /// rather than halfway into a reentry), ties broken by (field id, particle
    /// id) — a strict, deterministic total order. Lowest mass on purpose: a
    /// lunar-ring chunk masses ~1e19 kg, and <c>Δv = mₚ·v_rel/m_vessel</c>
    /// makes that hit a number rather than a tumble, so with an ejecta field
    /// present H prefers a rock. Falls back to ignoring the periapsis filter
    /// when nothing clears the air.
    /// </summary>
    private (DebrisField Field, DebrisParticle Particle)? SelectInterceptTarget()
    {
        (DebrisField, DebrisParticle)? best = null;
        (DebrisField, DebrisParticle)? fallback = null;
        double bestMass = double.PositiveInfinity;
        double fallbackMass = double.PositiveInfinity;

        foreach (DebrisField field in _bodies.DebrisFields)
            foreach (DebrisParticle particle in field.Particles)
            {
                if (particle.Mode != DebrisMode.Rails)
                    continue;
                if (particle.MassKg < fallbackMass)
                {
                    fallbackMass = particle.MassKg;
                    fallback = (field, particle);
                }
                if (particle.Orbit.PeriapsisRadius > field.Parent.AtmosphereTopRadius
                    && particle.MassKg < bestMass)
                {
                    bestMass = particle.MassKg;
                    best = (field, particle);
                }
            }
        return best ?? fallback;
    }

    // --------------------------------------------------------- save / load

    private void SaveWorld()
    {
        try
        {
            File.WriteAllText(SavePath, SaveDemoWorld());
            _status = $"saved -> {SavePath} (tick {_clock.TickCount:N0}, " +
                      $"{TotalParticles():N0} particles)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                    or ArgumentException or InvalidOperationException)
        {
            _status = $"save failed: {e.Message}";
        }
    }

    private void LoadWorld()
    {
        if (!File.Exists(SavePath))
        {
            _status = "no save file yet (F5 first)";
            return;
        }
        SaveGame.LoadResult loaded;
        string loadedJson;
        try
        {
            loadedJson = File.ReadAllText(SavePath);
            loaded = SaveGame.Load(loadedJson);
            ValidateDemoState(loadedJson, loaded.Clock.TickCount);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException
                                    or ArgumentException or InvalidOperationException)
        {
            _status = $"load failed: {e.Message}";
            return;
        }

        _system = loaded.System;
        _clock = loaded.Clock;
        _controller = loaded.Controller;
        _bodies = loaded.BodyController;
        _terra = _system["Terra"];
        _player = FindVessel("Ranger") ?? _controller.Vessels[0];
        _impactor = FindVessel("Bolide");
        _simError = null;
        _warp.Reset();
        ResetScenarioCountersForLoad();
        AttachWorld();
        RestoreDemoState(loadedJson);
        _status = $"loaded <- {SavePath} (tick {_clock.TickCount:N0}, " +
                  $"{_bodies.DebrisFields.Count} debris field(s), {TotalParticles():N0} particles). " +
                  "Session counters (meteors, hits) restart from zero — the save carries world " +
                  "state, not this demo's tallies.";
    }

    /// <summary>
    /// Re-bases the panel's session counters onto a loaded world (13b Task 14
    /// review round 1, fold-in 4). Two kinds of counter, handled differently:
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Derivable from loaded state</b> — <c>_ejectaFieldsSpawned</c> and
    /// <c>_impactRecorded</c> come from the loaded debris fields and Terra's
    /// crater list, so the panel can never again show "not launched — press B"
    /// beside a crater that proves otherwise. Deriving the ejecta counter from
    /// the field count also keeps the ejecta SEED a function of world state
    /// rather than of how the session got here: loading the same save in a
    /// fresh process and in a session that already dropped an impactor now
    /// produce the same next seed. (It is still only "same world → same seed",
    /// not "same file → same field ids"; a field culled to nothing would shift
    /// it. Determinism is preserved in the sense Invariant 6 asks for — the
    /// seed is a literal plus a state-derived integer, never a clock.)
    /// </para>
    /// <para>
    /// <b>Not derivable</b> — the meteor and hit tallies, the last hit's args,
    /// the impact speed/energy, and the disruption's planned Σm/|L| are
    /// history, and the save carries world state rather than this demo's
    /// bookkeeping (the <see cref="DisruptionPlan"/> record in particular is
    /// not serialized at all). They reset, and both the status line and the
    /// disruption panel section say so rather than showing stale numbers.
    /// </para>
    /// </remarks>
    private void ResetScenarioCountersForLoad()
    {
        _ejectaFieldsSpawned = _bodies.DebrisFields.Count;
        _impactRecorded = _terra.Craters.Count > 0;
        _impactSpeed = 0.0;
        _impactEnergyJoules = 0.0;
        _meteorCount = 0;
        _hitCount = 0;
        _hitsThisTick = 0;
        _lastHit = null;
        _lastRefusal = null;
        _lastOrphaning = null;
        _ringFieldId = -1;
        _ringSpawnedCount = 0;
        _plannedMass = 0.0;
        _plannedAngularMomentum = Vec3d.Zero;
        _achievedMass = 0.0;
        _achievedAngularMomentum = Vec3d.Zero;
        _ringEpochSeconds = 0.0;
    }

    /// <summary>Whether the disruption target is still in the system — the
    /// indexer throws on unknown names, and "Luna was already shattered (this
    /// session or a loaded one)" is an ordinary state, not an error.</summary>
    private bool LunaExists()
    {
        foreach (CelestialBody body in _system.Bodies)
            if (string.Equals(body.Name, "Luna", StringComparison.Ordinal))
                return true;
        return false;
    }

    private Vessel? FindVessel(string name)
    {
        foreach (Vessel vessel in _controller.Vessels)
            if (string.Equals(vessel.Name, name, StringComparison.Ordinal))
                return vessel;
        return null;
    }

    // --------------------------------------------------------------- input

    public void Initialize(IPlatformContext context)
    {
        _inputContext = _scriptedInput ? null : context;
        if (context.IsHeadless)
            return;

        GL gl = context.Gl!;
        var fb = context.Window!.FramebufferSize;
        _framebufferHeight = fb.Y;
        _renderer = new ForwardRenderer(gl, fb.X, fb.Y, _visualQuality == 2 ? 4 : 1, _visualQuality == 2 ? 1 : 2.0 / 3);
        context.Window!.FramebufferResize += size =>
        {
            _framebufferHeight = size.Y;
            _renderer.Resize(size.X, size.Y);
        };

        _sphereMesh = _renderer.CreateMesh(MeshGenerators.UvSphere(64, 32));
        _cubeMesh = _renderer.CreateMesh(MeshGenerators.Cube());
        _renderer.SetStarfield(new StarfieldOptions(Seed: 20260804, StarCount: 6144));
        RebuildLodSphere();

        _imgui = new ImGuiOverlay(gl, context.Window!, context.Input!);
        if (!_scriptedInput)
        {
            _camera.Attach(context.Input!);
            foreach (IKeyboard keyboard in context.Input!.Keyboards)
                keyboard.KeyDown += OnKeyDown;
        }
    }

    /// <summary>
    /// (Re)builds Terra's LOD sphere against the CURRENT body object — needed
    /// at startup and again after a load, which replaces every body. The drawn
    /// ground IS the physics ground (Phase 9b's invariant, extended to
    /// craters): the height function reads the SAME
    /// <see cref="CelestialBody.SurfaceRadiusAt"/> touchdown evaluates.
    /// </summary>
    private void RebuildLodSphere()
    {
        if (_renderer is null)
            return;
        _lodSphere?.Dispose();
        CelestialBody terra = _terra;
        _lodSphere = new LodSphereRenderer(
            _renderer,
            new LodSphereGeometry(
                terra.Radius,
                patchBudget: _visualQuality == 2 ? 640 : 192,
                heightFunction: d => terra.SurfaceRadiusAt(d) - terra.Radius,
                heightAmplitude: CraterHeightAmplitude,
                amplitudeProvider: _amplitudes.Amplitude),
            PatchBuildBudgetPerFrame);
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        switch (key)
        {
            case Key.Escape: _loop.RequestExit(); break;
            case Key.Period: _warp.Increase(); break;
            case Key.Comma: _warp.Decrease(); break;
            case Key.Slash: _warp.Reset(); break;
            case Key.V: ResetView(); break;
            case Key.C: _showContext = !_showContext; break;
            case Key.T: CycleFocus(); break;
            case Key.X: ArmDisruption(); break;
            case Key.K: _status = $"Rebuilt {_bodies.RebuildDebrisBands()} settled debris bands."; break;
            case Key.Q:
                SetVisualQuality((_visualQuality + 1) % 3);
                break;
            case Key.B: LaunchImpactor(); break;
            case Key.H: InterceptDebris(); break;
            case Key.A: _controller.AutoModeSwitching = !_controller.AutoModeSwitching; break;
            case Key.F5: SaveWorld(); break;
            case Key.F9: LoadWorld(); break;
        }
    }

    private void CycleFocus() => _focus = _focus switch
    {
        FocusTarget.Terra => FocusTarget.Player,
        FocusTarget.Player when _impactor is not null => FocusTarget.Impactor,
        _ => FocusTarget.Terra,
    };

    private void ResetView()
    {
        _camera.Distance = InitialCameraDistance;
        _camera.YawRadians = 0.0;
        _camera.PitchRadians = -1.1;
    }

    // ----------------------------------------------------------- sim/frame

    public void FixedTick()
    {
        UpdateBurn();
        _hitsThisTick = 0;
        int before = TotalParticles();
        try
        {
            _appliedWarp = _controller.Advance(_warp.Factor);
            _simError = null;
        }
        catch (InvalidOperationException e)
        {
            _appliedWarp = 1;
            _simError = e.Message;
        }
        AccountForRemovedParticles(before);
    }

    /// <summary>
    /// The meteor-shower counter. Nothing public reports a burn-up: a particle
    /// that ablates below <see cref="SimulationModeController.MinParticleMassKg"/>
    /// or strikes the ground is simply removed from its field (13b §9.6), and
    /// only <see cref="SimulationModeController.DebrisImpact"/> — the vessel
    /// hit — has an event. So this counts the population DELTA across one
    /// <see cref="SimulationModeController.Advance"/> and subtracts the hits
    /// that same call reported.
    /// </summary>
    /// <remarks>
    /// One documented under-count: the impact <see cref="OnTouchdown"/> handler
    /// runs INSIDE an Advance and spawns 400 ejecta particles, so any burn-up
    /// in that same call is masked by the net-positive delta (the guard below
    /// only accumulates positive removals). It is one Advance out of the whole
    /// session, at the instant the shower starts rather than during it.
    /// </remarks>
    private void AccountForRemovedParticles(int before)
    {
        int removed = before - TotalParticles() - _hitsThisTick;
        if (removed > 0)
            _meteorCount += removed;
    }

    private int TotalParticles()
    {
        int total = 0;
        foreach (DebrisField field in _bodies.DebrisFields)
            total += field.Particles.Count;
        return total;
    }

    public void FrameUpdate(double frameDeltaSeconds)
    {
        _retrogradeCommand = _inputContext?.Input?.Keyboards is [var kb, ..] && kb.IsKeyPressed(Key.G);
        _burnCommand = _retrogradeCommand || (_inputContext?.Input?.Keyboards is [var forward, ..] && forward.IsKeyPressed(Key.F));
        _lastFrameDelta = frameDeltaSeconds;
        _camera.Update(frameDeltaSeconds);
    }

    public void Render(double alpha)
    {
        double t = _clock.CurrentSeconds + alpha * _appliedWarp * _clock.FixedDeltaTime;

        Vec3d playerPos = VesselRenderPosition(_player, t, alpha);
        Vec3d? impactorPos = _impactor is { } impactor
            ? VesselRenderPosition(impactor, t, alpha)
            : null;
        _camera.FocusPoint = _focus switch
        {
            FocusTarget.Player => playerPos,
            FocusTarget.Impactor when impactorPos is { } p => p,
            _ => _terra.AbsolutePosition(t),
        };

        var camera = new CameraState(_camera.Position, _camera.Orientation,
            VerticalFovRadians: VerticalFovRadians, NearPlaneMeters: 0.05);
        _renderer!.BeginFrame(new FrameContext(camera, _system.Root.AbsolutePosition(t)));

        DrawBodies(_system.Root, t);

        _amplitudes.RefreshIfStale(_terra, _bodies.Generation);
        SyncCraterPatches();
        QuatD terraSpin = _terra.Rotation is { } spin ? spin.OrientationAt(t) : QuatD.Identity;
        _lodSphere!.Draw(_terra.AbsolutePosition(t), terraSpin, _camera.Position,
            _framebufferHeight / VerticalFovRadians,
            Material.LambertSurface(TintOf("Terra", DefaultBodyTint), _terra.Radius));

        if (_showContext)
            DrawContextOrbits(t);
        DrawVesselOrbit(_player, _playerOrbitLine, t, PlayerOrbitColor);
        if (_impactor is { } inbound)
            DrawVesselOrbit(inbound, _impactorOrbitLine, t, ImpactorOrbitColor);

        DrawDebris(t);
        DrawSpectacle(t);

        _renderer.Draw(_cubeMesh!, Material.Lambert(PlayerTint),
            new WorldTransform(playerPos, _player.Orientation, 2.0));
        if (impactorPos is { } impactorWorld)
            _renderer.Draw(_cubeMesh!, Material.Lambert(ImpactorTint),
                new WorldTransform(impactorWorld, QuatD.Identity, 1500.0));

        _renderer.EndFrame();

        _imgui!.BeginFrame(_lastFrameDelta);
        DrawGizmos(t, playerPos, impactorPos);
        DrawPanel(t);
        _imgui.Render();
    }

    /// <summary>
    /// Rebuilds the LOD patches under every crater that appeared (or
    /// disappeared) since the last frame — for ANY crater on Terra, not only
    /// the ones this demo cuts itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 13b Task 14 review round 1, fold-in 3. A debris particle striking the
    /// ground cuts a crater through the engine's own sink
    /// (<c>SimulationModeController</c> → <c>BodyStateController</c>) with no
    /// callback the demo can hook, so a meteor-strike crater used to change the
    /// height field and the amplitude bound while every cached patch mesh over
    /// it stayed stale. Diffing Terra's own public crater list covers both
    /// sources with one mechanism.
    /// </para>
    /// <para>
    /// A DIFF rather than a count: at
    /// <see cref="CelestialBody.MaxCratersPerBody"/> the smallest crater is
    /// evicted to make room, so a new crater can arrive with the count
    /// unchanged — and an evicted crater's relief vanishing needs a rebuild
    /// just as much as a new one's appearing. The invalidation cap is widened
    /// past the crater itself because the amplitude provider fattens a
    /// neighbourhood around it (that is its contract), and a patch whose bound
    /// grew needs a deeper skirt than its cached mesh was built with.
    /// </para>
    /// </remarks>
    private void SyncCraterPatches()
    {
        IReadOnlyList<Crater> current = _terra.Craters;
        if (_knownCraters.Count == current.Count)
        {
            bool unchanged = true;
            for (int i = 0; i < current.Count && unchanged; i++)
                unchanged = _knownCraters[i].Equals(current[i]);
            if (unchanged)
                return;
        }

        foreach (Crater crater in current)
            if (!_knownCraters.Contains(crater))
                InvalidateAround(crater);
        foreach (Crater crater in _knownCraters)
            if (!Contains(current, crater))
                InvalidateAround(crater);

        _knownCraters.Clear();
        _knownCraters.AddRange(current);

        static bool Contains(IReadOnlyList<Crater> list, in Crater crater)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].Equals(crater))
                    return true;
            return false;
        }
    }

    private void InvalidateAround(in Crater crater) =>
        _lodSphere?.InvalidatePatchesWithin(
            crater.BodyFixedDirection,
            crater.RadiusMeters / _terra.Radius + 4.0 * _amplitudes.MaxCellAngularRadius);

    private static Vec3d VesselRenderPosition(Vessel vessel, double t, double alpha) =>
        vessel.Mode == VesselMode.Physics
            ? vessel.Parent.AbsolutePosition(t) + vessel.InterpolatedPhysicsPosition(alpha)
            : vessel.AbsolutePosition(t);

    // --------------------------------------------------------------- debris

    /// <summary>
    /// Draws every debris field: rails particles as small quads, PHYSICS ones
    /// slightly larger and hotter (task brief). World→render narrowing happens
    /// ONLY in <see cref="CameraRelative.ToRenderPosition"/>, the single
    /// Invariant-2 chokepoint; <see cref="ForwardRenderer.DrawParticles"/>
    /// takes camera-relative floats and never sees a world double.
    /// </summary>
    /// <remarks>
    /// <b>The cull (task brief: "simple radial cull").</b> A rails particle's
    /// position costs a Kepler solve, so one is only evaluated for particles
    /// that could plausibly be near the camera. The test is purely radial and
    /// needs no solve: a particle never leaves the shell
    /// [periapsis, apoapsis] around its parent, so if the CAMERA's own radius
    /// from that parent is further than <c>cullRadius</c> outside that shell,
    /// no point on the orbit is within <c>cullRadius</c> of the camera. That is
    /// a necessary condition, never a sufficient one — a particle on the far
    /// side of the parent passes the filter and is drawn, correctly. PHYSICS
    /// particles are never culled: they are few (bubble + reentry) and their
    /// position is already sitting in the object.
    /// </remarks>
    private void DrawDebris(double t)
    {
        Vec3d cameraWorld = _camera.Position;
        double cullRadius = Math.Max(
            ParticleCullFloorMeters, ParticleCullZoomFactor * _camera.Distance);
        int railsCount = 0;
        int physicsCount = 0;

        foreach (DebrisField field in _bodies.DebrisFields)
        {
            Vec3d parentAbsolute = field.Parent.AbsolutePosition(t);
            double cameraRadius = (cameraWorld - parentAbsolute).Length;
            foreach (DebrisParticle particle in field.Particles)
            {
                if (particle.Mode == DebrisMode.Physics)
                {
                    Append(ref _physicsScratch, ref physicsCount, CameraRelative.ToRenderPosition(
                        parentAbsolute + particle.PhysicsPosition, cameraWorld));
                    continue;
                }

                OrbitalElements orbit = particle.Orbit;
                double shellMin = orbit.PeriapsisRadius;
                double shellMax = orbit.IsHyperbolic
                    ? double.PositiveInfinity : orbit.ApoapsisRadius;
                if (cameraRadius < shellMin - cullRadius || cameraRadius > shellMax + cullRadius)
                    continue;

                // LAZY: the Kepler solve happens here and only here, for
                // particles the radial cull admitted.
                Vec3d world = parentAbsolute + OrbitalMechanics.ToStateVectors(orbit, t).Position;
                Append(ref _railsScratch, ref railsCount,
                    CameraRelative.ToRenderPosition(world, cameraWorld));
            }
        }

        if (railsCount > 0)
            _renderer!.DrawParticles(
                new ReadOnlySpan<Vector3>(_railsScratch, 0, railsCount),
                RailsParticlePixels, RailsParticleColor);
        if (physicsCount > 0)
            _renderer!.DrawParticles(
                new ReadOnlySpan<Vector3>(_physicsScratch, 0, physicsCount),
                PhysicsParticlePixels, PhysicsParticleColor);
    }

    private static void Append(ref Vector3[] buffer, ref int count, in Vector3 value)
    {
        if (count == buffer.Length)
            Array.Resize(ref buffer, buffer.Length * 2);
        buffer[count++] = value;
    }

    /// <summary>Σm and Σ mᵢ(rᵢ × vᵢ) ACHIEVED by a spawned field, from the
    /// particles themselves — the other half of the conservation readout (the
    /// plan record supplies the planned values). Evaluated once, at the spawn
    /// tick, not per frame.</summary>
    private static (double Mass, Vec3d AngularMomentum) SumMassAndAngularMomentum(
        DebrisField field, double t)
    {
        double mass = 0.0;
        Vec3d angularMomentum = Vec3d.Zero;
        foreach (DebrisParticle particle in field.Particles)
        {
            OrbitalState state = particle.Mode == DebrisMode.Physics
                ? new OrbitalState(particle.PhysicsPosition, particle.PhysicsVelocity)
                : OrbitalMechanics.ToStateVectors(particle.Orbit, t);
            mass += particle.MassKg;
            angularMomentum += particle.MassKg * Vec3d.Cross(state.Position, state.Velocity);
        }
        return (mass, angularMomentum);
    }

    /// <summary>
    /// PHYSICS particles, split by WHY they are integrating: held by some
    /// physics vessel's collision bubble (design record §9.4) versus a forced
    /// atmosphere entry with no vessel involved (§9.6). The engine reports
    /// neither, so both are re-derived from public state.
    /// </summary>
    /// <remarks>
    /// The keep-alive test mirrors the engine's DEMOTION rule, not its
    /// promotion rule (13b Task 14 review round 1, fold-in 2): a particle
    /// promotes at <c>BubbleRadius + particle.RadiusMeters</c> but stays in
    /// PHYSICS until it is <c>DebrisDemotionHysteresis</c> = 2× that far from
    /// EVERY physics vessel (<c>SimulationModeController</c>'s own constant
    /// docs). Testing against the promotion radius alone would file a particle
    /// drifting out through the hysteresis band — still bubble-held, still
    /// integrating for the vessel's sake — under "forced entry", which is the
    /// wrong story about the wrong particle. The 2.0 here is a demo-side mirror
    /// of a private engine constant; it can only mislabel a count, never change
    /// the sim.
    /// </remarks>
    private (int Physics, int InBubble) CountPhysicsParticles(double t)
    {
        const double DemotionHysteresis = 2.0;
        int physics = 0;
        int inBubble = 0;
        foreach (DebrisField field in _bodies.DebrisFields)
            foreach (DebrisParticle particle in field.Particles)
            {
                if (particle.Mode != DebrisMode.Physics)
                    continue;
                physics++;
                double keepRadius = DemotionHysteresis
                    * (SimulationModeController.BubbleRadius + particle.RadiusMeters);
                foreach (Vessel vessel in _controller.Vessels)
                {
                    if (vessel.Mode != VesselMode.Physics
                        || !ReferenceEquals(vessel.Parent, field.Parent))
                        continue;
                    if ((vessel.PhysicsPosition - particle.PhysicsPosition).Length <= keepRadius)
                    {
                        inBubble++;
                        break;
                    }
                }
            }
        return (physics, inBubble);
    }

    // --------------------------------------------------------------- drawing

    private void DrawBodies(CelestialBody body, double t)
    {
        if (!ReferenceEquals(body, _terra))
        {
            Vector4 tint = TintOf(body.Name, body.Parent is null ? SunTint : DefaultBodyTint);
            Material material = body.Parent is null ? Material.Unlit(tint) : Material.Lambert(tint);
            _renderer!.Draw(_sphereMesh!, material,
                new WorldTransform(body.AbsolutePosition(t), QuatD.Identity, body.Radius));
        }
        foreach (CelestialBody child in body.Children)
            DrawBodies(child, t);
    }

    private Vector4 TintOf(string name, Vector4 fallback) =>
        _display.TryGetValue(name, out BodyDisplay? display) && display.Tint is { } tint
            ? new Vector4(tint, 1f)
            : fallback;

    private void DrawContextOrbits(double t)
    {
        foreach ((CelestialBody body, Vec3d[] shape) in _contextOrbits)
            DrawShape(shape, body.Parent!.AbsolutePosition(t), ContextOrbitColor, closeLoop: true);
    }

    /// <summary>Current conic elements for display: the rails orbit, or the
    /// instantaneous conic recovered from the physics state. Null when landed
    /// or the state is conic-degenerate.</summary>
    private static OrbitalElements? DisplayElements(Vessel vessel, double t)
    {
        if (vessel.Mode == VesselMode.Rails)
            return vessel.Orbit;
        if (vessel.Mode != VesselMode.Physics)
            return null;
        try
        {
            return OrbitalMechanics.FromStateVectors(
                vessel.PhysicsPosition, vessel.PhysicsVelocity,
                vessel.Parent.GravitationalParameter, t);
        }
        catch (InvalidOperationException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Vessel conic, cached and spliced exactly as
    /// Phase4App/Phase11App/Phase13aApp's vessel-orbit drawing.</summary>
    private void DrawVesselOrbit(Vessel vessel, OrbitLineCache cache, double t, Vector4 color)
    {
        if (DisplayElements(vessel, t) is not { } elements)
            return;

        cache.Refresh(vessel.Parent, elements);

        Vec3d[] shape = cache.Shape;
        double budget = 0.25 * _camera.Distance * VerticalFovRadians / Math.Max(1, _framebufferHeight);
        if (budget > 0.0 && WorstChordSagitta(cache) > budget)
        {
            double meanAnomaly = elements.MeanAnomalyAt(t);
            shape = elements.IsHyperbolic
                ? OrbitSampler.SamplePositionsWithLocalArc(elements, cache.Shape,
                    KeplerSolver.SolveHyperbolicAnomaly(meanAnomaly, elements.Eccentricity),
                    budget, cache.MaxRadius)
                : OrbitSampler.SamplePositionsWithLocalArc(elements, cache.Shape,
                    KeplerSolver.SolveEccentricAnomaly(meanAnomaly, elements.Eccentricity),
                    budget);
        }

        DrawShape(shape, vessel.Parent.AbsolutePosition(t), color, closeLoop: !elements.IsHyperbolic);
    }

    /// <summary>Worst chord sagitta of the cached line: a·dE²/8 for a loop, the
    /// outermost-|H| curvature bound for a hyperbolic strip (PRECISION.md
    /// sections 21 and 27).</summary>
    private static double WorstChordSagitta(OrbitLineCache cache)
    {
        OrbitalElements elements = cache.Elements;
        if (!elements.IsHyperbolic)
        {
            double dE = 2.0 * Math.PI / cache.Shape.Length;
            return elements.SemiMajorAxis * dE * dE / 8.0;
        }
        double coshMax = (1.0 - cache.MaxRadius / elements.SemiMajorAxis) / elements.Eccentricity;
        double hMax = Math.Acosh(Math.Max(1.0, coshMax));
        double dH = 2.0 * hMax / (cache.Shape.Length - 1);
        double e = elements.Eccentricity;
        double curvatureBound = Math.Abs(elements.SemiMajorAxis) * Math.Sqrt(
            Math.Cosh(hMax) * Math.Cosh(hMax) + (e * e - 1.0) * Math.Sinh(hMax) * Math.Sinh(hMax));
        return curvatureBound * dH * dH / 8.0;
    }

    private void DrawShape(Vec3d[] parentRelativeShape, Vec3d parentAbsolute, Vector4 color, bool closeLoop)
    {
        if (_orbitWorldScratch.Length < parentRelativeShape.Length)
            Array.Resize(ref _orbitWorldScratch, parentRelativeShape.Length);
        Span<Vec3d> points = _orbitWorldScratch.AsSpan(0, parentRelativeShape.Length);
        for (int i = 0; i < parentRelativeShape.Length; i++)
            points[i] = parentAbsolute + parentRelativeShape[i];
        _renderer!.DrawPolyline(points, color, closeLoop);
    }

    // ---------------------------------------------------------------- overlay

    private void DrawGizmos(double t, in Vec3d playerPos, in Vec3d? impactorPos)
    {
        ImDrawListPtr drawList = ImGui.GetForegroundDrawList();

        if (TryProject(playerPos, out Vector2 playerPx))
        {
            drawList.AddCircle(playerPx, 9f, PlayerMarkerColor, 0, 2f);
            drawList.AddText(new Vector2(playerPx.X + 12f, playerPx.Y - 6f), PlayerMarkerColor, "Ranger");
        }
        if (impactorPos is { } impactorWorld && TryProject(impactorWorld, out Vector2 impactorPx))
        {
            drawList.AddCircle(impactorPx, 9f, ImpactorMarkerColor, 0, 2f);
            drawList.AddText(new Vector2(impactorPx.X + 12f, impactorPx.Y - 6f), ImpactorMarkerColor, "Bolide");
        }
        if (TryProject(_terra.AbsolutePosition(t), out Vector2 terraPx))
            drawList.AddText(new Vector2(terraPx.X + 8f, terraPx.Y - 6f), 0xFFE0E0E0, "Terra");
    }

    private bool TryProject(in Vec3d worldPos, out Vector2 overlayPx)
    {
        if (_renderer!.TryProjectToScreen(worldPos, out Vector2 fbPx))
        {
            overlayPx = _imgui!.FramebufferToOverlay(fbPx);
            return true;
        }
        overlayPx = default;
        return false;
    }

    private void DrawPanel(double t)
    {
        ImGui.Begin("Phase 13b — shatter Luna, ring, debris hit, meteor shower",
            _scriptedInput ? ImGuiWindowFlags.NoInputs : ImGuiWindowFlags.None);

        ImGui.Text(_resolvedPath);
        ImGui.Text(_resolvedFromSource
            ? "(source tree — Demo.Phase11/system.json, shared live with Phase 11/13a)"
            : "(build output — no source copy found beside it)");
        ImGui.Separator();

        DrawScenarioPanel();
        DrawDisruptionSection();
        DrawDebrisSection(t);
        DrawVesselSection(t);
        DrawTimeSection(t);

        if (_simError is { } simError)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ErrorColor);
            ImGui.TextWrapped($"sim: {simError}");
            ImGui.PopStyleColor();
        }
        if (_lastRefusal is { } refusal)
        {
            ImGui.SeparatorText("Last refusal (verbatim)");
            ImGui.PushStyleColor(ImGuiCol.Text, ErrorColor);
            ImGui.TextWrapped(refusal);
            ImGui.PopStyleColor();
        }
        if (_lastOrphaning is { } orphaning)
        {
            ImGui.SeparatorText("VesselOrphaned");
            ImGui.TextWrapped(orphaning);
        }

        ImGui.SeparatorText("Status");
        ImGui.TextWrapped(_status);

        ImGui.SeparatorText("Acceptance");
        ImGui.TextWrapped(
            "13b: shatter Luna into a conserving ring, fly through it, take a debris hit, " +
            "watch the ejecta burn up. Keys: X countdown to Luna disruption (transaction: RemoveBody + " +
            "SpawnDebrisFromPlan)   B drop the Bolide impactor (its Touchdown handler commits " +
            "crater + ejecta and removes it)   H aim Ranger at a debris particle   , . / warp   " +
            "T focus (Terra/Ranger/Bolide)   C context orbits   V reset view   A auto mode " +
            "switching   F5 save   F9 load   Esc quit.");
        ImGui.End();
    }

    private void DrawDisruptionSection()
    {
        ImGui.SeparatorText("Disruption (X) — conservation");
        ImGui.Text($"Generation = {_bodies.Generation}   " +
                   $"seed = 0x{RingSeed:X}   N = {RingParticleCount}   " +
                   $"band = ±{RingBandHalfWidthFraction:0.##}");
        if (_ringFieldId < 0)
        {
            ImGui.Text(LunaExists()
                ? "Luna is intact — press X to plan and commit the ring."
                : "Luna is gone, but this session did not plan the ring (loaded from a save): " +
                  "planned Sm/L live in the DisruptionPlan record, which the save does not carry.");
            return;
        }
        ImGui.Text($"ring field {_ringFieldId}: {_ringSpawnedCount:N0} particles spawned " +
                   $"at t = {_ringEpochSeconds.ToString("R", CultureInfo.InvariantCulture)} s");
        ImGui.Text($"Sm  planned = {_plannedMass:0.############e0} kg");
        ImGui.Text($"Sm achieved = {_achievedMass:0.############e0} kg   " +
                   $"(rel {RelativeError(_achievedMass, _plannedMass):0.###e0})");
        ImGui.Text($"|L|  planned = {_plannedAngularMomentum.Length:0.############e0} kg m^2/s");
        ImGui.Text($"|L| achieved = {_achievedAngularMomentum.Length:0.############e0} kg m^2/s   " +
                   $"(rel {RelativeError(_achievedAngularMomentum.Length, _plannedAngularMomentum.Length):0.###e0})");
        ImGui.PushStyleColor(ImGuiCol.Text, GoodColor);
        ImGui.TextWrapped("planned = DisruptionPlan record; achieved = summed from the spawned " +
                          "field's own particles at the spawn tick.");
        ImGui.PopStyleColor();
    }

    private static double RelativeError(double actual, double expected) =>
        expected == 0.0 ? Math.Abs(actual) : Math.Abs(actual - expected) / Math.Abs(expected);

    private void DrawDebrisSection(double t)
    {
        ImGui.SeparatorText("Debris");
        (int physics, int inBubble) = CountPhysicsParticles(t);
        ImGui.Text($"fields = {_bodies.DebrisFields.Count}   particles = {TotalParticles():N0} " +
                   $"/ {BodyStateController.MaxDebrisParticles:N0} cap");
        foreach (DebrisField field in _bodies.DebrisFields)
            ImGui.Text($"  field {field.Id} @ {field.Parent.Name}: {field.Particles.Count:N0} " +
                       $"particles, r = [{field.MinRadius:0.###e0}, {field.MaxRadius:0.###e0}] m, " +
                       $"i <= {field.MaxInclination:0.###} rad");
        ImGui.Text($"PHYSICS particles = {physics}  (in a vessel bubble: {inBubble}, " +
                   $"forced entry / reentry: {physics - inBubble})");
        ImGui.Text($"meteor shower: {_meteorCount:N0} particle(s) burned up or struck the surface");

        if (_lastHit is { } hit)
        {
            ImGui.SeparatorText($"DebrisImpact — {_hitCount} hit(s)");
            ImGui.TextWrapped(
                $"vessel = {hit.Vessel.Name}   field {hit.FieldId} particle {hit.ParticleId}\n" +
                $"impact speed = {hit.ImpactSpeed:N1} m/s   particle mass = {hit.ParticleMassKg:0.###e0} kg\n" +
                $"relative velocity = {hit.RelativeVelocity}\n" +
                $"impact point (body frame) = {hit.ImpactPointBody}");
        }
        else
        {
            ImGui.Text("no debris hit yet — press H to set one up");
        }
    }

    private void DrawVesselSection(double t)
    {
        ImGui.SeparatorText("Ranger (player)");
        ImGui.Text($"mode = {_player.Mode}   parent = {_player.Parent.Name}   " +
                   $"focus = {_focus} (T)   collision radius = {_player.CollisionRadius:N2} m");
        if (_player.Mode == VesselMode.Landed)
        {
            ImGui.Text($"LANDED — touchdown {_player.TouchdownSpeed:N1} m/s");
        }
        else
        {
            OrbitalState state = _player.ParentRelativeState(t);
            ImGui.Text($"altitude = {(state.Position.Length - _player.Parent.Radius) / 1000.0:N1} km   " +
                       $"speed = {state.Velocity.Length:N0} m/s   " +
                       $"spin = {_player.AngularVelocityBody.Length:0.###} rad/s");
        }

        ImGui.SeparatorText($"Bolide (impactor, {ImpactorMassKg:0.###e0} kg, no thrusters)");
        if (_impactor is { } impactor)
        {
            OrbitalState state = impactor.ParentRelativeState(t);
            ImGui.Text($"mode = {impactor.Mode}   " +
                       $"altitude = {(state.Position.Length - _terra.Radius) / 1000.0:N1} km   " +
                       $"speed = {state.Velocity.Length:N0} m/s");
        }
        else if (_impactRecorded && _impactSpeed > 0.0)
        {
            ImGui.Text($"IMPACT — speed {_impactSpeed:N0} m/s, energy {_impactEnergyJoules:0.###e0} J " +
                       $"(~{_impactEnergyJoules / 4.184e15:N2} Mt TNT)");
        }
        else if (_impactRecorded)
        {
            // Loaded world: Terra already carries craters, but the speed and
            // energy of whatever cut them are this demo's bookkeeping and are
            // not in the save.
            ImGui.Text("already impacted (loaded world — impact speed/energy are not saved). " +
                       "Press B for another.");
        }
        else
        {
            ImGui.Text("not launched — press B");
        }

        bool anyCraters = false;
        foreach (CelestialBody body in _system.Bodies)
        {
            if (body.Craters.Count == 0) continue;
            anyCraters = true;
            Crater newest = body.Craters[^1];
            ImGui.Text($"{body.Name}: {body.Craters.Count} crater(s) — newest R={newest.RadiusMeters:N0} m, " +
                       $"depth={newest.DepthMeters:N0} m, rim={newest.RimHeightMeters:N0} m");
        }
        if (!anyCraters)
            ImGui.Text("no craters yet");
    }

    private void DrawTimeSection(double t)
    {
        ImGui.SeparatorText("Time / warp clamp");
        long requested = _warp.Factor;
        long clamped = _controller.ClampWarp(requested);
        ImGui.Text($"warp = {requested:N0}x requested, {clamped:N0}x clamped, {_appliedWarp:N0}x applied");
        if (clamped >= requested)
        {
            ImGui.Text("no clamp active");
        }
        else
        {
            if (_controller.AnyPhysicsVessel)
                ImGui.Text($"  physics rule: a vessel is integrating -> " +
                           $"MaxPhysicsWarpFactor = {SimulationModeController.MaxPhysicsWarpFactor}x");
            if (ActiveDebrisBandClamp(t) is var (field, vessel))
                ImGui.Text($"  debris-band rule: {vessel.Name}'s rails orbit overlaps field " +
                           $"{field.Id}'s band [{field.MinRadius:0.###e0}, {field.MaxRadius:0.###e0}] m " +
                           $"-> MaxDebrisWarpFactor = {SimulationModeController.MaxDebrisWarpFactor}x");
        }
        ImGui.Text($"t = {t.ToString("R", CultureInfo.InvariantCulture)} s   " +
                   $"tick = {_clock.TickCount:N0}   " +
                   $"AutoModeSwitching = {_controller.AutoModeSwitching} (A)");
    }

    /// <summary>
    /// Which (vessel, field) pair is currently triggering the debris-band warp
    /// rule, for the readout above. The engine's own predicate
    /// (<c>AnyRailsVesselInDebrisBand</c>) is private and returns only a bool,
    /// so this MIRRORS it against public state — same rule, same order:
    /// registered vessels outer, fields inner, rails only, same parent,
    /// non-empty field, radial-interval overlap ([periapsis, apoapsis] for an
    /// ellipse, the current radius for a hyperbola). The authoritative number
    /// on the panel is still <see cref="SimulationModeController.ClampWarp"/>'s
    /// return value; this only NAMES the band and the rule.
    /// </summary>
    private (DebrisField Field, Vessel Vessel)? ActiveDebrisBandClamp(double t)
    {
        foreach (Vessel vessel in _controller.Vessels)
        {
            if (vessel.Mode != VesselMode.Rails)
                continue;
            foreach (DebrisField field in _bodies.DebrisFields)
            {
                if (field.Particles.Count == 0 || !ReferenceEquals(field.Parent, vessel.Parent))
                    continue;
                OrbitalElements orbit = vessel.Orbit;
                double rMin, rMax;
                if (orbit.IsHyperbolic)
                {
                    rMin = rMax = vessel.ParentRelativeState(t).Position.Length;
                }
                else
                {
                    rMin = orbit.PeriapsisRadius;
                    rMax = orbit.ApoapsisRadius;
                }
                if (rMin <= field.MaxRadius && field.MinRadius <= rMax)
                    return (field, vessel);
            }
        }
        return null;
    }

    public void Shutdown()
    {
        _lodSphere?.Dispose();
        _sphereMesh?.Dispose();
        _cubeMesh?.Dispose();
        _renderer?.Dispose();
        _imgui?.Dispose();
    }

    // ------------------------------------------- per-patch amplitude bound

    /// <summary>
    /// The per-patch amplitude provider <see cref="LodSphereGeometry"/> takes
    /// (13b B5), built to that parameter's explicit CONTRACT: the returned
    /// bound must cover |heightFunction| over the patch AND its edge-adjacent
    /// neighbourhood — roughly one patch-width past each edge — INCLUDING the
    /// body's base terrain. A provider returning 0 just outside a crater
    /// under-sizes that patch's skirt and cracks the seam against its
    /// crater-carrying neighbour.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>How the contract is met.</b> Craters are binned into a fixed
    /// cube-face grid at depth <see cref="AmplitudeGridDepth"/>. Cell <c>c</c>
    /// stores the base terrain amplitude plus the SUM of the reliefs
    /// (max(depth, rim)) of every crater whose centre lies within
    /// <c>3·ρ(c) + ρ(crater)</c> of the cell's centre direction, where
    /// <c>ρ(c)</c> is the cell's exact corner angular radius: one <c>ρ</c>
    /// covers the cell itself and two more cover a full cell-width of
    /// neighbourhood in every direction. Summing, not maxing, is what makes it
    /// a bound at all — see <see cref="Rebuild"/>'s remarks. A patch DEEPER
    /// than the grid is wholly contained in one cell and is narrower than it,
    /// so the cell's bound covers that patch plus a full patch-width
    /// neighbourhood a fortiori. A patch at or above the grid depth spans many
    /// cells, so it gets the whole body's bound (base + every relief on the
    /// body), which is trivially valid.
    /// </para>
    /// <para>
    /// <b>O(1) per call</b>, as the contract requires: an index shift and one
    /// array read, no crater scan. A changed
    /// <see cref="BodyStateController.Generation"/> checks surface inputs;
    /// only a changed surface, body identity or explicit invalidation rebuilds.
    /// Rebuilds cost cells×craters cheap dot products
    /// — with the angle test done as <c>dot ≥ cos(θ_cell + θ_crater)</c> via
    /// the angle-sum identity on precomputed sines/cosines, so no
    /// <see cref="Math.Acos"/> ever runs in the rebuild loop.
    /// </para>
    /// </remarks>
    private sealed class CraterAmplitudeGrid
    {
        private readonly int _depth;
        private readonly int _cellsPerAxis;
        private readonly Vec3d[] _cellCenters;
        private readonly double[] _cellCosNeighborhood;   // cos(3ρ), per cell
        private readonly double[] _cellSinNeighborhood;   // sin(3ρ), per cell
        private readonly bool[] _cellCoversSphere;        // 3ρ ≥ π: everything is "near"
        private readonly double[] _cellAmplitude;

        private double _globalAmplitude;
        private long _generation = -1;
        private bool _stale = true;
        private CelestialBody? _body;
        private readonly List<Crater> _surfaceCraters = [];
        internal int RebuildCount { get; private set; }

        /// <summary>Largest cell corner angular radius, radians — the scale a
        /// caller must widen a crater-invalidation cap by to cover every cell
        /// whose bound a new crater could have raised (see
        /// <see cref="OnTouchdown"/>).</summary>
        public double MaxCellAngularRadius { get; private set; }

        public CraterAmplitudeGrid(int depth)
        {
            _depth = depth;
            _cellsPerAxis = 1 << depth;
            int cells = 6 * _cellsPerAxis * _cellsPerAxis;
            _cellCenters = new Vec3d[cells];
            _cellCosNeighborhood = new double[cells];
            _cellSinNeighborhood = new double[cells];
            _cellCoversSphere = new bool[cells];
            _cellAmplitude = new double[cells];

            for (int face = 0; face < 6; face++)
                for (int y = 0; y < _cellsPerAxis; y++)
                    for (int x = 0; x < _cellsPerAxis; x++)
                    {
                        var id = new LodPatchId(face, _depth, x, y);
                        int index = Index(face, x, y);
                        _cellCenters[index] = LodSphereGeometry.PatchCenterDirection(id);
                        // Three cell radii: the cell itself plus one full
                        // cell-width of neighbourhood on every side.
                        double cellRadius = CornerAngularRadius(id);
                        if (cellRadius > MaxCellAngularRadius)
                            MaxCellAngularRadius = cellRadius;
                        double neighborhood = 3.0 * cellRadius;
                        _cellCoversSphere[index] = neighborhood >= Math.PI;
                        _cellCosNeighborhood[index] = Math.Cos(neighborhood);
                        _cellSinNeighborhood[index] = Math.Sin(neighborhood);
                    }
        }

        /// <summary>Forces a rebuild at the next
        /// <see cref="RefreshIfStale"/> — used when the body object itself
        /// changes (a load) rather than only its generation.</summary>
        public void Invalidate() => _stale = true;

        public void RefreshIfStale(CelestialBody body, long generation)
        {
            if (!_stale && ReferenceEquals(body, _body) && generation == _generation)
                return;
            // Radius and terrain are immutable for a given body instance.
            // Compare ordered crater values, including same-count eviction
            // at the cap; unrelated orbit/atmosphere/debris edits need no work.
            bool unchanged = !_stale && ReferenceEquals(body, _body)
                && _surfaceCraters.Count == body.Craters.Count;
            for (int i = 0; unchanged && i < _surfaceCraters.Count; i++)
                unchanged = _surfaceCraters[i] == body.Craters[i];
            if (!unchanged)
            {
                Rebuild(body);
                _body = body;
                _surfaceCraters.Clear();
                foreach (Crater crater in body.Craters) _surfaceCraters.Add(crater);
            }
            _generation = generation;
            _stale = false;
        }

        /// <summary>The provider itself — O(1), pure, deterministic.</summary>
        public double Amplitude(LodPatchId id)
        {
            if (id.Depth <= _depth)
                return _globalAmplitude;
            int shift = id.Depth - _depth;
            return _cellAmplitude[Index(id.Face, id.X >> shift, id.Y >> shift)];
        }

        private int Index(int face, int x, int y) =>
            (face * _cellsPerAxis + y) * _cellsPerAxis + x;

        /// <remarks>
        /// <b>Craters ACCUMULATE, they do not compete</b> (13b Task 14 review
        /// round 1, finding 1). <see cref="CelestialBody.SurfaceRadiusAt"/>
        /// composes craters by SUMMING every profile at the point, so where two
        /// overlap the true |height| reaches
        /// <c>base + relief₁ + relief₂</c> — a per-cell <c>Math.Max</c> over the
        /// near craters would return <c>base + max(relief₁, relief₂)</c> and
        /// under-bound exactly the case the provider contract names as its
        /// uncatchable failure. Reachable here: debris surface strikes add
        /// engine-side craters up to <see cref="CelestialBody.MaxCratersPerBody"/>,
        /// and nothing keeps them apart. So each cell is seeded with the base
        /// terrain amplitude once and every near crater's relief is ADDED —
        /// the same conservative "sum the rims" stance
        /// <c>SimulationModeController.MaxSurfaceRadius</c> takes. Per crater
        /// the contribution is bounded by <c>max(depth, rim)</c> (the profile
        /// ranges over [−depth, +rim]), and |Σ contributions| ≤ Σ bounds, so
        /// the result is a sound upper bound whether the craters overlap or
        /// not.
        /// </remarks>
        private void Rebuild(CelestialBody body)
        {
            RebuildCount++;
            double baseAmplitude = body.Terrain?.AmplitudeMeters ?? 0.0;
            _globalAmplitude = baseAmplitude;
            for (int i = 0; i < _cellAmplitude.Length; i++)
                _cellAmplitude[i] = baseAmplitude;

            IReadOnlyList<Crater> craters = body.Craters;
            for (int c = 0; c < craters.Count; c++)
            {
                Crater crater = craters[c];
                // RadiusMeters is an ARC length along the surface, so its
                // angular extent is radius/R; relief peaks at the rim on the
                // way out and at the floor at the centre.
                double craterAngle = crater.RadiusMeters / body.Radius;
                double cosCrater = Math.Cos(craterAngle);
                double sinCrater = Math.Sin(craterAngle);
                double relief = Math.Max(crater.DepthMeters, crater.RimHeightMeters);
                // The global bound sums EVERY crater: a coarse patch can span
                // all of them at once.
                _globalAmplitude += relief;

                for (int i = 0; i < _cellAmplitude.Length; i++)
                {
                    if (!_cellCoversSphere[i])
                    {
                        // cos(θ_cell + θ_crater) via the angle-sum identity —
                        // no Acos in the hot loop.
                        double cosSum = _cellCosNeighborhood[i] * cosCrater
                                      - _cellSinNeighborhood[i] * sinCrater;
                        if (Vec3d.Dot(_cellCenters[i], crater.BodyFixedDirection) < cosSum)
                            continue;
                    }
                    _cellAmplitude[i] += relief;
                }
            }
        }

        /// <summary>Exact largest angle from a patch's centre direction to any
        /// of its four cube-face corners — the same quantity
        /// <c>LodSphereGeometry.PatchCornerAngularRadius</c> computes for its
        /// own cap test, recomputed here because that helper is private.
        /// Corners are the extremal points of a gnomonic projection of an
        /// axis-aligned face rectangle, so this bounds every point in the
        /// patch.</summary>
        private static double CornerAngularRadius(in LodPatchId id)
        {
            double cells = Math.Pow(2.0, id.Depth);
            double u0 = -1.0 + id.X * 2.0 / cells;
            double v0 = -1.0 + id.Y * 2.0 / cells;
            double u1 = u0 + 2.0 / cells;
            double v1 = v0 + 2.0 / cells;
            Vec3d center = LodSphereGeometry.PatchCenterDirection(id);

            double maxAngle = 0.0;
            Span<(double U, double V)> corners = [(u0, v0), (u0, v1), (u1, v0), (u1, v1)];
            foreach ((double u, double v) in corners)
            {
                double angle = Math.Acos(Math.Clamp(
                    Vec3d.Dot(center, LodSphereGeometry.FaceDirection(id.Face, u, v)), -1.0, 1.0));
                if (angle > maxAngle)
                    maxAngle = angle;
            }
            return maxAngle;
        }
    }
}
