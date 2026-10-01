using System;

namespace Engine.Sim;

/// <summary>Newtonian gravity diagnostics; gameplay damage is caller-owned.</summary>
public static class GravityDiagnostics
{
    /// <summary>Radial acceleration difference across a one-metre baseline,
    /// 2*mu/r³ in m/s². Requires finite mu≥0 and finite r>0.</summary>
    public static double TidalGradient(double gravitationalParameter, double distanceMeters)
    {
        if (!double.IsFinite(gravitationalParameter) || gravitationalParameter < 0)
            throw new ArgumentOutOfRangeException(nameof(gravitationalParameter));
        if (!double.IsFinite(distanceMeters) || distanceMeters <= 0)
            throw new ArgumentOutOfRangeException(nameof(distanceMeters));
        double value = gravitationalParameter / distanceMeters / distanceMeters / distanceMeters * 2;
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(distanceMeters), "Nonfinite tidal gradient.");
        return value;
    }
}
