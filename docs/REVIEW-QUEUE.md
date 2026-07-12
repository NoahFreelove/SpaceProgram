# REVIEW-QUEUE — decisions awaiting the architect

While Noah is AFK the contractor proceeds phase-by-phase without blocking on
per-phase interface approval (authorized 2026-07-11). Every decision that
would normally gate on review is logged here instead. Anything rejected gets
reworked; reported bugs become failing tests first, as always.

## Awaiting Noah

### Phase 1 — visual acceptance (code complete, tests green)
- Run `dotnet run --project demos/Demo.Phase1`. Press **O** for the
  acceptance auto-orbit (5 m circle around a cube), **1**/**2** to switch
  between the 1e8 m and 1e11 m cubes. Watch for position/depth jitter.
- Demo choice to ratify: sun radius shrunk to 5e7 m so the contract's
  (1e8, 0, 0) acceptance point sits outside the sun (real radius 6.96e8
  would swallow it). Real system data arrives via Phase 2 JSON anyway.

### Phase 2 — interfaces implemented without prior review (queued)
- Decisions will be appended here as Phase 2 lands.
