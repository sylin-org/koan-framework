using Koan.Storage.Streams;
using AwesomeAssertions;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.Local;
using Koan.Storage.Connector.Local.Infrastructure;
using Microsoft.Extensions.Options;
using System.Text;
using Xunit;

namespace Koan.Storage.Connector.Local.Tests;

/// <summary>
/// Comprehensive tests for LocalStorageProvider
/// What the shared kit does not reach on the provider itself: path traversal protection, atomic writes, server-side copy,
/// a stable etag and empty-container listing. CRUD, range, head and prefix listing are LocalStorageConformance; the layout is LocalContentAddressedSpec.
/// </summary>
public class LocalStorageProviderTests : IDisposable
{
    private readonly string _testBasePath;
    private readonly LocalStorageProvider _provider;
    private readonly LocalStorageOptions _options;

    public LocalStorageProviderTests()
    {
        _testBasePath = Path.Combine(Path.GetTempPath(), "koan-local-storage-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testBasePath);

        _options = new LocalStorageOptions { BasePath = _testBasePath };
        _provider = new LocalStorageProvider(Microsoft.Extensions.Options.Options.Create(_options));
    }

    private ContainerName Container(string name) => _provider.Names.Container(name);

    private ObjectKey Key(string name) => _provider.Names.Key(name);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testBasePath))
                Directory.Delete(_testBasePath, recursive: true);
        }
        catch { /* Ignore cleanup errors */ }
    }

    #region Path Traversal Protection

    [Fact(DisplayName = "SECURITY-001: Should block path traversal with dot-dot")]
    public async Task Should_Block_Path_Traversal_DotDot()
    {
        // Arrange
        var container = Container("secure-container");
        const string maliciousKey = "../../../etc/passwd";

        // Act
        Func<Task> act = async () =>
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hack"));
            await _provider.Write(container, Key(maliciousKey), new HashedContent(stream), null);
        };

        // Assert
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*'..' segment*");
    }

    [Fact(DisplayName = "SECURITY-002: Should block path traversal with dot segments")]
    public async Task Should_Block_Path_Traversal_Dot_Segments()
    {
        // Arrange
        var container = Container("secure-container");
        const string maliciousKey = "foo/./../../secret.txt";

        // Act
        Func<Task> act = async () =>
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hack"));
            await _provider.Write(container, Key(maliciousKey), new HashedContent(stream), null);
        };

        // Assert
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*'.' segment*");
    }

    [Theory(DisplayName = "SECURITY-003: Should block portable invalid characters in key")]
    [InlineData("<")]
    [InlineData(">")]
    [InlineData(":")]
    [InlineData("\"")]
    [InlineData("|")]
    [InlineData("?")]
    [InlineData("*")]
    [InlineData("\u0001")]
    public async Task Should_Block_Invalid_Characters(string invalidCharacter)
    {
        // Arrange
        var container = Container("secure-container");
        var invalidKey = $"file{invalidCharacter}.txt";

        // Act
        Func<Task> act = async () =>
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("test"));
            await _provider.Write(container, Key(invalidKey), new HashedContent(stream), null);
        };

        // Assert
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*refuses*");
    }

    [Fact(DisplayName = "SECURITY-004: Should allow legitimate nested paths")]
    public async Task Should_Allow_Legitimate_Nested_Paths()
    {
        // Arrange
        var container = Container("docs");
        var key = Key("2025/01/report.pdf");

        // Act
        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("PDF content")))
        {
            await _provider.Write(container, key, new HashedContent(stream), "application/pdf");
        }

        var exists = await _provider.Head(container, key) is not null;

        // Assert
        exists.Should().BeTrue();
    }

    [Fact(DisplayName = "SECURITY-005: Should block container traversal during listing")]
    public async Task Should_Block_Container_Traversal_During_Listing()
    {
        var list = async () => await ((IListOperations)_provider)
            .ListObjects(Container("../../outside"))
            .ToListAsync();

        await list.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*refuses*");
    }

    #endregion

    #region Atomic Writes

    [Fact(DisplayName = "ATOMIC-001: Should use atomic write pattern (temp + rename)")]
    public async Task Should_Use_Atomic_Write_Pattern()
    {
        // Arrange
        var container = Container("atomic-test");
        var key = Key("atomic-file.txt");
        const string content = "atomic content";

        // Act - Write should use temp file + rename pattern
        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(content)))
        {
            await _provider.Write(container, key, new HashedContent(stream), "text/plain");
        }

        // Assert - File should exist and be readable
        var exists = await _provider.Head(container, key) is not null;
        exists.Should().BeTrue();

        // Verify no temp files left behind
        var containerPath = Path.Combine(_testBasePath, container.Value);
        var tempFiles = Directory.GetFiles(containerPath, "*.tmp-*", SearchOption.AllDirectories);
        tempFiles.Should().BeEmpty("temp files should be cleaned up after successful write");
    }

    [Fact(DisplayName = "ATOMIC-002: Should overwrite existing file atomically")]
    public async Task Should_Overwrite_Atomically()
    {
        // Arrange
        var container = Container("overwrite-test");
        var key = Key("overwrite.txt");

        // Write v1
        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("version 1")))
        {
            await _provider.Write(container, key, new HashedContent(stream), "text/plain");
        }

        // Act - Write v2
        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("version 2")))
        {
            await _provider.Write(container, key, new HashedContent(stream), "text/plain");
        }

        // Assert - Should have v2 content
        string content;
        await using (var stream = await _provider.OpenRead(container, key))
        using (var reader = new StreamReader(stream))
        {
            content = await reader.ReadToEndAsync();
        }

        content.Should().Be("version 2");
    }

    #endregion

    #region Stat Operations

    [Fact(DisplayName = "STAT-003: Should generate stable ETag")]
    public async Task Should_Generate_Stable_ETag()
    {
        // Arrange
        var container = Container("etag-test");
        var key = Key("etag-file.txt");

        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("content")))
        {
            await _provider.Write(container, key, new HashedContent(stream), "text/plain");
        }

        // Act - Get ETag twice
        var statOps = _provider;
        var stat1 = await statOps.Head(container, key);
        var stat2 = await statOps.Head(container, key);

        // Assert - Should be same (stable)
        stat1!.ETag.Should().Be(stat2!.ETag);
    }

    #endregion

    #region Server-Side Copy

    [Fact(DisplayName = "COPY-001: Should copy file within same container")]
    public async Task Should_Copy_Within_Container()
    {
        // Arrange
        var container = Container("copy-test");
        var sourceKey = Key("source.txt");
        var targetKey = Key("target.txt");
        const string content = "copy this";

        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(content)))
        {
            await _provider.Write(container, sourceKey, new HashedContent(stream), "text/plain");
        }

        // Act
        var copyOps = (IServerSideCopy)_provider;
        var copied = await copyOps.Copy(container, sourceKey, container, targetKey);

        // Assert
        copied.Should().BeTrue();

        // Verify target exists and has same content
        await using (var stream = await _provider.OpenRead(container, targetKey))
        using (var reader = new StreamReader(stream))
        {
            var targetContent = await reader.ReadToEndAsync();
            targetContent.Should().Be(content);
        }
    }

    [Fact(DisplayName = "COPY-002: Should copy file across containers")]
    public async Task Should_Copy_Across_Containers()
    {
        // Arrange
        var sourceContainer = Container("source-container");
        var targetContainer = Container("target-container");
        var key = Key("file.txt");
        const string content = "cross-container copy";

        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(content)))
        {
            await _provider.Write(sourceContainer, key, new HashedContent(stream), "text/plain");
        }

        // Act
        var copyOps = (IServerSideCopy)_provider;
        var copied = await copyOps.Copy(sourceContainer, key, targetContainer, key);

        // Assert
        copied.Should().BeTrue();
        var existsInTarget = await _provider.Head(targetContainer, key) is not null;
        existsInTarget.Should().BeTrue();
    }

    #endregion

    #region List Operations

    [Fact(DisplayName = "LIST-003: Should return empty list for empty container")]
    public async Task Should_Return_Empty_List_For_Empty_Container()
    {
        // Arrange
        var container = Container("empty-container");

        // Act
        var listOps = (IListOperations)_provider;
        var objects = await listOps.ListObjects(container).ToListAsync();

        // Assert
        objects.Should().BeEmpty();
    }

    #endregion

    #region Provider Capabilities

    [Fact(DisplayName = "CAP-001: Should report correct provider name")]
    public void Should_Report_Provider_Name()
    {
        // Assert
        _provider.Name.Should().Be("local");
    }

    [Fact(DisplayName = "CAP-002: Should report correct capabilities")]
    public void Should_Report_Capabilities()
    {
        // Assert
        var binding = Koan.Core.Capabilities.CapabilityBinding.Of(_provider);
        binding.Get<IRangedRead>().Should().NotBeNull();
        binding.Get<IPresignOperations>().Should().BeNull();
        binding.Get<IServerSideCopy>().Should().NotBeNull();
        binding.Get<IListOperations>().Should().NotBeNull();
        _provider.Placement.Should().Be(StorageProviderPlacement.Local);
    }

    #endregion
}
