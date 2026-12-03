namespace Koan.Core.Failures;

/// <summary>
/// What a store or provider failure means, in the words every adapter family uses the same way (ARCH-0151, core
/// layer 5.8). An adapter's <see cref="FailureMap"/> turns its native codes into these; a family adds its own kinds
/// over them through <see cref="FailureMeaning.FamilyKind"/>, never by adding values here.
/// </summary>
/// <remarks>
/// A kind says what happened, not what to do about it. Whether a call may be repeated depends on the call as well
/// (a timed-out read can be, a timed-out write may have landed), so that answer travels separately, as
/// <see cref="AdapterFailureException.RetrySafe"/>.
/// </remarks>
public enum AdapterFailureKind
{
    /// <summary>The native code is one the adapter's map does not know. Nothing may be inferred from it.</summary>
    Unknown,

    /// <summary>The store or provider could not be reached: refused, unresolved, or the connection dropped.</summary>
    Unreachable,

    /// <summary>The call did not complete within its time bound. Whether it took effect is not known.</summary>
    Timeout,

    /// <summary>The store did not accept the credential this application presented, or none was presented.</summary>
    Unauthenticated,

    /// <summary>The credential was accepted but may not perform this call (permission, quota, or billing).</summary>
    Forbidden,

    /// <summary>The store is limiting this application's rate; it may say how long to wait.</summary>
    RateLimited,

    /// <summary>The store is temporarily unable to serve anyone.</summary>
    Overloaded,

    /// <summary>The store refused the request itself as malformed, unsupported, or too large.</summary>
    InvalidRequest,

    /// <summary>The store answered as a success, but the answer breaks its contract: empty where content is required,
    /// or unreadable. Nothing may be assumed about whether the call took effect, and it is not transient.</summary>
    InvalidResponse,

    /// <summary>The addressed resource (a model, a container, a record) does not exist.</summary>
    NotFound,

    /// <summary>The call conflicted with the store's current state.</summary>
    Conflict,

    /// <summary>The store aborted the unit and nothing of it was kept, so the unit may be run again (a deadlock
    /// victim, a serialization failure).</summary>
    Transient
}
