using Koan.Aws.Shared;
using Koan.Core;
using Koan.Core.Security;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Initialization;
using Koan.Data.Connector.DynamoDb.Runtime;
using Koan.Data.Core.Readiness;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// AWS Emulator adoption, decided without Docker over fabricated emulator files (the layout STOR-0013
/// documents: <c>&lt;root&gt;/&lt;port&gt;/config</c>, <c>emulator_credentials</c>, <c>ca.pem</c>). It is a
/// <c>KoanMagic</c>: adopted in Development, refused in Production without consent, skipped whenever the
/// operator already said where AWS is (configuration, or any explicit <c>AWS_*</c> variable), and reported
/// with endpoint and port only.
/// </summary>
public sealed class DynamoDbEmulatorAdoptionSpec : IDisposable
{
    private const int Port = 49297;
    private const string AccessKey = "EMULATOR0123456789AB";
    private const string SecretKey = "0123456789ABCDEF0123456789ABCDEF01234567";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-dynamodb-emulator-" + Guid.NewGuid().ToString("N"));

    public DynamoDbEmulatorAdoptionSpec()
    {
        var directory = Path.Combine(_root, Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "config"),
            "[default]\nregion = us-east-1\nendpoint_url = https://0.0.0.0:49297\nca_bundle = /home/emulator/.aws/emulator/49297/ca.pem\ns3 =\n  signature_version = s3v4\n");
        File.WriteAllText(Path.Combine(directory, "emulator_credentials"),
            $"[default]\naws_access_key_id = {AccessKey}\naws_secret_access_key = {SecretKey}\n");
        File.WriteAllText(Path.Combine(directory, "ca.pem"), "-----BEGIN CERTIFICATE-----\n-----END CERTIFICATE-----\n");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string? NoAwsEnvironment(string _) => null;

    private static Func<KoanMagic, bool> GateFor(string environmentName)
    {
        var environment = new TestHostEnvironment(environmentName);
        return magic => KoanEnv.Gate.Evaluate(magic, environment) != MagicVerdict.Refused;
    }

    private DynamoDbOptions Options(Action<DynamoDbOptions>? configure = null)
    {
        var options = new DynamoDbOptions { EmulatorDirectory = _root };
        configure?.Invoke(options);
        return options;
    }

    [Fact]
    public void Development_adopts_the_running_emulator_on_loopback_with_its_keys()
    {
        var decision = DynamoDbEmulatorAdoption.Decide(Options(), NoAwsEnvironment, GateFor(Environments.Development));

        decision.Outcome.Should().Be(Constants.EmulatorOutcomes.Adopted);
        decision.Endpoint.Should().NotBeNull();
        decision.Endpoint!.EndpointUrl.Should().Be(new Uri($"https://127.0.0.1:{Port}"));
        decision.Endpoint.AccessKey.Should().Be(AccessKey);
        decision.Endpoint.SecretKey.Should().Be(SecretKey);
        decision.Endpoint.Region.Should().Be("us-east-1");
        decision.Endpoint.CaCertificatePath.Should().Be(Path.Combine(_root, Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "ca.pem"));
    }

    [Fact]
    public void The_reported_form_carries_endpoint_and_port_but_never_a_key()
    {
        var decision = DynamoDbEmulatorAdoption.Decide(Options(), NoAwsEnvironment, GateFor(Environments.Development));

        foreach (var text in new[] { decision.Describe(), decision.ToString() })
        {
            text.Should().Contain($"127.0.0.1:{Port}");
            text.Should().NotContain(AccessKey).And.NotContain(SecretKey);
        }
    }

    [Fact]
    public void Production_refuses_without_consent_and_adopts_with_it()
    {
        DynamoDbEmulatorAdoption.Decide(Options(), NoAwsEnvironment, GateFor(Environments.Production))
            .Outcome.Should().Be(Constants.EmulatorOutcomes.RefusedInProduction);

        DynamoDbEmulatorAdoption.Decide(
                Options(options => options.AllowEmulatorDiscoveryInProduction = true),
                NoAwsEnvironment,
                GateFor(Environments.Production))
            .Outcome.Should().Be(Constants.EmulatorOutcomes.Adopted);
    }

