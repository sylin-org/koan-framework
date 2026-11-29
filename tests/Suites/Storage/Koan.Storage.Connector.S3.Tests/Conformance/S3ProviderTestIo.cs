namespace Koan.Storage.Connector.S3.Tests.Conformance;

/// <summary>Small stream helpers shared by the oracle and emulator suites.</summary>
public static class S3ProviderTestIo
{
    /// <summary>Drains and disposes <paramref name="stream"/>, returning every byte it produced.</summary>
    public static async Task<byte[]> ReadAll(Stream stream)
    {
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            return buffer.ToArray();
        }
    }
}
