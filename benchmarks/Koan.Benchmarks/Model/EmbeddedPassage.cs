using Koan.Data.Core.Model;

namespace Koan.Benchmarks.Model;

/// <summary>
/// The vector k-NN subject. Its space (name, dimensions, cosine metric) is declared by the scenario's composition,
/// because a dimension count is schema an Entity cannot imply.
/// </summary>
public class EmbeddedPassage : Entity;
