using System.Reflection;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Aws.Shared;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Initialization;
using Koan.Data.Connector.DynamoDb.Runtime;
using Koan.Data.Core.Readiness;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// The one connection grammar every AWS entry point accepts (<c>auto</c>, a bare http(s) URL, or the shared
/// key/value form) and how DynamoDB translates it into a D9 source node: stripped route, optional <see cref="Secret"/>
/// credential, SDK default chain fallback, and timeout-bounded table lifecycle steps.
/// </summary>
public sealed class DynamoDbConnectionSpec
{
    private const string SecretValue = "0123456789ABCDEF0123456789ABCDEF01234567";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("auto")]
    [InlineData("AUTO")]
    public void Automatic_values_parse_to_nothing_configured(string? value)
    {
        var connection = AwsRoute.Parse(value);

        connection.IsAutomatic.Should().BeTrue();
        connection.HasCredentials.Should().BeFalse();
    }

    [Fact]
    public void The_shared_emulator_form_parses_every_key()
    {
        var connection = AwsRoute.Parse(
            $"Endpoint=https://127.0.0.1:54321;AccessKey=EMULATOR0123456789AB;SecretKey={SecretValue};Region=us-east-1;CaCertificatePath=C:\\temp\\ca.pem");

        connection.Endpoint.Should().Be("https://127.0.0.1:54321");
        connection.AccessKey.Should().Be("EMULATOR0123456789AB");
        connection.SecretKey.Should().Be(SecretValue);
        connection.Region.Should().Be("us-east-1");
        connection.CaCertificatePath.Should().Be("C:\\temp\\ca.pem");
        connection.HasCredentials.Should().BeTrue();
    }

    [Fact]
    public void Keys_are_case_insensitive_and_a_subset_is_legal()
    {
        var connection = AwsRoute.Parse("region=eu-west-1");

        connection.Region.Should().Be("eu-west-1");
        connection.Endpoint.Should().BeNull();
        connection.HasCredentials.Should().BeFalse();
        connection.Placement.Should().Be("aws:eu-west-1");
    }

    [Fact]
    public void A_secret_containing_equals_signs_survives()
    {
        var connection = AwsRoute.Parse("Endpoint=https://localhost:9297;AccessKey=AKIA;SecretKey=abc/def+gh==");

        connection.SecretKey.Should().Be("abc/def+gh==");
    }

    [Fact]
    public void A_bare_url_is_an_endpoint_only()
    {
        var connection = AwsRoute.Parse("https://dynamodb.eu-west-1.amazonaws.com/");

        connection.Endpoint.Should().Be("https://dynamodb.eu-west-1.amazonaws.com");
        connection.HasCredentials.Should().BeFalse();
        connection.Region.Should().BeNull();
    }

    [Fact]
    public void Unknown_keys_reject_correctively_without_echoing_values()
    {
        var act = () => AwsRoute.Parse($"Endpoint=https://127.0.0.1:1;Password={SecretValue}");

        act.Should().Throw<ArgumentException>()
            .WithMessage("*'Password'*")
            .Which.Message.Should().NotContain(SecretValue);
    }

    [Fact]
    public void Half_a_key_pair_rejects()
    {
        var act = () => AwsRoute.Parse("Endpoint=https://127.0.0.1:1;AccessKey=EMULATOR0123456789AB");

        act.Should().Throw<ArgumentException>().WithMessage("*AccessKey and SecretKey*");
    }

    [Fact]
    public void A_non_http_endpoint_rejects()
    {
        var act = () => AwsRoute.Parse("Endpoint=ftp://127.0.0.1:1");

        act.Should().Throw<ArgumentException>().WithMessage("*absolute http(s) URL*");
    }

    [Fact]
    public void Text_outside_the_grammar_rejects()
    {
        var act = () => AwsRoute.Parse("not-a-uri");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_connection_completes_from_its_fallback_and_keys_travel_as_a_pair()
    {
        var source = AwsRoute.Parse("Endpoint=https://127.0.0.1:2");
        var typed = AwsRoute.Create(null, "TYPEDKEY", SecretValue, "us-west-2", "/ca.pem");

        var merged = source.Over(typed);

        merged.Endpoint.Should().Be("https://127.0.0.1:2");
        merged.AccessKey.Should().Be("TYPEDKEY");
        merged.SecretKey.Should().Be(SecretValue);
        merged.Region.Should().Be("us-west-2");
        merged.CaCertificatePath.Should().Be("/ca.pem");

        var own = AwsRoute.Parse($"Endpoint=https://127.0.0.1:2;AccessKey=OWN;SecretKey=OWNSECRET").Over(typed);
        own.AccessKey.Should().Be("OWN");
        own.SecretKey.Should().Be("OWNSECRET");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_typed_endpoint_is_not_configured(string endpoint)
    {
        var connection = AwsRoute.Create(endpoint, null, null, null, null);

        connection.Endpoint.Should().BeNull();
        connection.IsAutomatic.Should().BeTrue();
    }

    [Fact]
    public void Text_forms_never_carry_a_secret()
    {
        var connection = AwsRoute.Parse($"Endpoint=https://127.0.0.1:3;AccessKey=EMULATORKEY;SecretKey={SecretValue}");

        connection.ToString().Should().NotContain(SecretValue).And.NotContain("EMULATORKEY");
        connection.Placement.Should().Be("https://127.0.0.1:3");
    }

    [Fact]
    public void Source_node_strips_credentials_into_secret_and_exposes_redacted_placement()
    {
        var services = BuildServices(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = Constants.Provider,
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Endpoint=https://127.0.0.1:9297;AccessKey=AKIA_NODE;SecretKey={SecretValue};Region=us-east-1"
        });
        using (services)
        {
            var registry = services.GetRequiredService<DataSourceRegistry>();
            var nodes = services.GetRequiredService<DataSourceNodes>();
            var node = nodes.Source(registry.GetPlan(Constants.DefaultSource, Constants.Provider));

            node.Route.Should().Be("https://127.0.0.1:9297");
            node.Route.Should().NotContain(SecretValue).And.NotContain("AKIA_NODE");
            (node.Credential == new Secret(SecretValue)).Should().BeTrue();
            node.Capabilities.Get<IAdapterProbe>().Should().NotBeNull();
        }
    }

    [Fact]
    public void Malformed_connection_string_declares_misconfigured_node_without_leaking_secrets()
    {
        var services = BuildServices(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = Constants.Provider,
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Endpoint=https://127.0.0.1:1;Password={SecretValue}"
        });
        using (services)
        {
            var registry = services.GetRequiredService<DataSourceRegistry>();
            var nodes = services.GetRequiredService<DataSourceNodes>();
            var node = nodes.Source(registry.GetPlan(Constants.DefaultSource, Constants.Provider));

            node.Route.Should().BeNull();
            node.Declaration.Steps.Should().ContainSingle(step => step.Tier == InitializationTier.Validate);
        }
    }

    [Fact]
    public void Automatic_route_with_discovery_off_reports_sdk_default_chain()
    {
        var services = BuildServices(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = Constants.Provider,
            ["Koan:Data:DynamoDb:DiscoverEmulator"] = "false"
        });
        using (services)
        {
            var registry = services.GetRequiredService<DataSourceRegistry>();
            var nodes = services.GetRequiredService<DataSourceNodes>();
            var node = nodes.Source(registry.GetPlan(Constants.DefaultSource, Constants.Provider));

            node.Route.Should().Be("aws:sdk-default-chain");
            node.Credential.Should().BeNull();
        }
    }

    [Fact]
    public async Task Table_wait_past_node_timeout_reports_could_not_on_host_clock()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var client = DispatchProxy.Create<IAmazonDynamoDB, CreatingDynamoProxy>();
        var steps = DynamoDbTables.Lifecycle(() => client, "koan_test_creating", time);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1), time);

        var running = steps.Provision!(null!, timeout.Token).AsTask();
        time.Advance(TimeSpan.FromSeconds(2));
        var verdict = await running;

        verdict.State.Should().Be(NodeState.Unavailable);
        verdict.Reason.Should().Be(AdapterReason.Unreachable);
        verdict.Message.Should().Contain("did not become ACTIVE");
        verdict.RetryLater.Should().BeTrue();
    }

    private static ServiceProvider BuildServices(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddKoanDataCore();
        return services.BuildServiceProvider();
    }

    private class CreatingDynamoProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAmazonDynamoDB.DescribeTableAsync))
            {
                return Task.FromResult(new DescribeTableResponse
                {
                    Table = new TableDescription { TableStatus = TableStatus.CREATING }
                });
            }

            if (targetMethod?.Name == nameof(IAmazonDynamoDB.CreateTableAsync))
                return Task.FromResult(new CreateTableResponse());

            throw new NotSupportedException(targetMethod?.Name);
        }
    }
}
