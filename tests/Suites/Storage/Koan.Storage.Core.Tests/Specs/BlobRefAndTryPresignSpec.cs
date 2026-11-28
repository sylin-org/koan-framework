using System.Collections.Concurrent;
using System.Text;
using Koan.Core.Capabilities;
using Koan.Core.Hosting.App;
using Koan.Storage.Abstractions;
using Koan.Storage.Abstractions.Capabilities;
using Koan.Storage.Model;
using Koan.Storage.Options;
using Koan.Storage.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Storage.Core.Tests.Specs;

public sealed class BlobRefAndTryPresignSpec
{
    [Theory]
    [InlineData("avatar.png", "avatar.png")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("folder\\sub/report?.pdf", "report_.pdf")]
    [InlineData("bad<name>:here|*.txt", "bad_name__here__.txt")]
    [InlineData("..", "blob")]
    [InlineData(".", "blob")]
    public void SanitizeFileName_normalizes_unsafe_paths_and_characters(string input, string expected)
    {
        BlobRef.SanitizeFileName(input).Should().Be(expected);
    }

    [Fact]
    public async Task TryPresignRead_returns_null_when_provider_lacks_capability_and_uri_when_supported()
    {
        var nonPresignProvider = new MemoryStorageProvider("local-mock");
        var presignProvider = new PresigningMemoryStorageProvider("s3-mock");

        var options = new StorageOptions
        {
            DefaultProfile = "local",
            Profiles = new Dictionary<string, StorageOptions.StorageProfile>(StringComparer.OrdinalIgnoreCase)
            {
                ["local"] = new() { Provider = "local-mock", Container = "blobs" },
                ["remote"] = new() { Provider = "s3-mock", Container = "blobs" }
            }
        };

        using var plan = new StorageRoutingPlan(
            Microsoft.Extensions.Options.Options.Create(options),
            new StorageProviderCatalog([nonPresignProvider, presignProvider]),
            NullLogger<StorageRoutingPlan>.Instance);

        var storage = new StorageService(NullLogger<StorageService>.Instance, plan);

        (await storage.TryPresignRead("local", "blobs", "a.txt", TimeSpan.FromMinutes(5)))
            .Should().BeNull();

        var uri = await storage.TryPresignRead("remote", "blobs", "a.txt", TimeSpan.FromMinutes(5));
        uri.Should().NotBeNull();
        uri!.ToString().Should().Contain("blobs").And.Contain("a.txt");
    }

    [Fact]
    public async Task BlobRef_Store_ReadAllBytes_OpenRead_Head_and_Delete_roundtrip()
    {
        var provider = new MemoryStorageProvider("mem");
        var options = new StorageOptions
        {
            DefaultProfile = "default",
            Profiles = new Dictionary<string, StorageOptions.StorageProfile>(StringComparer.OrdinalIgnoreCase)
            {
                ["default"] = new() { Provider = "mem", Container = "docs" }
            }
        };

        using var plan = new StorageRoutingPlan(
            Microsoft.Extensions.Options.Options.Create(options),
            new StorageProviderCatalog([provider]),
            NullLogger<StorageRoutingPlan>.Instance);

        var storage = new StorageService(NullLogger<StorageService>.Instance, plan);
        var services = new ServiceCollection()
            .AddSingleton<IStorageService>(storage)
            .BuildServiceProvider();

        var previous = AppHost.Current;
        AppHost.Current = services;
        try
        {
            var payload = Encoding.UTF8.GetBytes("hello blobref");
            var blob = await BlobRef.Store(payload, "../../notes/resume.pdf");

            blob.Name.Should().Be("resume.pdf");
            blob.Key.Should().MatchRegex("^[0-9a-f]{32}/resume\\.pdf$");
            blob.Container.Should().Be("docs");
            blob.ContentType.Should().Be("application/pdf");
            blob.Size.Should().Be(payload.Length);
            blob.ContentHash.Should().NotBeNullOrEmpty();

            (await blob.ReadAllBytes()).Should().Equal(payload);
            await using (var stream = await blob.OpenRead())
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                ms.ToArray().Should().Equal(payload);
            }

            var stat = await blob.Head();
            stat.Should().NotBeNull();
            stat!.Length.Should().Be(payload.Length);

            (await blob.Delete()).Should().BeTrue();
            (await provider.Exists("docs", blob.Key)).Should().BeFalse();
        }
        finally
        {
            AppHost.Current = previous;
            await services.DisposeAsync();
        }
    }

    private class MemoryStorageProvider(string name)
        : IStorageProvider, IStatOperations
    {
        private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

        public string Name { get; } = name;
        public StorageProviderPlacement Placement => StorageProviderPlacement.Local;

        public virtual void Describe(ICapabilities caps)
        {
            caps.Add(StorageCaps.SequentialRead)
                .Add(StorageCaps.Seek)
                .Add(StorageCaps.Stat);
        }

        public async Task Write(string container, string key, Stream content, string? contentType, CancellationToken ct = default)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, ct);
            _objects[$"{container}:{key}"] = ms.ToArray();
        }

        public Task<Stream> OpenRead(string container, string key, CancellationToken ct = default)
        {
            if (!_objects.TryGetValue($"{container}:{key}", out var bytes))
                throw new FileNotFoundException(key);
            return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }

        public Task<(Stream Stream, long? Length)> OpenReadRange(string container, string key, long? from, long? to, CancellationToken ct = default)
        {
            if (!_objects.TryGetValue($"{container}:{key}", out var bytes))
                throw new FileNotFoundException(key);
            return Task.FromResult<(Stream, long?)>((new MemoryStream(bytes, writable: false), bytes.Length));
        }

        public Task<bool> Delete(string container, string key, CancellationToken ct = default)
            => Task.FromResult(_objects.TryRemove($"{container}:{key}", out _));

        public Task<bool> Exists(string container, string key, CancellationToken ct = default)
            => Task.FromResult(_objects.ContainsKey($"{container}:{key}"));

        public Task<ObjectStat?> Head(string container, string key, CancellationToken ct = default)
        {
            if (!_objects.TryGetValue($"{container}:{key}", out var bytes))
                return Task.FromResult<ObjectStat?>(null);
            return Task.FromResult<ObjectStat?>(new ObjectStat(bytes.Length, null, DateTimeOffset.UtcNow, "\"etag\""));
        }
    }

    private sealed class PresigningMemoryStorageProvider(string name)
        : MemoryStorageProvider(name), IPresignOperations
    {
        public override void Describe(ICapabilities caps)
        {
            base.Describe(caps);
            caps.Add(StorageCaps.PresignedRead)
                .Add(StorageCaps.PresignedWrite);
        }

        public Task<Uri> PresignRead(string container, string key, TimeSpan expiry, CancellationToken ct = default)
            => Task.FromResult(new Uri($"https://example.test/{container}/{key}?ttl={(int)expiry.TotalSeconds}"));

        public Task<Uri> PresignWrite(string container, string key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
            => Task.FromResult(new Uri($"https://example.test/{container}/{key}?write=1"));
    }
}
