namespace Koan.Testing.Containers;

/// <summary>The parsed form of the shared AWS emulator connection string (see <see cref="AwsEmulatorImage"/>).</summary>
public sealed record AwsEmulatorConnection(
    string Endpoint, string AccessKey, string SecretKey, string Region, string CaCertificatePath)
{
    public static AwsEmulatorConnection Empty { get; } =
        new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
}