    [Theory]
    [InlineData("AWS_PROFILE")]
    [InlineData("AWS_ACCESS_KEY_ID")]
    [InlineData("AWS_ENDPOINT_URL_DYNAMODB")]
    public void An_explicit_aws_variable_forbids_discovery(string variable)
    {
        var gateAsked = false;
        var decision = DynamoDbEmulatorAdoption.Decide(
            Options(),
            name => name == variable ? "set" : null,
            _ => gateAsked = true);

        decision.Outcome.Should().Be(Constants.EmulatorOutcomes.ExplicitAwsEnvironment);
        decision.Detail.Should().Be(variable);
        decision.Endpoint.Should().BeNull();
        gateAsked.Should().BeFalse("the operator already answered; the convenience is never even considered");
    }

    [Fact]
    public void Configuration_wins_before_the_gate_is_consulted()
    {
        var gateAsked = false;
        foreach (var configured in new Action<DynamoDbOptions>[]
                 {
                     options => options.ConnectionString = "Region=eu-west-1",
                     options => options.Endpoint = "https://127.0.0.1:1",
                     options => options.Region = "eu-west-1",
                     options => options.CaCertificatePath = "/etc/ssl/private-root.pem",
                 })
        {
            DynamoDbEmulatorAdoption.Decide(Options(configured), NoAwsEnvironment, _ => gateAsked = true)
                .Outcome.Should().Be(Constants.EmulatorOutcomes.Configured);
        }

        gateAsked.Should().BeFalse();
    }

    [Fact]
    public void Adoption_and_route_resolution_share_one_meaning_of_configured()
    {
        // Every typed value the factory treats as configured must also stop adoption, and a blank one neither.
        var typed = new Action<DynamoDbOptions>[]
        {
            options => options.Endpoint = "https://127.0.0.1:1",
            options => options.Region = "eu-west-1",
            options => options.CaCertificatePath = "/etc/ssl/private-root.pem",
            options => { options.AccessKey = "A"; options.SecretKey = "B"; },
            options => { options.Endpoint = "   "; options.Region = ""; options.CaCertificatePath = " "; },
        };

        foreach (var configure in typed)
        {
            var options = Options(configure);
            var factorySaysConfigured = !AwsRoute.Create(
                options.Endpoint, options.AccessKey, options.SecretKey, options.Region, options.CaCertificatePath).IsAutomatic;
            var adoptionSaysConfigured = DynamoDbEmulatorAdoption.Decide(options, NoAwsEnvironment, GateFor(Environments.Development))
                .Outcome == Constants.EmulatorOutcomes.Configured;

            adoptionSaysConfigured.Should().Be(factorySaysConfigured);
        }
    }

    [Fact]
    public void A_blank_typed_endpoint_is_unconfigured_and_the_route_adopts_the_emulator()
    {
        var factory = BuildFactory(_root, out var provider, ("Koan:Data:DynamoDb:Endpoint", "   "));
        using (provider)
        {
            var route = factory.ResolveRoute(provider, Constants.DefaultSource);

            route.Origin.Should().Be(Constants.Origins.AwsEmulator);
            route.Connection.Endpoint.Should().Be($"https://127.0.0.1:{Port}");
        }
    }

    [Fact]
    public void An_emulator_without_its_key_pair_is_not_adopted()
    {
        File.Delete(Path.Combine(_root, Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "emulator_credentials"));

        var decision = DynamoDbEmulatorAdoption.Decide(Options(), NoAwsEnvironment, GateFor(Environments.Development));

        decision.Outcome.Should().Be(Constants.EmulatorOutcomes.IncompleteCredentials);
        decision.Endpoint.Should().BeNull();
        decision.Describe().Should().Contain($"127.0.0.1:{Port}");
    }

