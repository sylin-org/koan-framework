using System.Collections.Concurrent;
using System.Security.Cryptography;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Core.Recipes;
using Koan.Media.Web.Controllers;
using Koan.Media.Web.Infrastructure;
using Koan.Media.Web.Options;
using Koan.Media.Web.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using AwesomeAssertions;

namespace Koan.Media.Web.Tests;

[Collection("media-web")]
public sealed class StreamFreeServingSpec(MediaWebHostFixture fixture)
{
    private static MediaController CreateController(IMediaSource source, DefaultHttpContext http)
    {
        var registry = new MediaRecipeRegistry([], options: null, NullLogger<MediaRecipeRegistry>.Instance);
        var services = new ServiceCollection().BuildServiceProvider();
        var controller = new MediaController(
            registry,
            source,
            Microsoft.Extensions.Options.Options.Create(new MediaWebOptions()),
            NullLogger<MediaController>.Instance,
            services);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    [Fact]
    public async Task MediaController_304_HEAD_and_cached_derivation_never_call_OpenAsync()
    {
        var sourceBytes = new byte[] { 10, 20, 30, 40, 50 };
        var derivedBytes = new byte[] { 1, 2, 3 };
        var source = new CountingMediaSource("photo", sourceBytes, "image/jpeg");

        var recipe = MediaUrlParser.Parse(
            seedRecipe: new MediaRecipeRegistry([], null).TryResolve("png", out var pngSeed) ? pngSeed : null,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["w"] = "32" },
            adHocAllowed: true,
            strict: false).Recipe;
        var fingerprint = recipe.Fingerprint();
        source.SeedDerivation("photo", fingerprint, derivedBytes, "image/png");

        var rawEtag = $"\"{source.HashPrefix}-raw\"";
        var derivedEtag = $"\"{source.HashPrefix}-{fingerprint}\"";

        // 1. Raw HEAD -> 200 OK with Content-Length, 0 OpenAsync calls.
        var rawHeadHttp = new DefaultHttpContext();
        rawHeadHttp.Request.Method = HttpMethods.Head;
        var rawHeadResult = await CreateController(source, rawHeadHttp).HeadOriginal("photo", CancellationToken.None);
        rawHeadResult.Should().BeOfType<OkResult>();
        rawHeadHttp.Response.ContentLength.Should().Be(sourceBytes.Length);
        rawHeadHttp.Response.Headers[HttpHeaderNames.ETag].ToString().Should().Be(rawEtag);
        source.OpenCount.Should().Be(0);

        // 2. Raw GET with If-None-Match -> 304 NotModified, 0 OpenAsync calls.
        var raw304Http = new DefaultHttpContext();
        raw304Http.Request.Method = HttpMethods.Get;
        raw304Http.Request.Headers[HttpHeaderNames.IfNoneMatch] = rawEtag;
        var raw304Result = await CreateController(source, raw304Http).GetOriginal("photo", CancellationToken.None);
        raw304Result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status304NotModified);
        source.OpenCount.Should().Be(0);

