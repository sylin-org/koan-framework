namespace Koan.Jobs;

/// <summary>
/// Contributes additional <see cref="IKoanJob{TSelf}"/> work-item CLR types (such as closed generic
/// framework work types) into <see cref="JobTypeRegistry"/> alongside discovered <see cref="IKoanJob"/>
/// implementors.
/// </summary>
public interface IJobTypeContributor
{
    /// <summary>Returns work-item CLR types contributed by this module or component.</summary>
    IEnumerable<Type> GetWorkTypes(IServiceProvider services);
}
