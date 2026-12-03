using Koan.Core.Failures;

namespace Koan.AI.Resilience;

/// <summary>
/// The kinds the AI family adds over core's (Ai§3 Failure), carried in <see cref="FailureMeaning.FamilyKind"/>. Each
/// refines <see cref="AdapterFailureKind.InvalidRequest"/>: what this request asked for cannot be answered as asked, so
/// repeating it unchanged does not help, and a reader that knows only core still decides by the core kind. None is the
/// credential being refused (that is <see cref="AdapterFailureKind.Forbidden"/>), and an answer that finished normally
/// but does not read as the requested type is core's <see cref="AdapterFailureKind.InvalidResponse"/>.
/// </summary>
public enum AiFailureKind
{
    /// <summary>The model declined to answer.</summary>
    Refused,

    /// <summary>The provider's safety filter stopped the prompt or the answer.</summary>
    Blocked,

    /// <summary>The answer stopped at the output limit before it was complete.</summary>
    Truncated
}
