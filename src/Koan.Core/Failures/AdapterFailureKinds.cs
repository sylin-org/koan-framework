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
}