    [Fact]
    public void Several_running_emulators_adopt_the_lowest_port_and_say_so()
    {
        var higher = Path.Combine(_root, (Port + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(higher);
        File.WriteAllText(Path.Combine(higher, "config"), "[default]\nregion = us-east-1\n");
        File.WriteAllText(Path.Combine(higher, "emulator_credentials"),
            $"[default]\naws_access_key_id = {AccessKey}\naws_secret_access_key = {SecretKey}\n");

        var decision = DynamoDbEmulatorAdoption.Decide(Options(), NoAwsEnvironment, GateFor(Environments.Development));

        decision.Outcome.Should().Be(Constants.EmulatorOutcomes.Adopted);
        decision.Endpoint!.Port.Should().Be(Port);
        decision.Detail.Should().Be(string.Format(
            System.Globalization.CultureInfo.InvariantCulture, Constants.EmulatorOutcomes.LowestOfFormat, 2));
        decision.Describe().Should().Contain($"127.0.0.1:{Port}").And.Contain(decision.Detail);
        decision.Describe().Should().NotContain(AccessKey).And.NotContain(SecretKey);
    }

    [Fact]
    public void Discovery_can_be_switched_off()
    {
        DynamoDbEmulatorAdoption.Decide(
                Options(options => options.DiscoverEmulator = false),
                NoAwsEnvironment,
                GateFor(Environments.Development))
            .Outcome.Should().Be(Constants.EmulatorOutcomes.Disabled);
    }

    [Fact]
    public void No_running_emulator_is_reported_as_none()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);

        var decision = DynamoDbEmulatorAdoption.Decide(
            Options(options => options.EmulatorDirectory = empty),
            NoAwsEnvironment,
            GateFor(Environments.Development));

        decision.Outcome.Should().Be(Constants.EmulatorOutcomes.NotFound);
        decision.Endpoint.Should().BeNull();
    }

    [Fact]
    public void An_unconfigured_route_resolves_to_the_adopted_emulator()
    {
        var factory = BuildFactory(_root, out var provider);
        using (provider)
        {
            var route = factory.ResolveRoute(provider, Constants.DefaultSource);

            route.Origin.Should().Be(Constants.Origins.AwsEmulator);
            route.Connection.Endpoint.Should().Be($"https://127.0.0.1:{Port}");
            route.Connection.HasCredentials.Should().BeTrue();
            route.Connection.Region.Should().Be("us-east-1");
            route.TablePrefix.Should().Be(Constants.DefaultTablePrefix);

            var nodes = provider.GetRequiredService<DataSourceNodes>();
            var registry = provider.GetRequiredService<DataSourceRegistry>();
            var node = nodes.Source(registry.GetPlan(Constants.DefaultSource, Constants.Provider));
            node.Route.Should().Be($"https://127.0.0.1:{Port}");
            (node.Credential == new Secret(SecretKey)).Should().BeTrue();
            node.Declaration.Route.Should().NotContain(AccessKey).And.NotContain(SecretKey);
        }
    }

    [Fact]
    public void Without_an_emulator_an_unconfigured_route_falls_back_to_the_sdk_chain()
    {
        var empty = Path.Combine(_root, "none");
        Directory.CreateDirectory(empty);
        var factory = BuildFactory(empty, out var provider);
        using (provider)
        {
            var route = factory.ResolveRoute(provider, Constants.DefaultSource);

            route.Origin.Should().Be(Constants.Origins.SdkDefaultChain);
            route.Connection.IsAutomatic.Should().BeTrue();
        }
    }

    private static DynamoDbAdapterFactory BuildFactory(
        string root, out ServiceProvider provider, params (string Key, string Value)[] extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "dynamodb",
            ["Koan:Data:DynamoDb:EmulatorDirectory"] = root
        };
        foreach (var (key, value) in extra) settings[key] = value;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddKoanDataCore();
        // The machine running the spec may carry AWS_* variables; the decision under test reads none of them.
        services.Replace(ServiceDescriptor.Singleton(serviceProvider => new DynamoDbEmulatorAdoption(
            serviceProvider.GetRequiredService<IOptions<DynamoDbOptions>>().Value,
            NullLogger.Instance,
            new TestHostEnvironment(Environments.Development),
            NoAwsEnvironment)));
        provider = services.BuildServiceProvider();
        return provider.GetRequiredService<DynamoDbAdapterFactory>();
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Koan.Data.Connector.DynamoDb.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
