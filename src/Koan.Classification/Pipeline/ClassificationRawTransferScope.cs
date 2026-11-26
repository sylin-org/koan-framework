namespace Koan.Classification.Pipeline;

/// <summary>
/// Internal raw-ciphertext plumbing guard. When active on the current async flow, classified write transforms
/// preserve existing valid <c>kfe1:</c> envelopes verbatim instead of treating them as caller plaintext.
/// Never exposed to external caller inputs.
/// </summary>
internal static class ClassificationRawTransferScope
{
    private static readonly AsyncLocal<int> Depth = new();

    public static bool IsActive => Depth.Value > 0;

    public static IDisposable Enter()
    {
        Depth.Value++;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Depth.Value = Math.Max(0, Depth.Value - 1);
        }
    }
}
