using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Initialization;

/// <summary>
/// Ai§7: per verb, configuration names the source; with nothing configured a signed-in subscription CLI is preferred,
/// then priority. Facts name the winner and the reason, the winner's node is required, and a configured source that
/// is unknown or lacks the verb is refused at startup with a corrective.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiElectionSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task With_nothing_configured_a_signed_in_cli_beats_a_higher_priority_cloud_source()
    {
        await using var host = await Start(signedIn: true);

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cli'");
        chat.ReasonCode.Should().Be("signed-in-cli");
        var source = AiSourceSlot.Of(host.GetRequiredService<AdapterGraph>(), "stub-cli")!;
        source.Elected.Should().Contain(AiVerb.Chat);
        source.Node.Required.Should().BeTrue();
        Elected(host, "embed").Summary.Should().Contain("'stub-cloud'", "only the cloud source embeds");
    }

    [Fact]
    public async Task A_cli_that_is_not_signed_in_is_not_usable_and_priority_decides()
    {
        await using var host = await Start(signedIn: false);

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cloud'");
        chat.ReasonCode.Should().Be("priority");
    }

    [Fact]
    public async Task Configuration_names_the_source_over_every_other_rule()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.Chat", "stub-cloud"));

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cloud'");
        chat.ReasonCode.Should().Be("configured");
    }

    [Fact]
    public async Task An_unknown_configured_source_is_refused_with_the_known_sources()
    {
        var start = () => Start(signedIn: true, ("Koan:Providers:Ai", "nowhere"));

        (await start.Should().ThrowAsync<Exception>()).Which.ToString()
            .Should().Contain("nowhere").And.Contain("stub-cli").And.Contain("stub-cloud");
    }

    [Fact]
    public async Task A_configured_source_without_the_verb_is_refused_with_one_that_has_it()
    {
        var start = () => Start(signedIn: true, ("Koan:Providers:Ai.Embed", "stub-cli"));

        (await start.Should().ThrowAsync<Exception>()).Which.ToString()
            .Should().Contain("'stub-cli', which does not support capability 'Embed'").And.Contain("stub-cloud");
    }

    private static KoanFact Elected(KoanTestHost host, string verb)
        => host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == $"ai.elected.{verb}" && fact.Kind == KoanFactKind.Election).Subject;

    private static Task<KoanTestHost> Start(bool signedIn, params (string Key, string Value)[] settings)
        => KoanTestHost.Start(
            services =>
            {
                services.AddAiProvider(_ => new StubCli(signedIn));
                services.AddAiProvider(_ => new StubCloud());
            },
            host =>
            {
                // The vendor CLIs this project references must not be found, whatever this machine has installed.
                foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAI:CliExecutable", "Koan:Ai:Gemini:CliExecutable" })
                    host.WithSetting(key, "koan-spec-missing-cli");
                foreach (var (key, value) in settings) host.WithSetting(key, value);
            },
            Ct);

    private sealed class StubCli(bool signedIn) : IChat, IAdapterProbe
    {
        public string Id => "stub-cli";
        public string Name => "Stub CLI";
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Subscription, Priority = 1, Route = "stub" };

        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
            => ValueTask.FromResult(signedIn
                ? ProbeResult.Reached("signed in")
                : ProbeResult.Failed(AdapterReason.Unauthenticated, "not signed in", "sign in to the stub"));

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class StubCloud : IChat, IEmbed
    {
        public string Id => "stub-cloud";
        public string Name => "Stub Cloud";
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Cloud, Priority = 100 };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
