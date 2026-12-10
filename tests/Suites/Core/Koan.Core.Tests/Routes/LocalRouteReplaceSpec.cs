using Koan.Core.Routes;

namespace Koan.Core.Tests.Routes;

/// <summary>
/// <see cref="LocalRoute.Replace(string, string, CancellationToken)"/> (core 5.4): a file written beside its target is
/// committed so a reader sees the old file or the new one whole, and a reader holding the old one never refuses the
/// writer. The fallback (forced here, as where the volume refuses the POSIX rename) is retried briefly against a held
/// target, then fails with the native failure.
/// </summary>
public sealed class LocalRouteReplaceSpec : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "koan-local-route-replace-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Target => Path.Combine(_directory, "target.bin");

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* a reader the spec failed on may still hold a file */ }
    }

    [Fact]
    public async Task Readers_holding_the_target_see_a_whole_version_and_never_refuse_an_overwrite()
    {
        var ct = TestContext.Current.CancellationToken;
        byte[][] versions = [Filled((byte)'a', 192 * 1024), Filled((byte)'b', 320 * 1024)];
        await File.WriteAllBytesAsync(Target, versions[0], ct);

        using var done = new CancellationTokenSource();
        var reads = 0;
        var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            do
            {
                byte[] seen;
                await using (var reader = Open(Target))
                {
                    using var copy = new MemoryStream();
                    await reader.CopyToAsync(copy, ct);
                    seen = copy.ToArray();
                }

                (seen.AsSpan().SequenceEqual(versions[0]) || seen.AsSpan().SequenceEqual(versions[1]))
                    .Should().BeTrue($"a read returned {seen.Length} bytes that are neither version whole");
                Interlocked.Increment(ref reads);
            }
            while (!done.IsCancellationRequested);
        }, ct)).ToArray();

        const int Overwrites = 100;
        try
        {
            for (var write = 1; write <= Overwrites; write++)
            {
                var temp = await Beside(versions[write % 2], ct);
                await LocalRoute.Replace(temp, Target, ct);
            }
        }
        finally
        {
            done.Cancel();
        }

        await Task.WhenAll(readers);
        reads.Should().BePositive();
        (await File.ReadAllBytesAsync(Target, ct)).Should().Equal(versions[Overwrites % 2]);
        Directory.GetFiles(_directory).Should().ContainSingle("every temporary file was committed");
    }

    [Fact]
    public async Task The_fallback_replaces_a_target_no_reader_holds()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(Target, [1], ct);

        await LocalRoute.Replace(await Beside([2], ct), Target, posix: false, ct);

        (await File.ReadAllBytesAsync(Target, ct)).Should().Equal([2]);
    }

    [Fact]
    public async Task The_fallback_waits_for_a_reader_that_lets_go()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(Target, [1], ct);
        var temp = await Beside([2], ct);
        var reader = Open(Target);

        var replacing = LocalRoute.Replace(temp, Target, posix: false, ct);
        await Task.Delay(15, ct);
        await reader.DisposeAsync();
        await replacing;

        (await File.ReadAllBytesAsync(Target, ct)).Should().Equal([2]);
    }

    [Fact]
    public async Task On_Windows_the_fallback_fails_with_the_native_failure_while_a_reader_keeps_holding()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(Target, [1], ct);
        var temp = await Beside([2], ct);
        await using var reader = Open(Target);

        var replace = () => LocalRoute.Replace(temp, Target, posix: false, ct);

        if (OperatingSystem.IsWindows())
        {
            await replace.Should().ThrowAsync<UnauthorizedAccessException>("Windows refuses a rename over an open file");
            File.Exists(temp).Should().BeTrue("a refused commit leaves the temporary file to its writer");
        }
        else
        {
            await replace();
            (await File.ReadAllBytesAsync(Target, ct)).Should().Equal([2]);
        }
    }

    private async Task<string> Beside(byte[] content, CancellationToken ct)
    {
        var temp = Target + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temp, content, ct);
        return temp;
    }

    private static FileStream Open(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);

    private static byte[] Filled(byte value, int length)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, value);
        return bytes;
    }
}
