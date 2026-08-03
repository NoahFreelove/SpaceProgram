using System;
using System.Linq;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Invariant 7's SECOND chokepoint (design record
/// docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md §0.2/§5, addendum §3.3): the
/// ONLY public mutator of celestial-body state, mirroring
/// <see cref="SimulationModeController"/>'s role for vessels. Every
/// <see cref="CelestialBody"/> mutator (<see cref="CelestialBody.AddCraterInternal"/>,
/// <see cref="CelestialBody.SetAtmosphereInternal"/>, and the rest of the
/// "chokepoint-only mutators" group) is <c>internal</c> precisely so this
/// class is the only path in from outside <c>Engine.Sim</c>.
/// </summary>
/// <remarks>
/// Call direction is ONE-WAY and enforced by convention, not the compiler:
/// this class may call into <see cref="SimulationModeController"/> (a body
/// event can reparent or re-predict a vessel — wired starting Task 6's
/// SetMass μ cascade); the reverse is FORBIDDEN.
/// <see cref="SimulationModeController"/> must never reference this type —
/// no cycles between the two chokepoints (Invariant 7, extended).
/// </remarks>
public sealed class BodyStateController
{
    private readonly StarSystem _system;
    private readonly SimClock _clock;
    // Unused by the Task 5 subset (AddCrater/SetAtmosphere touch no
    // vessels); stored now because the ctor's public shape is fixed by the
    // design record and Task 6's SetMass μ cascade re-predicts vessel
    // transitions through this exact reference (BSC → SMC, the one
    // permitted call direction).
    private readonly SimulationModeController _vessels;

