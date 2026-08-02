using System.Runtime.CompilerServices;

// Engine.Sim.Tests needs access to internal members (e.g. the internal
// SystemValidationReport constructor and internal-static helpers such as
// CelestialBody.LaplaceSoiRadius) without widening the public surface.
[assembly: InternalsVisibleTo("Engine.Sim.Tests")]
