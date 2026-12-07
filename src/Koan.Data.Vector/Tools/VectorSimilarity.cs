using Koan.Data.Vector.Abstractions;

namespace Koan.Data.Vector.Tools;

/// <summary>Canonical-score to bounded [0, 1] similarity conversion per metric (vector §3.2).</summary>
public static class VectorSimilarity
{
    public static double FromCanonical(VectorMetric metric, double canonical) => metric switch
    {
        VectorMetric.Cosine => double.IsNaN(canonical)
            ? 0.5d
            : double.IsPositiveInfinity(canonical)
                ? 1d
                : double.IsNegativeInfinity(canonical)
                    ? 0d
                    : Math.Clamp((canonical + 1d) / 2d, 0d, 1d),
        VectorMetric.Euclidean => double.IsNaN(canonical)
            ? 0d
            : double.IsPositiveInfinity(canonical)
                ? 0d
                : double.IsNegativeInfinity(canonical)
                    ? 1d
                    : Math.Clamp(1d / (1d + Math.Max(0d, canonical)), 0d, 1d),
        VectorMetric.DotProduct => Sigmoid(canonical),
        _ => throw new InvalidOperationException($"Unsupported Vector metric '{metric}'.")
    };

    private static double Sigmoid(double value)
    {
        if (double.IsNaN(value)) return 0.5d;
        if (double.IsPositiveInfinity(value)) return 1d;
        if (double.IsNegativeInfinity(value)) return 0d;
        if (value >= 0d)
        {
            var exp = Math.Exp(-value);
            return Math.Clamp(1d / (1d + exp), 0d, 1d);
        }

        var negativeExp = Math.Exp(value);
        return Math.Clamp(negativeExp / (1d + negativeExp), 0d, 1d);
    }
}
