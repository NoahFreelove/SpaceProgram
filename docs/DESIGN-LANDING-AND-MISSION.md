# Landing, propulsion and first mission

Implementation decisions delegated by Noah on 2026-10-04.

Engine addition: `SimulationModeController.SetGroundContactPoints(Vessel, IReadOnlyList<Vec3d>)`
accepts at most 1024 finite local-meter samples, defensively copied. Empty means
the previous point contact. Vessel exposes the read-only samples. Positions are
relative to the assembly origin, with the current COM subtracted during contact.
All mode changes still use the controller. Under automatic mode switching the footprint envelope extends physics entry/exit when needed, including on tiny airless bodies. Contact samples test the analytic
surface each physics substep near ground; landed seating uses the same samples.
This is a bounded footprint approximation, not a mesh collider, suspension solver
or part-to-part collision system. Engine save v11 reads v10 as empty footprints.

Gear is a four-foot inline support ring above an engine; deployment is game-owned.
Hull samples remain active with gear extended. Damage is game-owned, persisted
and disables a wreck's engines. No per-part rigid bodies or debris are created.

PartDefinition gains optional sea-level thrust and exhaust multipliers (default 1
for old definitions). PlanBurn accepts optional ambient pressure in atmospheres.
Interpolation is clamped between vacuum and 1 atm; the same effective thrust and
exhaust are used for force and fuel debit. The sandbox uses its existing isothermal
atmosphere density divided by Terra sea-level density as the pressure proxy.

Mission state belongs to the sandbox save, not Engine.Sim. The first mission
requires a surface launch, target orbit, a timed coast and event observation, then
a safe return. Objective transitions and debrief survive reload. Career economy,
unbounded part catalogs, RCS resource systems and electric propulsion are deferred
until a mission needs those module contracts.
