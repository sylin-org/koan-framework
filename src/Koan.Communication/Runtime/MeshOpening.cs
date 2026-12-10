namespace Koan.Communication.Runtime;

/// <summary>
/// What opening a signed frame decided: the envelope it carried, and the replay key to forget if its delivery fails;
/// or the reason it was refused.
/// </summary>
internal readonly record struct MeshOpening(
    bool Opened,
    ReadOnlyMemory<byte> Envelope,
    string? Seen,
    string Reason)
{
    public static MeshOpening Accept(ReadOnlyMemory<byte> envelope, string? seen) => new(true, envelope, seen, "");

    public static MeshOpening Refuse(string reason) => new(false, default, null, reason);
}