    /// <summary>
    /// Creates the chokepoint over an existing system.
    /// </summary>
    /// <param name="system">The system whose bodies this controller alone
    /// may mutate. Membership is checked by reference on every call — a
    /// body from a different <see cref="StarSystem"/> instance is refused.</param>
    /// <param name="clock">The shared sim clock (Task 6+: mutation ticks).</param>
    /// <param name="vessels">The vessel chokepoint this one may call into
    /// (one-way; see remarks on the type).</param>
    /// <param name="masterSeed">Stored and saved (Task 8) for Phase 13b's
    /// per-event deterministic substreams (design record §0.4). Not drawn
    /// from anywhere in 13a — no randomness is introduced by this task.</param>
    /// <exception cref="ArgumentNullException"><paramref name="system"/>,
    /// <paramref name="clock"/>, or <paramref name="vessels"/> is null.</exception>
    public BodyStateController(
        StarSystem system, SimClock clock, SimulationModeController vessels, ulong masterSeed)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(vessels);
        _system = system;
        _clock = clock;
        _vessels = vessels;
        MasterSeed = masterSeed;
    }

    /// <summary>Monotonic; bumped by every successful mutation (starts at
    /// 0). Derived caches (orbit-line and LOD-patch caches, demo display
    /// data) key on this to know "did anything change" without diffing
    /// full body state (design record §13). Saved and restored across
    /// save/load (Task 8) — see <see cref="RestoreGenerationInternal"/>.</summary>
    public long Generation { get; private set; }

    /// <summary>The save's single seeded randomness source (design record
    /// §0.4): every event's substream derives as
    /// <c>SplitMix64(masterSeed ^ eventId ^ tick)</c>, never from
    /// <see cref="System.Random"/> or any other unseeded source. Stored and
    /// exposed from 13a; nothing in 13a draws from it yet — the first
    /// substream consumer arrives in 13b.</summary>
    public ulong MasterSeed { get; }

    /// <summary>
    /// Validates, then appends one crater to <paramref name="body"/> (Tier
    /// 1, design record §6) — bumps <see cref="Generation"/> on success
    /// only. Refused atomically: every check below runs BEFORE
    /// <see cref="CelestialBody.AddCraterInternal"/> is ever called, so a
    /// throw leaves <paramref name="body"/> and <see cref="Generation"/>
    /// completely unchanged. <see cref="CelestialBody.MaxCratersPerBody"/>
    /// eviction (if the body is already at the cap) is
    /// <see cref="CelestialBody.AddCraterInternal"/>'s own structural rule,
    /// not a validation failure — nothing here refuses for being "full".
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> belongs
    /// to a different <see cref="StarSystem"/> than the one this controller
    /// was built over; <paramref name="crater"/>'s
    /// <see cref="Crater.BodyFixedDirection"/> is not unit length (band
    /// |‖d‖²−1| ≤ 1e-12, the same spirit as the Phase 12 species-sum band,
    /// PRECISION §43); its <see cref="Crater.RadiusMeters"/> is non-finite,
    /// non-positive, or reaches/exceeds the body's hemisphere arc
    /// (π·radius — no direction on the body could stay outside a crater
    /// that large); or its <see cref="Crater.DepthMeters"/> /
    /// <see cref="Crater.RimHeightMeters"/> is non-finite or negative.</exception>
    public void AddCrater(CelestialBody body, in Crater crater)
    {
        RequireMember(body);

        double directionLengthSquared = crater.BodyFixedDirection.LengthSquared;
        // !IsFinite must lead: Math.Abs(NaN - 1.0) is NaN, and NaN > 1e-12 is
        // false, so a bare band check fails OPEN on a NaN component (task
        // review finding 1) — matching the sibling radius/depth/rim checks'
        // "!IsFinite || ..." shape closes that hole. Infinity does not need
        // this (Math.Abs(Infinity - 1.0) > 1e-12 is true), but is folded into
        // the same guard for one consistent message.
        if (!double.IsFinite(directionLengthSquared) || Math.Abs(directionLengthSquared - 1.0) > 1e-12)
            throw new ArgumentException(
                $"Crater direction on '{body.Name}' has ‖d‖² = {directionLengthSquared:R}, " +
                "not unit length (band |‖d‖²−1| ≤ 1e-12) — normalize the direction before " +
                "calling AddCrater.", nameof(crater));
        if (!double.IsFinite(crater.RadiusMeters) || crater.RadiusMeters <= 0.0)
            throw new ArgumentException(
                $"Crater radius {crater.RadiusMeters} m on '{body.Name}' must be finite and > 0.",
                nameof(crater));
        double maxRadius = Math.PI * body.Radius;
        if (crater.RadiusMeters >= maxRadius)
            throw new ArgumentException(
                $"Crater radius {crater.RadiusMeters} m on '{body.Name}' reaches or exceeds " +
                $"the body's hemisphere arc (π·radius = {maxRadius:R} m) — no direction on " +
                "the body could stay outside it.", nameof(crater));
        if (!double.IsFinite(crater.DepthMeters) || crater.DepthMeters < 0.0)
            throw new ArgumentException(
                $"Crater depth {crater.DepthMeters} m on '{body.Name}' must be finite and >= 0.",
                nameof(crater));
        if (!double.IsFinite(crater.RimHeightMeters) || crater.RimHeightMeters < 0.0)
            throw new ArgumentException(
                $"Crater rim height {crater.RimHeightMeters} m on '{body.Name}' must be " +
                "finite and >= 0.", nameof(crater));

        body.AddCraterInternal(crater);
        Generation++;
    }

    /// <summary>
    /// Validates, then replaces <paramref name="body"/>'s atmosphere (Tier
    /// 1, design record §6). Validation is the constructor's, twice over:
    /// first <see cref="AtmosphereModel.Validate"/> (the model's own shape —
    /// finite, positive density/scale-height/top, exactly what the
    /// constructor runs before ever looking at the body it is attached to),
    /// then the SAME body-shape checks the constructor enforces at build
    /// time — terrain amplitude, sea level, and this body's frozen physics
    /// altitude must all stay below the candidate's top altitude — via
    /// <see cref="CelestialBody.ValidateAtmosphereCandidateInternal"/>: a
    /// body that could never have been constructed with this atmosphere
    /// can never be mutated into that shape either (design record addendum
    /// A8). Refused atomically: both validation passes run BEFORE
    /// <see cref="CelestialBody.SetAtmosphereInternal"/>, so a throw leaves
    /// <paramref name="body"/> (both <see cref="CelestialBody.Atmosphere"/>
    /// and <see cref="CelestialBody.AtmosphereSpecies"/>) and
    /// <see cref="Generation"/> completely unchanged. On success,
    /// <see cref="CelestialBody.AtmosphereSpecies"/> is cleared to null —
    /// the authored species list describes the atmosphere it was derived
    /// from, and once replaced it no longer describes anything real.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="body"/> belongs
    /// to a different <see cref="StarSystem"/>; <paramref name="atmosphere"/>
    /// fails its own <see cref="AtmosphereModel.Validate"/> (non-finite or
    /// non-positive density/scale-height/top); or, with the same message the
    /// constructor would have thrown, its top altitude does not stay above
    /// the body's terrain amplitude or sea level.</exception>
    /// <exception cref="ArgumentOutOfRangeException">With the same message
    /// the constructor would have thrown, <paramref name="atmosphere"/>'s
    /// top altitude sits above the body's frozen physics altitude — the
    /// body already forces PHYSICS closer in than the proposed atmosphere
    /// top, so a lower physics altitude could never take effect.</exception>
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere)
    {
        RequireMember(body);
        atmosphere?.Validate();
        body.ValidateAtmosphereCandidateInternal(atmosphere);
        body.SetAtmosphereInternal(atmosphere);
        Generation++;
    }

    /// <summary>Restores <see cref="Generation"/> to a saved value (Save
    /// v7, Task 8): the counter is persisted, not recomputed, since it
    /// exists precisely so derived caches can detect "did anything change"
    /// across a load. Internal — the only legitimate caller is the
    /// save/load path, reached from within this assembly (no
    /// InternalsVisibleTo; house style).</summary>
    internal void RestoreGenerationInternal(long generation) => Generation = generation;

    /// <summary>Refuses a null body, or one that is not a member of the
    /// <see cref="StarSystem"/> this controller was built over — the
    /// "foreign body" guard every mutator runs first, so a caller can never
    /// mutate a body belonging to a different loaded system through this
    /// instance.</summary>
    private void RequireMember(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!_system.Bodies.Contains(body))
            throw new ArgumentException(
                $"'{body.Name}' does not belong to the StarSystem this controller was built over.",
                nameof(body));
    }
}
