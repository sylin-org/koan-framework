using Koan.Core.Failures;

namespace Koan.Storage.Abstractions;

/// <summary>What storage distinguishes beyond core's failure kinds (ARCH-0151, core layer 5.8), each over the core kind
/// it refines.</summary>
public enum StorageFailureKind
{
    /// <summary>The range starts past the end of the object (over <see cref="AdapterFailureKind.InvalidRequest"/>).</summary>
    RangeNotSatisfiable
}

/// <summary>Storage's failure meanings, written once.</summary>
public static class StorageFailures
{
    /// <summary>A store with no native failure to classify.</summary>
    public static FailureMap None { get; } = new();

    /// <summary>The range starts past the end of the object.</summary>
    public static FailureMeaning RangeNotSatisfiable { get; } =
        new(AdapterFailureKind.InvalidRequest, StorageFailureKind.RangeNotSatisfiable);
}
