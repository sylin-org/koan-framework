using Amazon.DynamoDBv2.Model;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// Docker-free unit cells for the parts of the adapter that are pure: table-name legality and injectivity,
/// the store's batch bounds (25 writes / 100 keys) asserted rather than assumed, last-write-wins
/// de-duplication (DynamoDB rejects a duplicate key inside one batch), bounded backoff, and the write fence.
/// </summary>
public sealed class DynamoDbBatchAndNamingUnitSpec
{
    [Fact]
    public void TableFor_is_injective_and_always_produces_legal_bounded_names()
    {
        var boundaryA = DynamoDbTableNaming.TableFor("orders_v1", "acme");
        var boundaryB = DynamoDbTableNaming.TableFor("v1", "acme_orders");
        boundaryA.Should().NotBe(boundaryB);

        var hashSep = DynamoDbTableNaming.TableFor("orders#tenant_a", "koan");
        var dotSep = DynamoDbTableNaming.TableFor("orders.tenant_a", "koan");
        var underscoreSep = DynamoDbTableNaming.TableFor("orders_tenant_a", "koan");
        new[] { hashSep, dotSep, underscoreSep }.Should().OnlyHaveUniqueItems();

        var pascal = DynamoDbTableNaming.TableFor("Order", "koan");
        var lower = DynamoDbTableNaming.TableFor("order", "koan");
        pascal.Should().NotBe(lower);

        var unicode = DynamoDbTableNaming.TableFor("café", "koan");
        var ascii = DynamoDbTableNaming.TableFor("cafe", "koan");
        unicode.Should().NotBe(ascii);

        var empty = DynamoDbTableNaming.TableFor("", "");
        var onlyIllegal = DynamoDbTableNaming.TableFor("###", "$$$");
        var longA = DynamoDbTableNaming.TableFor(new string('c', 400) + "a", new string('p', 400));
        var longB = DynamoDbTableNaming.TableFor(new string('c', 400) + "b", new string('p', 400));
        longA.Should().NotBe(longB);

        foreach (var name in new[] { boundaryA, boundaryB, hashSep, dotSep, underscoreSep, pascal, lower, unicode, ascii, empty, onlyIllegal, longA, longB })
        {
            DynamoDbTableNaming.IsLegal(name).Should().BeTrue($"'{name}' must match DynamoDB's table grammar");
            name.Length.Should().BeInRange(Constants.Storage.MinimumTableName, Constants.Storage.MaximumTableName);
        }
    }

    [Fact]
    public void TableFor_keeps_a_readable_stem()
    {
        DynamoDbTableNaming.TableFor("Todo", "koan").Should().StartWith("koan_Todo_");
    }

    [Fact]
    public void Chunks_respect_and_assert_the_store_bounds()
    {
        var items = Enumerable.Range(0, 51).ToArray();

        var chunks = DynamoDbBatching.Chunk(items, Constants.Limits.BatchWriteItems, Constants.Limits.BatchWriteItems).ToArray();

        chunks.Select(static chunk => chunk.Length).Should().Equal(25, 25, 1);
        var oversize = () => DynamoDbBatching.Chunk(items, Constants.Limits.BatchWriteItems + 1, Constants.Limits.BatchWriteItems);
        oversize.Should().Throw<ArgumentOutOfRangeException>();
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
    public void The_fence_matches_exactly_the_state_that_was_read()
    {
        var absent = DynamoDbItems.Fence(null);
        absent.Expression.Should().Be("attribute_not_exists(#id)");
        absent.Values.Should().BeNull();

        var fenced = DynamoDbItems.Fence(new Dictionary<string, AttributeValue>
        {
            ["id"] = new() { S = "k" },
            ["rev"] = new() { S = "r1" }
        });
        fenced.Expression.Should().Be("#rev = :rev");
        fenced.Values![":rev"].S.Should().Be("r1");

        var foreign = DynamoDbItems.Fence(new Dictionary<string, AttributeValue> { ["id"] = new() { S = "k" } });
        foreign.Expression.Should().Contain("attribute_not_exists(#rev)");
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
