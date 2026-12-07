using Koan.Data.Vector.Abstractions;

namespace Koan.Data.Vector.Tools;

/// <summary>Validates embedding dimension, finiteness, and non-zero norm for cosine spaces (vector §3.4).</summary>
public static class VectorEmbeddings
{
    public static void Validate(ReadOnlySpan<float> embedding, VectorSpacePlan plan, string parameter)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (embedding.IsEmpty)
            throw new ArgumentException("Vector embedding cannot be empty.", parameter);
        if (embedding.Length != plan.Dimensions)
            throw new ArgumentException(
                $"Vector embedding has {embedding.Length} dimensions; space '{plan.Name}' requires {plan.Dimensions}.",
                parameter);

        double normSquared = 0d;
        for (var index = 0; index < embedding.Length; index++)
        {
            var component = embedding[index];
            if (!float.IsFinite(component))
                throw new ArgumentException(
                    $"Vector embedding contains a non-finite value at index {index}.",
                    parameter);
            normSquared += (double)component * component;
        }

        if (plan.Metric == VectorMetric.Cosine && normSquared <= 0d)
            throw new ArgumentException(
                "Vector embedding for Cosine space cannot be a zero vector.",
                parameter);
    }
}
