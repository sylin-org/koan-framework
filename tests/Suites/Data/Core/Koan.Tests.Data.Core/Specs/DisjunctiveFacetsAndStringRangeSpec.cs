using System.Linq.Expressions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Facets;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs;

public sealed class DisjunctiveFacetsAndStringRangeSpec
{
    private sealed class CatalogItem : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public string Provider { get; set; } = "";
        public List<string> Areas { get; set; } = [];
        public int VramGb { get; set; }
        public string Name { get; set; } = "";
    }

    private static readonly CatalogItem[] Seed =
    [
        new() { Id = "openai.tts-pro", Provider = "openai", Areas = ["area.audio.tts"], VramGb = 8, Name = "OpenAI TTS Pro" },
        new() { Id = "openai.chat-pro", Provider = "openai", Areas = ["area.text.chat"], VramGb = 24, Name = "OpenAI Chat Pro" },
        new() { Id = "google.tts-pro", Provider = "google", Areas = ["area.audio.tts"], VramGb = 12, Name = "Google TTS Pro" },
        new() { Id = "google.asr-pro", Provider = "google", Areas = ["area.audio.asr"], VramGb = 16, Name = "Google ASR Pro" },
        new() { Id = "anthropic.chat", Provider = "anthropic", Areas = ["area.text.chat"], VramGb = 8, Name = "Claude Chat" }
    ];

    [Fact]
    public void BitsetFacetIndex_computes_hierarchical_rollups_exclusions_and_leave_one_out_counts()
    {
        var index = BitsetFacetIndex.Build(Seed, b => b
            .Facet("provider", x => x.Provider)
            .FacetMany("area", x => x.Areas, hierarchicalDotRollups: true)
            .Bucket("vram", "vram:<=16", x => x.VramGb <= 16)
            .Bucket("vram", "vram:>16", x => x.VramGb > 16));

        var result = index.Evaluate(new BitsetFacetQuery<CatalogItem>
        {
            Selections = new Dictionary<string, IReadOnlyList<string>>
            {
                ["provider"] = ["openai"],
                ["area"] = ["area.audio"],
                ["vram"] = ["!vram:>16"]
            },
            TextPredicate = (item, _) => item.Name.Contains("pro", StringComparison.OrdinalIgnoreCase)
        });

        result.ByteFootprint.Should().BeGreaterThan(0);
        result.TotalMatched.Should().Be(1);
        result.MatchedItems.Select(static x => x.Id).Should().Equal("openai.tts-pro");
        result.DisjunctiveCounts["provider"]["openai"].Should().Be(1);
        result.DisjunctiveCounts["provider"]["google"].Should().Be(2);
        result.DisjunctiveCounts["provider"]["anthropic"].Should().Be(0);
        result.DisjunctiveCounts["area"]["area"].Should().Be(1);
        result.DisjunctiveCounts["area"]["area.audio"].Should().Be(1);
        result.DisjunctiveCounts["area"]["area.audio.tts"].Should().Be(1);
        result.DisjunctiveCounts["area"]["area.audio.asr"].Should().Be(0);
        result.DisjunctiveCounts["vram"]["vram:<=16"].Should().Be(1);

        var andResult = index.Evaluate(new BitsetFacetQuery
        {
            Selections = new Dictionary<string, IReadOnlyList<string>> { ["area"] = ["area.audio", "area.audio.tts"] },
            GroupModes = new Dictionary<string, FacetSelectionMode> { ["area"] = FacetSelectionMode.AndWithinGroup }
        });
        andResult.TotalMatched.Should().Be(2);
    }

    [Fact]
    public async Task Data_FacetCounts_computes_leave_one_out_counts_with_ActiveFilter_and_activeSelections()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "inmemory" });
        var ct = TestContext.Current.CancellationToken;
        using var scope = EntityContext.Partition($"facets-{Guid.CreateVersion7():n}");
        await CatalogItem.UpsertMany(Seed, ct);

        var filterDims = new Dictionary<string, FacetDimension<CatalogItem>>
        {
            ["provider"] = new(x => x.Provider, Filter.Eq(nameof(CatalogItem.Provider), "openai"), FieldPath.Of(nameof(CatalogItem.Provider))),
            ["area"] = new(x => x.Areas, Filter.Path(nameof(CatalogItem.Areas), FilterOperator.Has, "area.audio.tts"), FieldPath.Of(nameof(CatalogItem.Areas)), hierarchicalDotRollups: true)
        };
        var counts = await Data<CatalogItem, string>.FacetCounts(Filter.Path(nameof(CatalogItem.VramGb), FilterOperator.Lte, 16), filterDims, ct: ct);
        counts["provider"]["openai"].Should().Be(1);
        counts["provider"]["google"].Should().Be(1);
        counts["area"]["area"].Should().Be(1);
        counts["area"]["area.audio"].Should().Be(1);

        var selectionDims = new Dictionary<string, FacetDimension<CatalogItem>>
        {
            ["provider"] = new(x => x.Provider, fieldPath: FieldPath.Of(nameof(CatalogItem.Provider))),
            ["area"] = new(x => x.Areas, fieldPath: FieldPath.Of(nameof(CatalogItem.Areas)), hierarchicalDotRollups: true)
        };
        var bySelections = await CatalogItem.FacetCounts(null, selectionDims,
            new Dictionary<string, string?> { ["provider"] = "google", ["area"] = "area.audio" }, ct);
        bySelections["provider"]["openai"].Should().Be(1);
        bySelections["provider"]["google"].Should().Be(2);
        bySelections["area"]["area.audio"].Should().Be(2);
        bySelections["area"]["area.audio.tts"].Should().Be(1);
        bySelections["area"]["area.audio.asr"].Should().Be(1);
    }

    [Fact]
    public async Task LinqFilterCompiler_lowers_ordinal_string_ranges_with_zero_ClrFilter_residuals()
    {
        Expression<Func<CatalogItem, bool>> pred =
            x => string.CompareOrdinal(x.Id, "google.") >= 0 && string.CompareOrdinal(x.Id, "google/") < 0;
        var compiled = LinqFilterCompiler.Compile(pred);
        FilterSplitter.Split(compiled, FilterSupport.Full, typeof(CatalogItem)).Residual.Should().BeNull();
        var ops = ((AllOf)compiled).Operands.Cast<FieldFilter>().ToArray();
        ops.Should().HaveCount(2);
        ops[0].Operator.Should().Be(FilterOperator.Gte);
        ops[1].Operator.Should().Be(FilterOperator.Lt);

        Filter.Equivalent(LinqFilterCompiler.Compile<CatalogItem>(x => 0 <= string.CompareOrdinal(x.Id, "google.")),
            FieldEqLike(FilterOperator.Gte, "google.")).Should().BeTrue();
        Filter.Equivalent(LinqFilterCompiler.Compile<CatalogItem>(x => string.Compare(x.Id, "google/", StringComparison.Ordinal) < 0),
            FieldEqLike(FilterOperator.Lt, "google/")).Should().BeTrue();
        Filter.Equivalent(LinqFilterCompiler.Compile<CatalogItem>(x => "google/".CompareTo(x.Id) > 0),
            FieldEqLike(FilterOperator.Lt, "google/")).Should().BeTrue();

        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "inmemory" });
        var ct = TestContext.Current.CancellationToken;
        using var scope = EntityContext.Partition($"range-{Guid.CreateVersion7():n}");
        await CatalogItem.UpsertMany([.. Seed,
            new CatalogItem { Id = "google/slash", Provider = "google" },
            new CatalogItem { Id = "Google.Upper", Provider = "google" }], ct);

        var matched = await CatalogItem.Where(x => string.CompareOrdinal(x.Id, "google.") >= 0 && string.CompareOrdinal(x.Id, "google/") < 0).ToList(ct);
        matched.Select(static x => x.Id).Order().Should().Equal("google.asr-pro", "google.tts-pro");
    }

    private static FieldFilter FieldEqLike(FilterOperator op, string value)
        => new(FieldPath.Of(nameof(CatalogItem.Id)), op, FilterValue.Of(value));
}
