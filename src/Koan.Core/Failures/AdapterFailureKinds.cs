namespace Koan.Core.Failures;

/// <summary>What every adapter family reads from an <see cref="AdapterFailureKind"/> the same way.</summary>
public static class AdapterFailureKinds
{
    /// <summary>
    /// Whether waiting and sending again could succeed: <see cref="AdapterFailureKind.Unreachable"/>,
    /// <see cref="AdapterFailureKind.Timeout"/>, <see cref="AdapterFailureKind.RateLimited"/>,
    /// <see cref="AdapterFailureKind.Overloaded"/> and <see cref="AdapterFailureKind.Transient"/>. Whether a given call
    /// may be sent again also depends on the call (<see cref="AdapterFailureException.RetrySafe"/>).
    /// </summary>
    /// <param name="kind">The failure's kind.</param>
    public static bool IsTransient(this AdapterFailureKind kind)
        => kind is AdapterFailureKind.Unreachable or AdapterFailureKind.Timeout or AdapterFailureKind.RateLimited
            or AdapterFailureKind.Overloaded or AdapterFailureKind.Transient;

    extension(AdapterReason)
    {
        /// <summary>
        /// The reason a failed call stands for when it was made to learn whether a route can serve (a probe): a refused
        /// or forbidden credential is <see cref="AdapterReason.Unauthenticated"/>, an absent resource
        /// <see cref="AdapterReason.MissingDependency"/>, a refused request <see cref="AdapterReason.Misconfigured"/>, and
        /// everything else <see cref="AdapterReason.Unreachable"/>.
        /// </summary>
        /// <param name="kind">The failure's kind.</param>
        public static AdapterReason From(AdapterFailureKind kind) => kind switch
        {
            AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden => AdapterReason.Unauthenticated,
            AdapterFailureKind.NotFound => AdapterReason.MissingDependency,
            AdapterFailureKind.InvalidRequest => AdapterReason.Misconfigured,
            _ => AdapterReason.Unreachable
        };
    }
}
