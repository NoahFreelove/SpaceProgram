using System;

namespace Engine.Sim;

internal sealed partial class AdaptiveNBodySolver
{
    private Contact? FindContact()
    {
        Contact? earliest = null;
        double earliestFraction = 2;
        Span<double> relative = stackalloc double[15];
        Span<double> squared = stackalloc double[9];
        Span<double> derivative = stackalloc double[8];
        Span<double> critical = stackalloc double[7];
        double h = _span * (_dt / UnitsPerTick);
        for (int a = 0; a < _mu.Length; a++)
            for (int b = a + 1; b < _mu.Length; b++)
            {
                double radius = _radii[a] + _radii[b];
                // A position error envelope prevents missing a tangent that
                // lies within the solver's own absolute spatial resolution.
                double contactRadius = radius + 2 * _options.AbsolutePositionToleranceMeters;
                bool separated = false;
                for (int axis = 0; axis < 3; axis++)
                {
                    int offset = axis * 5;
                    relative[offset] = _previous[a * 6 + axis] - _previous[b * 6 + axis];
                    double reach = 0;
                    for (int power = 0; power < 4; power++)
                    {
                        double coefficient = h * (_dense[(a * 6 + axis) * 4 + power] - _dense[(b * 6 + axis) * 4 + power]);
                        relative[offset + power + 1] = coefficient;
                        reach += Math.Abs(coefficient);
                    }
                    if (Math.Abs(relative[offset]) - reach > contactRadius) separated = true;
                }
                if (separated) continue;
                squared.Clear();
                for (int axis = 0; axis < 3; axis++)
                    for (int i = 0; i < 5; i++)
                        for (int j = 0; j < 5; j++)
                            squared[i + j] += relative[axis * 5 + i] * relative[axis * 5 + j];
                for (int i = 1; i < 9; i++) derivative[i - 1] = i * squared[i];
                int count = PolynomialRoots(derivative, critical);
                double left = 0;
                double fraction = 2;
                double radiusSquared = contactRadius * contactRadius;
                if (SeparationSquared(relative, 0) <= radiusSquared) fraction = 0;
                for (int i = 0; fraction > 1 && i <= count; i++)
                {
                    double right = i == count ? 1 : critical[i];
                    if (SeparationSquared(relative, right) <= radiusSquared)
                    {
                        for (int iteration = 0; iteration < 64; iteration++)
                        {
                            double mid = (left + right) * .5;
                            if (SeparationSquared(relative, mid) <= radiusSquared) right = mid;
                            else left = mid;
                        }
                        fraction = right;
                    }
                    left = right;
                }
                if (fraction < earliestFraction && fraction <= 1)
                {
                    earliestFraction = fraction;
                    earliest = new Contact(a, b, _begin + _span * fraction);
                }
            }
        return earliest;
    }

    private static double SeparationSquared(ReadOnlySpan<double> relative, double x)
    {
        double sum = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            int i = axis * 5;
            double value = relative[i] + x * (relative[i + 1] + x * (relative[i + 2] + x * (relative[i + 3] + x * relative[i + 4])));
            sum += value * value;
        }
        return sum;
    }

    // Isolate roots on [0,1] using the recursively isolated derivative
    // roots. Between consecutive extrema a polynomial is monotonic, so a
    // fixed bisection cannot tunnel past a root. Degree is bounded at seven.
    private static int PolynomialRoots(ReadOnlySpan<double> coefficients, Span<double> roots)
    {
        int degree = coefficients.Length - 1;
        while (degree > 0 && coefficients[degree] == 0) degree--;
        if (degree == 0) return 0;
        if (degree == 1)
        {
            double root = -coefficients[0] / coefficients[1];
            if (root > 0 && root < 1) { roots[0] = root; return 1; }
            return 0;
        }
        Span<double> normalized = stackalloc double[8];
        double scale = 0;
        for (int i = 0; i <= degree; i++) scale = Math.Max(scale, Math.Abs(coefficients[i]));
        for (int i = 0; i <= degree; i++) normalized[i] = coefficients[i] / scale;
        Span<double> derivative = stackalloc double[7];
        for (int i = 1; i <= degree; i++) derivative[i - 1] = normalized[i] * i;
        Span<double> critical = stackalloc double[6];
        int criticalCount = PolynomialRoots(derivative[..degree], critical);
        int count = 0;
        double left = 0, leftValue = Evaluate(normalized[..(degree + 1)], 0);
        for (int i = 0; i <= criticalCount; i++)
        {
            double right = i == criticalCount ? 1 : critical[i];
            double rightValue = Evaluate(normalized[..(degree + 1)], right);
            if (leftValue != 0 && rightValue != 0 && Math.Sign(leftValue) != Math.Sign(rightValue))
            {
                double low = left, high = right, lowValue = leftValue;
                for (int iteration = 0; iteration < 64; iteration++)
                {
                    double mid = (low + high) * .5;
                    double value = Evaluate(normalized[..(degree + 1)], mid);
                    if (value == 0) { low = high = mid; break; }
                    if (Math.Sign(value) == Math.Sign(lowValue)) { low = mid; lowValue = value; }
                    else high = mid;
                }
                roots[count++] = (low + high) * .5;
            }
            if (i < criticalCount && rightValue == 0 && count < roots.Length)
                roots[count++] = right;
            left = right; leftValue = rightValue;
        }
        return count;
    }

    private static double Evaluate(ReadOnlySpan<double> coefficients, double x)
    {
        double value = coefficients[^1];
        for (int i = coefficients.Length - 2; i >= 0; i--) value = value * x + coefficients[i];
        return value;
    }
}
