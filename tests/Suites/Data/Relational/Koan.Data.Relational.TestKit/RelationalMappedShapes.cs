using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Core;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// The managed-map shapes every relational adapter honours (compact map: whole-object envelope, composite key parts,
/// provider-generated key) and the refusal of an ambient partition on an explicit map. Containers carry a per-run suffix, so
/// the proof needs no adapter-specific <c>DROP</c> and a rerun against a long-lived database starts clean.
/// </summary>
public static class RelationalMappedShapes
{
    public const string Source = "Mapped";

    public sealed class MappedEnvelope : Entity
    {
        public string Value { get; set; } = "";
    }

    public readonly record struct CustomerSiteId(long CustomerNo, short SiteNo);

    public sealed class MappedSite : Entity<CustomerSiteId>
    {
        public string DisplayName { get; set; } = "";
    }

    public sealed class GeneratedCustomer : Entity<long>
    {
        public string DisplayName { get; set; } = "";
    }

    /// <summary>The source's settings, over the fixture's Default source: same adapter, same store, managed lifecycle.</summary>
    public static IReadOnlyDictionary<string, string?> Settings(IReadOnlyDictionary<string, string?> boot, string connectionString)
    {
        var adapter = boot["Koan:Data:Sources:Default:Adapter"];
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"Koan:Data:Sources:{Source}:Adapter"] = adapter,
            [$"Koan:Data:Sources:{Source}:ConnectionString"] = connectionString,
            [$"Koan:Data:Sources:{Source}:StorageLifecycle"] = StorageLifecycle.Managed.ToString(),
            [$"Koan:Data:Sources:{Source}:Access"] = DataSourceAccess.ReadWrite.ToString(),
        };
    }

    public static void Declare(KoanApplicationBuilder koan, string run)
    {
        koan.Data.Source(Source).Map<MappedEnvelope>(map => map
            .Container("MAPPED_ENVELOPES_" + run)
            .Key(item => item.Id).Name("ID")
            .Object("DATA"));
        koan.Data.Source(Source).Map<MappedSite>(map => map
            .Container("MAPPED_SITES_" + run)
            .Key(item => item.Id).Parts(parts => parts
                .Property(key => key.CustomerNo).Name("CUSTOMER_NO")
                .Property(key => key.SiteNo).Name("SITE_NO"))
            .Property(item => item.DisplayName).Name("DISPLAY_NM"));
        koan.Data.Source(Source).Map<GeneratedCustomer>(map => map
            .Container("GENERATED_CUSTOMERS_" + run)
            .Key(item => item.Id).Name("ID").Generated()
            .Property(item => item.DisplayName).Name("DISPLAY_NM"));
    }

    public static string NewRun() => Guid.CreateVersion7().ToString("n")[^10..];

    public static async Task AssertShapesRoundTrip()
    {
        using (EntityContext.Source(Source))
        {
            var envelope = await new MappedEnvelope { Value = "whole object" }.Save();
            (await MappedEnvelope.Get(envelope.Id))!.Value.Should().Be("whole object");

            var site = await new MappedSite { Id = new CustomerSiteId(42, 3), DisplayName = "Primary" }.Save();
            (await MappedSite.Get(site.Id))!.DisplayName.Should().Be("Primary");

            var generated = await new GeneratedCustomer { DisplayName = "Generated" }.Save();
            generated.Id.Should().BeGreaterThan(0);
            generated.DisplayName = "Updated";
            await generated.Save();
            (await GeneratedCustomer.Get(generated.Id))!.DisplayName.Should().Be("Updated");

            // A declared map pins one physical container, so an ambient partition (which asks for a different one) is
            // refused, never answered from the pinned container as if it were the partition.
            using (EntityContext.Partition("must-not-alias"))
                (await FluentActions.Invoking(() => MappedEnvelope.Get(envelope.Id))
                    .Should().ThrowAsync<NotSupportedException>())
                    .Which.Message.Should().Contain("ambient partition");
        }
    }
}
