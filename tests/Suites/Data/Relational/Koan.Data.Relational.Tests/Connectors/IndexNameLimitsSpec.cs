using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Koan.Core.Naming;
using Koan.Data.Connector.Cockroach;
using Koan.Data.Connector.Postgres;
using Koan.Data.Core.Naming;
using Xunit;

namespace Koan.Data.Relational.Tests.Connectors;

/// <summary>
/// Name issuer conformance across every relational store grammar (Rel 9, data 6): derived names, explicit names,
/// partition-qualified names, tenant-scoped unique names, lexical index names, and deterministic byte clamping.
/// </summary>
public sealed class IndexNameLimitsSpec
{
    private static readonly NameGrammar PgGrammar = new PostgresProvider().Names;
    private static readonly NameGrammar CrdbGrammar = new CockroachProvider().Names;
    private static readonly NameGrammar MySqlGrammar = new() { MaxBytes = 64 };
    private static readonly NameGrammar SqlServerGrammar = new() { MaxBytes = 128 };
    private static readonly NameGrammar FirebirdGrammar = new() { MaxBytes = 63 };
    private static readonly NameGrammar SqliteGrammar = NameGrammar.Unbounded;

    [Fact]
    public void Derived_names_within_limit_are_unchanged()
    {
        const string table = "Customer#p2";
        StorageNameGenerator.IssueIndexName(table, null, ["Email"], unique: false, PgGrammar).Value
            .Should().Be("IX_Customer#p2_Email");
        StorageNameGenerator.IssueIndexName(table, null, ["Email"], unique: true, MySqlGrammar).Value
            .Should().Be("UX_Customer#p2_Email");
    }

    [Fact]
    public void Long_derived_names_stay_distinct_and_respect_each_store_limit()
    {
        var table = "Order_" + new string('c', 140);
        foreach (var grammar in new[] { PgGrammar, CrdbGrammar, MySqlGrammar, SqlServerGrammar, FirebirdGrammar })
        {
            var email = StorageNameGenerator.IssueIndexName(table, null, ["Email"], unique: false, grammar).Value;
            var phone = StorageNameGenerator.IssueIndexName(table, null, ["Phone"], unique: false, grammar).Value;

            email.Should().NotBe(phone);
            Encoding.UTF8.GetByteCount(email).Should().BeLessThanOrEqualTo(grammar.MaxBytes!.Value);
            Encoding.UTF8.GetByteCount(phone).Should().BeLessThanOrEqualTo(grammar.MaxBytes!.Value);
            StorageNameGenerator.IssueIndexName(table, null, ["Email"], unique: false, grammar).Value
                .Should().Be(email, "issued names are deterministic");
        }
    }

    [Fact]
    public void Multibyte_utf8_clamping_never_splits_a_rune()
    {
        var prefix = new string('é', 40);
        var issued = StorageNameGenerator.IssueIndexName(
            prefix,
            null,
            ["Tail"],
            unique: false,
            PgGrammar).Value;

        Encoding.UTF8.GetByteCount(issued).Should().BeLessThanOrEqualTo(63);
        Utf8Valid(issued).Should().BeTrue();
    }

    [Fact]
    public void Explicit_names_stay_exact_on_root_and_qualify_with_table_hash_on_partitions()
    {
        var hash1 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Customer#p1")), 0, 4).ToLowerInvariant();
        var hash2 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Customer#p2")), 0, 4).ToLowerInvariant();

        StorageNameGenerator.IssueIndexName("Customer", "UX_Email", ["Email"], unique: true, PgGrammar, partitioned: false).Value
            .Should().Be("UX_Email");

        var p1 = StorageNameGenerator.IssueIndexName("Customer#p1", "UX_Email", ["Email"], unique: true, PgGrammar, partitioned: true).Value;
        var p2 = StorageNameGenerator.IssueIndexName("Customer#p2", "UX_Email", ["Email"], unique: true, PgGrammar, partitioned: true).Value;

        p1.Should().Be($"UX_Email_{hash1}");
        p2.Should().Be($"UX_Email_{hash2}");
        p1.Should().NotBe(p2);
    }

    [Fact]
    public void Long_explicit_names_on_partitions_stay_distinct_under_63_bytes()
    {
        var explicitName = "UX_" + new string('n', 70);
        var p1 = StorageNameGenerator.IssueIndexName("Customer#p1", explicitName, ["Email"], unique: true, PgGrammar, partitioned: true).Value;
        var p2 = StorageNameGenerator.IssueIndexName("Customer#p2", explicitName, ["Email"], unique: true, PgGrammar, partitioned: true).Value;

        p1.Should().NotBe(p2);
        Encoding.UTF8.GetByteCount(p1).Should().BeLessThanOrEqualTo(63);
        Encoding.UTF8.GetByteCount(p2).Should().BeLessThanOrEqualTo(63);
    }

    [Fact]
    public void Unbounded_grammar_keeps_long_names_uncut()
    {
        var explicitName = "ix_" + new string('n', 90);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Post#audit")), 0, 4).ToLowerInvariant();
        StorageNameGenerator.IssueIndexName("Post#audit", explicitName, ["Topic"], unique: false, SqliteGrammar, partitioned: true).Value
            .Should().Be($"{explicitName}_{hash}");
    }

    [Fact]
    public void Scoped_unique_indexes_never_collide_with_their_global_predecessor_and_fit_grammar()
    {
        var container = "Member_" + new string('m', 50);
        var scoped = StorageNameGenerator.IssueIndexName(
            container,
            explicitName: null,
            ["Email"],
            unique: true,
            FirebirdGrammar,
            scopeLeading: ["__koan_tenant"]).Value;
        var global = StorageNameGenerator.IssueIndexName(
            container,
            explicitName: null,
            ["Email"],
            unique: true,
            FirebirdGrammar,
            scopeLeading: null).Value;

        scoped.Should().NotBe(global);
        Encoding.UTF8.GetByteCount(scoped).Should().BeLessThanOrEqualTo(63);
    }

    [Fact]
    public void Lexical_index_names_respect_store_grammar_and_distinctness()
    {
        var longTableA = "Catalog_" + new string('a', 70);
        var longTableB = "Catalog_" + new string('b', 70);
        var lexA = StorageNameGenerator.IssueLexicalIndexName(longTableA, MySqlGrammar).Value;
        var lexB = StorageNameGenerator.IssueLexicalIndexName(longTableB, MySqlGrammar).Value;

        lexA.Should().StartWith("LX_");
        Encoding.UTF8.GetByteCount(lexA).Should().BeLessThanOrEqualTo(64);
        Encoding.UTF8.GetByteCount(lexB).Should().BeLessThanOrEqualTo(64);
        lexA.Should().NotBe(lexB);
    }

    private static bool Utf8Valid(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return Encoding.UTF8.GetString(bytes) == value;
    }
}
