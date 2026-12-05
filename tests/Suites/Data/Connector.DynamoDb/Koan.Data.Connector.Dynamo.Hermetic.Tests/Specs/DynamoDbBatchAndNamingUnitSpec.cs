using Amazon.DynamoDBv2.Model;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// Docker-free unit cells for the parts of the adapter that are pure: table-name legality and injectivity under the
/// node's grammar and shared name issuer, the store's batch bounds (25 writes / 100 keys) via <see cref="DataBatching"/>,
/// last-write-wins de-duplication, bounded backoff, revision condition expressions, and key-shape validation.
/// </summary>
public sealed class DynamoDbBatchAndNamingUnitSpec
{
    private sealed class NamedDoc : Entity;

    [Fact]
    public void TableFor_is_injective_and_always_produces_legal_bounded_names()
    {
        var grammar = new DynamoDbAdapterFactory().Names;
        var naming = new StorageNamingCapability
        {
            Style = StorageNamingStyle.EntityType,
            PartitionSeparator = Constants.Naming.PartitionSeparator,
            Partition = PartitionTokenPolicy.Default
        };

        var issuedLongA = StorageNameGenerator.Compose(typeof(NamedDoc), new string('a', 300), naming, grammar).Value;
        var issuedLongB = StorageNameGenerator.Compose(typeof(NamedDoc), new string('b', 300), naming, grammar).Value;
        issuedLongA.Should().NotBe(issuedLongB);
        System.Text.Encoding.UTF8.GetByteCount(issuedLongA).Should().BeLessThanOrEqualTo(grammar.MaxBytes!.Value);
        System.Text.Encoding.UTF8.GetByteCount(issuedLongB).Should().BeLessThanOrEqualTo(grammar.MaxBytes!.Value);

        var boundaryA = DynamoDbStore.TableName("orders_v1", "acme");
        var boundaryB = DynamoDbStore.TableName("v1", "acme_orders");
        boundaryA.Should().NotBe(boundaryB);

        var hashSep = DynamoDbStore.TableName("orders#tenant_a", "koan");
        var dotSep = DynamoDbStore.TableName("orders.tenant_a", "koan");
        var underscoreSep = DynamoDbStore.TableName("orders_tenant_a", "koan");
        new[] { hashSep, dotSep, underscoreSep }.Should().OnlyHaveUniqueItems();

        var pascal = DynamoDbStore.TableName("Order", "koan");
        var lower = DynamoDbStore.TableName("order", "koan");
        pascal.Should().NotBe(lower);

        var unicode = DynamoDbStore.TableName("café", "koan");
        var ascii = DynamoDbStore.TableName("cafe", "koan");
        unicode.Should().NotBe(ascii);

        var empty = DynamoDbStore.TableName("", "");
        var onlyIllegal = DynamoDbStore.TableName("###", "$$$");
        var longA = DynamoDbStore.TableName(issuedLongA, new string('p', 400));
        var longB = DynamoDbStore.TableName(issuedLongB, new string('p', 400));
        longA.Should().NotBe(longB);

        foreach (var name in new[] { boundaryA, boundaryB, hashSep, dotSep, underscoreSep, pascal, lower, unicode, ascii, empty, onlyIllegal, longA, longB })
        {
            DynamoDbStore.IsLegalTableName(name).Should().BeTrue($"'{name}' must match DynamoDB's table grammar");
            name.Length.Should().BeInRange(Constants.Storage.MinimumTableName, Constants.Storage.MaximumTableName);
        }
    }

    [Fact]
    public void TableFor_keeps_a_readable_stem()
    {
        DynamoDbStore.TableName("Todo", "koan").Should().StartWith("koan_Todo_");
    }

    [Fact]
    public void Chunks_respect_and_assert_the_store_bounds()
    {
        var items = Enumerable.Range(0, 51).ToArray();

        var writeChunks = DataBatching.Chunk(items, Constants.Limits.BatchWriteItems).ToArray();
        writeChunks.Select(static chunk => chunk.Length).Should().Equal(25, 25, 1);

        var readChunks = DataBatching.Chunk(Enumerable.Range(0, 105), Constants.Limits.BatchGetKeys).ToArray();
        readChunks.Select(static chunk => chunk.Length).Should().Equal(100, 5);

        Constants.Limits.BatchWriteItems.Should().Be(25);
        Constants.Limits.BatchGetKeys.Should().Be(100);
    }

    [Fact]
    public void Duplicate_keys_collapse_to_the_last_write()
    {
        var writes = new[] { ("a", 1), ("b", 1), ("a", 2), ("c", 1), ("b", 2) };

        var unique = DynamoDbBatching.LastWins(writes, static write => write.Item1);

        unique.Should().Equal(("a", 2), ("c", 1), ("b", 2));
        DynamoDbBatching.LastWins(new[] { ("x", 1) }, static write => write.Item1).Should().ContainSingle();
    }

    [Fact]
    public void Backoff_grows_and_is_bounded()
    {
        DynamoDbBatching.Backoff(0).Should().Be(Constants.Limits.BatchRetryBaseDelay);
        DynamoDbBatching.Backoff(1).Should().BeGreaterThan(DynamoDbBatching.Backoff(0));
        DynamoDbBatching.Backoff(64).Should().Be(Constants.Limits.BatchRetryMaximumDelay);
    }

    [Fact]
    public void Revision_conditions_match_expected_and_unrevisioned_items()
    {
        var fenced = DynamoDbItems.RevisionCondition("r1");
        fenced.Expression.Should().Be("#rev = :rev");
        fenced.Values![":rev"].S.Should().Be("r1");

        var foreign = DynamoDbItems.RevisionCondition(string.Empty);
        foreign.Expression.Should().Contain("attribute_exists(#id)").And.Contain("attribute_not_exists(#rev)");
        foreign.Values.Should().BeNull();
    }

    [Fact]
    public void An_item_without_a_document_is_refused_by_name()
    {
        var item = new Dictionary<string, AttributeValue> { ["id"] = new() { S = "external" } };

        DynamoDbItems.IdentityOf(item, "t").Should().Be("external");
        DynamoDbItems.RevisionOf(item).Should().BeNull();
        var missingKey = () => DynamoDbItems.IdentityOf(new Dictionary<string, AttributeValue>(), "t");
        missingKey.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Key_shape_validation_names_the_required_schema()
    {
        var wrong = new TableDescription
        {
            KeySchema = [new KeySchemaElement { AttributeName = "pk", KeyType = Amazon.DynamoDBv2.KeyType.HASH }],
            AttributeDefinitions = [new AttributeDefinition { AttributeName = "pk", AttributeType = Amazon.DynamoDBv2.ScalarAttributeType.S }]
        };
        var act = () => DynamoDbTables.DemandKeyShape(wrong, "t");
        act.Should().Throw<InvalidOperationException>().WithMessage("*HASH key 'id' of type S*");

        var right = new TableDescription
        {
            KeySchema = [new KeySchemaElement { AttributeName = "id", KeyType = Amazon.DynamoDBv2.KeyType.HASH }],
            AttributeDefinitions = [new AttributeDefinition { AttributeName = "id", AttributeType = Amazon.DynamoDBv2.ScalarAttributeType.S }]
        };
        var accept = () => DynamoDbTables.DemandKeyShape(right, "t");
        accept.Should().NotThrow();
    }
}
