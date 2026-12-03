using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Koan.Core.Nodes;
using Koan.Storage.Abstractions;
using Koan.Storage.Streams;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Storage.Connector.Local.Tests;

/// <summary>
/// Local's content-addressed layout (ST6b, owner decision 2026-12-03, rulings L1 to L8): one blob per distinct content
/// within a container, one instance per key, <c>names/</c> the truth and a blob's count a cache of it, and the sweep that
/// repairs what a crash or a hand leaves behind. The kit proves the store's meaning; this proves its layout.
/// </summary>
public sealed class LocalContentAddressedSpec : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-local-cas", Guid.NewGuid().ToString("N"));
    private readonly LocalStorageProvider _store;

    public LocalContentAddressedSpec()
        => _store = new LocalStorageProvider(Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions { BasePath = _root, SweepGrace = TimeSpan.Zero }));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* a spec that failed may still hold a file */ }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ContainerName Docs => _store.Names.Container("docs");

    private async Task Write(string key, string text, string container = "docs", string? contentType = "text/plain")
    {
        await using var content = new HashedContent(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        await _store.Write(_store.Names.Container(container), _store.Names.Key(key), content, contentType, Ct);
    }

    private async Task<string> Text(string key, string container = "docs")
    {
        await using var stream = await _store.OpenRead(_store.Names.Container(container), _store.Names.Key(key), Ct);
        return await new StreamReader(stream).ReadToEndAsync(Ct);
    }

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // The blob files of a container (its bytes), not its records.
    private string[] Blobs(string container = "docs")
    {
        var directory = Path.Combine(_root, container, "blobs");
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Where(static path => !path.EndsWith(".koan.json", StringComparison.Ordinal)).ToArray()
            : [];
    }

    private string BlobRecord(string sha, string container = "docs") => Path.Combine(_root, container, "blobs", sha[..2], sha[2..4], sha + ".koan.json");

    private string Instance(string key, string container = "docs") => Path.Combine(_root, container, "names", key + ".koan.json");

    private async Task<int> Count(string sha, string container = "docs")
    {
        using var record = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(BlobRecord(sha, container), Ct));
        return record.RootElement.GetProperty("instances").GetInt32();
    }

    [Fact]
    public async Task The_same_bytes_under_two_keys_are_one_blob_with_two_instances()
    {
        await Write("a/report.pdf", "same bytes");
        await Write("b/copy.pdf", "same bytes");

        Blobs().Should().ContainSingle().Which.Should().EndWith(Sha("same bytes") + ".pdf", "the first writer's extension names the blob");
        (await Count(Sha("same bytes"))).Should().Be(2);
        (await Text("a/report.pdf")).Should().Be("same bytes");
        (await Text("b/copy.pdf")).Should().Be("same bytes");
    }

    [Fact]
    public async Task Bytes_are_never_shared_across_containers()
    {
        await Write("one.txt", "shared text");
        await Write("one.txt", "shared text", container: "other");

        Blobs().Should().ContainSingle();
        Blobs("other").Should().ContainSingle();
        await _store.Delete(Docs, _store.Names.Key("one.txt"), Ct);
        (await Text("one.txt", container: "other")).Should().Be("shared text");
    }

    [Fact]
    public async Task Overwriting_a_key_releases_the_blob_it_named()
    {
        await Write("doc.txt", "first");
        await Write("doc.txt", "second");

        Blobs().Should().ContainSingle().Which.Should().EndWith(Sha("second") + ".txt");
        File.Exists(BlobRecord(Sha("first"))).Should().BeFalse();
        (await Text("doc.txt")).Should().Be("second");
    }

    [Fact]
    public async Task The_last_instance_removed_takes_the_blob_and_its_record()
    {
        await Write("a.txt", "kept twice");
        await Write("b.txt", "kept twice");

        (await _store.Delete(Docs, _store.Names.Key("a.txt"), Ct)).Should().BeTrue();
        Blobs().Should().ContainSingle();
        (await Count(Sha("kept twice"))).Should().Be(1);

        (await _store.Delete(Docs, _store.Names.Key("b.txt"), Ct)).Should().BeTrue();
        Blobs().Should().BeEmpty();
        File.Exists(BlobRecord(Sha("kept twice"))).Should().BeFalse();
    }

    [Fact]
    public async Task A_copy_within_a_container_is_a_new_instance_of_the_same_blob()
    {
        await Write("source.txt", "copied");

        await _store.Copy(Docs, _store.Names.Key("source.txt"), Docs, _store.Names.Key("target.txt"), Ct);

        Blobs().Should().ContainSingle();
        (await Count(Sha("copied"))).Should().Be(2);
        (await _store.Head(Docs, _store.Names.Key("target.txt"), Ct))!.ContentType.Should().Be("text/plain");
    }

    [Fact]
    public async Task Head_states_the_instance_with_the_content_hash_as_its_etag_and_never_opens_the_blob()
    {
        await Write("stat.txt", "stated", contentType: "text/markdown");
        File.Delete(Blobs().Single());

        var stat = await _store.Head(Docs, _store.Names.Key("stat.txt"), Ct);

        stat.Should().NotBeNull("the instance alone answers a stat");
        stat!.Length.Should().Be(6);
        stat.ContentType.Should().Be("text/markdown");
        stat.ETag.Should().Be($"\"{Sha("stated")}\"");
    }

    [Fact]
    public async Task The_instance_keeps_the_key_as_given_and_the_key_in_lower_case()
    {
        await using (var content = new HashedContent(new MemoryStream("x"u8.ToArray())))
            await _store.Write(Docs, _store.Names.Key("Reports/Q1.PDF"), content, null, Ct);

        var record = await File.ReadAllTextAsync(Instance("reports/q1.pdf"), Ct);
        record.Should().Contain("\"key\":\"reports/q1.pdf\"").And.Contain("\"given\":\"Reports/Q1.PDF\"");
        Blobs().Single().Should().EndWith(".pdf", "the extension is the lower-cased key's");
    }

    [Theory]
    [InlineData("a.koan.json")]
    [InlineData("dir.koan.json/b.txt")]
    [InlineData("A.KOAN.JSON")]
    public void A_key_with_a_segment_ending_as_a_record_does_is_refused(string key)
        => ((Action)(() => _store.Names.Key(key))).Should().Throw<ArgumentException>().WithMessage("*.koan.json*");

    [Fact]
    public async Task Concurrent_writes_of_the_same_bytes_under_many_keys_share_one_blob_counted_exactly()
    {
        const int Keys = 24;
        await Task.WhenAll(Enumerable.Range(0, Keys).Select(i => Task.Run(() => Write($"race/{i}.bin", "contended"), Ct)));

        Blobs().Should().ContainSingle();
        (await Count(Sha("contended"))).Should().Be(Keys);
        for (var i = 0; i < Keys; i++) (await Text($"race/{i}.bin")).Should().Be("contended");
    }

    [Fact]
    public async Task The_sweep_removes_a_blob_no_instance_names()
    {
        // A crash after the blob was placed and counted, before its instance was committed.
        await Write("orphan.txt", "orphaned");
        File.Delete(Instance("orphan.txt"));

        var sweep = await _store.Sweep(Ct);

        sweep.Lost.Should().BeEmpty();
        sweep.Removed.Should().Be(1);
        Blobs().Should().BeEmpty();
        File.Exists(BlobRecord(Sha("orphaned"))).Should().BeFalse();
    }

    [Fact]
    public async Task The_sweep_removes_an_instance_whose_blob_is_gone_and_the_node_is_degraded_until_a_clean_sweep()
    {
        await Write("kept.txt", "kept");
        await Write("lost.txt", "lost");
        File.Delete(Blobs().Single(path => path.Contains(Sha("lost"), StringComparison.Ordinal)));
        var step = _store.Node.Steps.Single(step => step.Id == "storage:local:sweep");

        var first = await step.Run(null!, Ct);

        first.State.Should().Be(NodeState.Degraded);
        first.Message.Should().Contain("docs/lost.txt");
        File.Exists(Instance("lost.txt")).Should().BeFalse();
        (await _store.Head(Docs, _store.Names.Key("lost.txt"), Ct)).Should().BeNull();
        (await Text("kept.txt")).Should().Be("kept");

        (await step.Run(null!, Ct)).State.Should().Be(NodeState.Ready, "the next sweep finds nothing lost");
    }

    [Fact]
    public async Task The_sweep_corrects_a_count_from_the_instances_that_name_the_blob()
    {
        await Write("a.txt", "counted");
        await Write("b.txt", "counted");
        var record = BlobRecord(Sha("counted"));
        await File.WriteAllTextAsync(record, (await File.ReadAllTextAsync(record, Ct)).Replace("\"instances\":2", "\"instances\":7"), Ct);

        var sweep = await _store.Sweep(Ct);

        sweep.Corrected.Should().Be(1);
        (await Count(Sha("counted"))).Should().Be(2);
    }

    [Fact]
    public async Task The_sweep_removes_temporary_files_and_a_blob_without_a_record()
    {
        await Write("placed.txt", "placed");
        var tmp = Directory.CreateDirectory(Path.Combine(_root, "docs", "tmp")).FullName;
        await File.WriteAllTextAsync(Path.Combine(tmp, ".koan-tmp-" + Guid.NewGuid().ToString("N")), "partial", Ct);
        var stray = Path.Combine(_root, "docs", "blobs", "ab", "cd", "abcd" + new string('0', 60) + ".bin");
        Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
        await File.WriteAllTextAsync(stray, "renamed in, never recorded", Ct);

        var sweep = await _store.Sweep(Ct);

        sweep.Removed.Should().Be(2);
        Directory.GetFiles(tmp).Should().BeEmpty();
        File.Exists(stray).Should().BeFalse();
        (await Text("placed.txt")).Should().Be("placed");
    }

    [Fact]
    public async Task The_sweep_prunes_empty_directories_under_names_and_blobs_and_keeps_those_still_in_use()
    {
        await Write("gone/deep/a.txt", "removed");
        await Write("kept/b.txt", "kept");
        await _store.Delete(Docs, _store.Names.Key("gone/deep/a.txt"), Ct);
        var keptBlob = Path.GetDirectoryName(Blobs().Single())!;

        var sweep = await _store.Sweep(Ct);

        sweep.Pruned.Should().Be(4, "names/gone/deep, names/gone, and the removed blob's two hash directories");
        Directory.Exists(Path.Combine(_root, "docs", "names", "gone")).Should().BeFalse();
        Directory.Exists(Path.Combine(_root, "docs", "names", "kept")).Should().BeTrue();
        Directory.Exists(keptBlob).Should().BeTrue();
        Directory.Exists(Path.Combine(_root, "docs", "names")).Should().BeTrue("the roots stay");
        (await Text("kept/b.txt")).Should().Be("kept");

        await Write("gone/deep/a.txt", "written again");
        (await Text("gone/deep/a.txt")).Should().Be("written again", "a write makes the directories it needs again");
    }

    [Fact]
    public async Task Within_the_grace_the_sweep_leaves_what_changed_alone()
    {
        var store = new LocalStorageProvider(Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions { BasePath = _root, SweepGrace = TimeSpan.FromMinutes(10) }));
        await Write("young.txt", "young");
        File.Delete(Instance("young.txt"));

        var sweep = await store.Sweep(Ct);

        sweep.Removed.Should().Be(0, "a blob counted moments ago may belong to a write in flight");
        Blobs().Should().ContainSingle();
    }
    [Fact]
    public async Task The_worker_rechecks_the_node_every_sweep_interval_on_the_host_clock_so_the_sweep_runs_again()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var options = Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions
        {
            BasePath = _root, SweepGrace = TimeSpan.Zero, SweepInterval = TimeSpan.FromHours(1)
        });
        var store = new LocalStorageProvider(options, time);
        using var graph = new AdapterGraph(time, [store.Node]);
        await using (var content = new HashedContent(new MemoryStream("debris"u8.ToArray())))
            await store.Write(Docs, store.Names.Key("debris.txt"), content, null, Ct);
        File.Delete(Instance("debris.txt"));

        using var worker = new LocalSweeper(graph, options, time);
        await worker.StartAsync(Ct);
        try
        {
            // Whenever the worker reaches its wait, the clock moves on in steps until the sweep has run: nothing here
            // depends on when the worker's loop starts, and the sweep cannot come before one interval on the host's clock.
            var advanced = TimeSpan.Zero;
            using (var bound = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                bound.CancelAfter(TimeSpan.FromSeconds(10));
                while (Blobs().Length > 0)
                {
                    time.Advance(TimeSpan.FromMinutes(1));
                    advanced += TimeSpan.FromMinutes(1);
                    await Task.Delay(10, bound.Token);
                }
            }

            advanced.Should().BeGreaterThanOrEqualTo(TimeSpan.FromHours(1), "the sweep waits one interval on the host's clock");
        }
        finally
        {
            await worker.StopAsync(Ct);
        }
    }
}
