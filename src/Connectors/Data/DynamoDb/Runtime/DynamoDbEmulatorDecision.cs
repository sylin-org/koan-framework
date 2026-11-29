using Koan.Aws.Shared;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// The outcome of the gated AWS Emulator adoption decision. <see cref="Endpoint"/> is non-null only when the
/// outcome is adopted; <see cref="Detail"/> names the explicit AWS variable that forbade discovery, the redacted
/// emulator that was found without keys, or (adopted) that the lowest of several emulators was taken.
/// <see cref="Describe"/> is the provenance-safe form: endpoint and port only, never a key.
/// </summary>
internal sealed record DynamoDbEmulatorDecision(AwsEmulatorEndpoint? Endpoint, string Outcome, string? Detail = null)
{
    public string Describe()
    {
        var head = Endpoint is not null ? Endpoint.Redacted : Outcome;
        return Detail is null ? head : $"{head} ({Detail})";
    }

    /// <summary>The synthesized record text would print the emulator's per-run keys; this never does.</summary>
    public override string ToString() => Describe();
}