        // 3. Cached recipe GET with If-None-Match -> 304 NotModified, 0 OpenAsync and 0 OpenDerivationAsync calls.
        var recipe304Http = new DefaultHttpContext();
        recipe304Http.Request.Method = HttpMethods.Get;
        recipe304Http.Request.QueryString = new QueryString("?w=32");
        recipe304Http.Request.Headers[HttpHeaderNames.IfNoneMatch] = derivedEtag;
        var recipe304Result = await CreateController(source, recipe304Http).GetWithSeed("photo", "png", CancellationToken.None);
        recipe304Result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status304NotModified);
        source.OpenCount.Should().Be(0);
        source.OpenDerivationCount.Should().Be(0);

        // 4. Cached recipe HEAD -> 200 OK from HeadDerivationAsync, 0 OpenAsync and 0 OpenDerivationAsync calls.
        var recipeHeadHttp = new DefaultHttpContext();
        recipeHeadHttp.Request.Method = HttpMethods.Head;
        recipeHeadHttp.Request.QueryString = new QueryString("?w=32");
        var recipeHeadResult = await CreateController(source, recipeHeadHttp).HeadWithSeed("photo", "png", CancellationToken.None);
        recipeHeadResult.Should().BeOfType<OkResult>();
        recipeHeadHttp.Response.ContentLength.Should().Be(derivedBytes.Length);
        recipeHeadHttp.Response.Headers["X-Koan-Media-FromCache"].ToString().Should().Be("hit");
        source.OpenCount.Should().Be(0);
        source.OpenDerivationCount.Should().Be(0);

        // 5. Cached recipe GET -> FileStreamResult from OpenDerivationAsync, still 0 OpenAsync calls.
        var recipeGetHttp = new DefaultHttpContext();
        recipeGetHttp.Request.Method = HttpMethods.Get;
        recipeGetHttp.Request.QueryString = new QueryString("?w=32");
        var recipeGetResult = await CreateController(source, recipeGetHttp).GetWithSeed("photo", "png", CancellationToken.None);
        var streamResult = recipeGetResult.Should().BeOfType<FileStreamResult>().Which;
        await using (streamResult.FileStream)
        {
            using var ms = new MemoryStream();
            await streamResult.FileStream.CopyToAsync(ms);
            ms.ToArray().Should().Equal(derivedBytes);
        }
        source.OpenCount.Should().Be(0);
        source.OpenDerivationCount.Should().Be(1);
    }

    [Fact]
    public async Task Upload_persists_entity_row_with_tags_and_StorageMediaController_Head_honors_304()
    {
        _ = fixture;
        var payload = new byte[] { 4, 5, 6, 7, 8, 9 };
        var key = $"head-304-{Guid.NewGuid():N}.bin";
        var tags = new Dictionary<string, string>(StringComparer.Ordinal) { ["album"] = "vacation" };

        var uploaded = await ScopedMedia.Upload(new MemoryStream(payload), key, "application/octet-stream", tags);

        var persisted = await Data<ScopedMedia, string>.Get(uploaded.Id, CancellationToken.None);
        persisted.Should().NotBeNull("Upload persists its Data row symmetrically with Store");
        persisted!.Tags.Should().ContainKey("album").WhoseValue.Should().Be("vacation");

        var source = new MediaEntitySource<ScopedMedia>();
        var head = await source.HeadAsync(uploaded.Id, CancellationToken.None);
        head.Should().NotBeNull();
        head!.ContentLength.Should().Be(payload.Length);
        head.ContentType.Should().Be("application/octet-stream");

        // Probe Head via StorageMediaController to capture the exact ETag.
        var probeHttp = new DefaultHttpContext();
        probeHttp.Request.Method = HttpMethods.Head;
        var probeController = new TestStorageMediaController { ControllerContext = new ControllerContext { HttpContext = probeHttp } };
        var probeResult = await probeController.Head(key, CancellationToken.None);
        probeResult.Should().BeOfType<OkResult>();
        var etag = probeHttp.Response.Headers[HttpHeaderNames.ETag].ToString();
        etag.Should().NotBeNullOrEmpty();

        // StorageMediaController.Head with strong If-None-Match -> 304.
        var head304Http = new DefaultHttpContext();
        head304Http.Request.Method = HttpMethods.Head;
        head304Http.Request.Headers[HttpHeaderNames.IfNoneMatch] = etag;
        var head304Controller = new TestStorageMediaController { ControllerContext = new ControllerContext { HttpContext = head304Http } };
        var head304Result = await head304Controller.Head(key, CancellationToken.None);
        head304Result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status304NotModified);

        // StorageMediaController.Head with weak If-None-Match -> 304 (RFC 9110 weak comparison).
        var weakHead304Http = new DefaultHttpContext();
        weakHead304Http.Request.Method = HttpMethods.Head;
        weakHead304Http.Request.Headers[HttpHeaderNames.IfNoneMatch] = $"W/{etag}";
        var weakHeadController = new TestStorageMediaController { ControllerContext = new ControllerContext { HttpContext = weakHead304Http } };
        var weakHeadResult = await weakHeadController.Head(key, CancellationToken.None);
        weakHeadResult.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status304NotModified);

        // StorageMediaController.Get with weak If-None-Match -> 304.
        var weakGet304Http = new DefaultHttpContext();
        weakGet304Http.Request.Method = HttpMethods.Get;
        weakGet304Http.Request.Headers[HttpHeaderNames.IfNoneMatch] = $"W/{etag}";
        var weakGetController = new TestStorageMediaController { ControllerContext = new ControllerContext { HttpContext = weakGet304Http } };
        var weakGetResult = await weakGetController.Get(key, CancellationToken.None);
        weakGetResult.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status304NotModified);
    }

    private sealed class TestStorageMediaController : StorageMediaController<ScopedMedia>;

    private sealed class CountingMediaSource : IMediaSource
    {
        private readonly string _id;
        private readonly byte[] _bytes;
        private readonly string _contentType;
        private readonly string _hashHex;
        private readonly DateTimeOffset _lastModified = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
        private readonly ConcurrentDictionary<string, (byte[] Bytes, string ContentType)> _derivations = new(StringComparer.Ordinal);

        public CountingMediaSource(string id, byte[] bytes, string contentType)
        {
            _id = id;
            _bytes = bytes;
            _contentType = contentType;
            _hashHex = Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        public string HashPrefix => _hashHex[..12];
        public int OpenCount;
        public int OpenDerivationCount;

        public void SeedDerivation(string sourceId, string fingerprint, byte[] bytes, string contentType)
            => _derivations[$"{sourceId}:{fingerprint}"] = (bytes, contentType);

        public Task<MediaSourceHead?> HeadAsync(string id, CancellationToken ct = default)
        {
            if (!string.Equals(id, _id, StringComparison.Ordinal))
                return Task.FromResult<MediaSourceHead?>(null);

            return Task.FromResult<MediaSourceHead?>(new MediaSourceHead(
                id, _hashHex, _lastModified, _contentType, _bytes.Length));
        }

        public Task<MediaSourceHandle?> OpenAsync(string id, CancellationToken ct = default)
        {
            Interlocked.Increment(ref OpenCount);
            if (!string.Equals(id, _id, StringComparison.Ordinal))
                return Task.FromResult<MediaSourceHandle?>(null);

            return Task.FromResult<MediaSourceHandle?>(new MediaSourceHandle(
                id, new MemoryStream(_bytes, writable: false), _hashHex, _lastModified, _contentType));
        }

        public Task<MediaDerivationHead?> HeadDerivationAsync(string sourceId, string recipeFingerprint, CancellationToken ct = default)
        {
            if (!_derivations.TryGetValue($"{sourceId}:{recipeFingerprint}", out var entry))
                return Task.FromResult<MediaDerivationHead?>(null);

            return Task.FromResult<MediaDerivationHead?>(new MediaDerivationHead(entry.Bytes.Length, entry.ContentType));
        }

        public Task<MediaDerivationHandle?> OpenDerivationAsync(string sourceId, string recipeFingerprint, CancellationToken ct = default)
        {
            Interlocked.Increment(ref OpenDerivationCount);
            if (!_derivations.TryGetValue($"{sourceId}:{recipeFingerprint}", out var entry))
                return Task.FromResult<MediaDerivationHandle?>(null);

            return Task.FromResult<MediaDerivationHandle?>(new MediaDerivationHandle(
                new MemoryStream(entry.Bytes, writable: false), entry.ContentType));
        }
    }
}
