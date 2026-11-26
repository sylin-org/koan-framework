using System.Text;
using Koan.Cache.Abstractions.Primitives;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Cache.Topology.Specs;

public sealed class CacheClientSerializerCoexistenceSpec
{
    [Fact]
    public async Task WithString_and_WithJson_string_coexist_without_poisoning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(ct);
        using var scope = AppHost.PushScope(host.Services);

        // String first, then JSON<string>
        await global::Koan.Cache.Cache.WithString("str-first").Set("plain-text", ct);
        await global::Koan.Cache.Cache.WithJson<string>("json-second").Set("json-text", ct);

        var strEntry = await global::Koan.Cache.Cache.Client.Get(new CacheKey("str-first"), new CacheEntryOptions(), ct);
        var jsonEntry = await global::Koan.Cache.Cache.Client.Get(new CacheKey("json-second"), new CacheEntryOptions(), ct);
        strEntry.Value!.ContentKind.Should().Be(CacheContentKind.String);
        jsonEntry.Value!.ContentKind.Should().Be(CacheContentKind.Json);

        (await global::Koan.Cache.Cache.WithString("str-first").Get(ct)).Should().Be("plain-text");
        (await global::Koan.Cache.Cache.WithJson<string>("json-second").Get(ct)).Should().Be("json-text");

        // JSON<string> first, then String
        await global::Koan.Cache.Cache.WithJson<string>("json-first").Set("json-first-val", ct);
        await global::Koan.Cache.Cache.WithString("str-second").Set("str-second-val", ct);

        (await global::Koan.Cache.Cache.WithJson<string>("json-first").Get(ct)).Should().Be("json-first-val");
        (await global::Koan.Cache.Cache.WithString("str-second").Get(ct)).Should().Be("str-second-val");
    }

    [Fact]
    public async Task WithBinary_and_WithJson_bytes_coexist_without_poisoning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(ct);
        using var scope = AppHost.PushScope(host.Services);

        var rawBytes = Encoding.UTF8.GetBytes("binary-payload");
        var jsonBytes = Encoding.UTF8.GetBytes("json-byte-payload");

        await global::Koan.Cache.Cache.WithBinary("bin-first").Set(rawBytes, ct);
        await global::Koan.Cache.Cache.WithJson<byte[]>("json-bytes-second").Set(jsonBytes, ct);

        var binEntry = await global::Koan.Cache.Cache.Client.Get(new CacheKey("bin-first"), new CacheEntryOptions(), ct);
        var jsonEntry = await global::Koan.Cache.Cache.Client.Get(new CacheKey("json-bytes-second"), new CacheEntryOptions(), ct);
        binEntry.Value!.ContentKind.Should().Be(CacheContentKind.Binary);
        jsonEntry.Value!.ContentKind.Should().Be(CacheContentKind.Json);

        (await global::Koan.Cache.Cache.WithBinary("bin-first").Get(ct)).Should().Equal(rawBytes);
        (await global::Koan.Cache.Cache.WithJson<byte[]>("json-bytes-second").Get(ct)).Should().Equal(jsonBytes);

        // JSON<byte[]> first, then Binary
        await global::Koan.Cache.Cache.WithJson<byte[]>("json-bytes-first").Set(jsonBytes, ct);
        await global::Koan.Cache.Cache.WithBinary("bin-second").Set(rawBytes, ct);

        (await global::Koan.Cache.Cache.WithJson<byte[]>("json-bytes-first").Get(ct)).Should().Equal(jsonBytes);
        (await global::Koan.Cache.Cache.WithBinary("bin-second").Get(ct)).Should().Equal(rawBytes);
    }
}
