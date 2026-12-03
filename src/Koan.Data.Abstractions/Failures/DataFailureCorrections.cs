using Koan.Core.Failures;

namespace Koan.Data.Abstractions.Failures;

/// <summary>Framework-owned stable public wording; adapters cannot inject native messages or arbitrary facts.</summary>
public static class DataFailureCorrections
{
    /// <summary>What the failure means, for a caller. A Data kind's wording takes precedence over its core kind's.</summary>
    public static string Message(AdapterFailureKind kind, DataFailureKind? dataKind = null) => dataKind switch
    {
        DataFailureKind.UniqueConflict => "A value the Entity declares unique is already in use.",
        DataFailureKind.CrossScope => "The write addressed a record outside the operation's scope.",
        _ => kind switch
        {
            AdapterFailureKind.Unreachable => "The Data source is unavailable.",
            AdapterFailureKind.Timeout => "The Data operation exceeded its declared time bound.",
            AdapterFailureKind.Unauthenticated => "The provider did not authenticate the configured identity.",
            AdapterFailureKind.Forbidden => "The configured identity is not authorized for the requested effect.",
            AdapterFailureKind.RateLimited => "The provider is limiting this application's request rate.",
            AdapterFailureKind.Overloaded => "The provider is temporarily overloaded.",
            AdapterFailureKind.InvalidRequest => "The provider rejected the Data operation as invalid.",
            AdapterFailureKind.NotFound => "The declared Data target is missing.",
            AdapterFailureKind.Conflict => "The Data operation conflicted with current provider state.",
            AdapterFailureKind.Transient => "The provider aborted the Data operation without keeping any of it.",
            _ => "The Data provider returned an unclassified failure."
        }
    };

    /// <summary>What to do about the failure. A Data kind's wording takes precedence over its core kind's.</summary>
    public static string Correction(AdapterFailureKind kind, DataFailureKind? dataKind = null) => dataKind switch
    {
        DataFailureKind.UniqueConflict => "Choose another value, or reload the existing record and update it instead.",
        DataFailureKind.CrossScope => "Write the record within the scope that owns it.",
        _ => kind switch
        {
            AdapterFailureKind.Unreachable => "Restore provider reachability before retrying under the declared retry policy.",
            AdapterFailureKind.Timeout => "Correct reachability or change the explicit operation timeout deliberately.",
            AdapterFailureKind.Unauthenticated => "Correct the configured provider identity through the secret owner.",
            AdapterFailureKind.Forbidden => "Grant only the required provider permission or use an allowed operation.",
            AdapterFailureKind.RateLimited => "Retry after the provider's requested delay, or lower the request rate.",
            AdapterFailureKind.Overloaded => "Retry later under the declared retry policy.",
            AdapterFailureKind.InvalidRequest => "Correct the value or operation so the provider accepts it.",
            AdapterFailureKind.NotFound => "Provision the target outside Koan or authorize Managed lifecycle explicitly.",
            AdapterFailureKind.Conflict => "Reload current state and apply the declared conflict policy.",
            AdapterFailureKind.Transient => "Run the unit again only if it is idempotent.",
            _ => "Inspect restricted native evidence and add an exact type/code classifier before retrying."
        }
    };
}
