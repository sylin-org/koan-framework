using Koan.Core;

namespace Koan.Jobs;

/// <summary>The one place a failure becomes text Jobs stores or publishes (ledger <c>LastError</c>, transition notes,
/// lifecycle events). A provider or HTTP client message can carry a connection string, a token or a user's data, and the
/// ledger is readable by every job observer, so the text is de-identified before it leaves the handler's scope.</summary>
internal static class JobFailureText
{
    public static string Of(Exception error) => Redactor.DeIdentify(error.Message);
}
