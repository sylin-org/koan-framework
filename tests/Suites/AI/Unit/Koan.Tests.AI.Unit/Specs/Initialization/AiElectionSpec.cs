using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Cli;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Routing;
using Koan.AI.Testing;
using Koan.Core.Diagnostics;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Initialization;

/// <summary>
/// Ai§7: per verb, configuration names the source by <c>Koan:Providers:Ai.&lt;Verb&gt;</c>, else
/// <c>Koan:Providers:Ai</c>; with nothing configured a signed-in subscription CLI is preferred, then priority. Facts
/// name the winner and the reason, the winner's node is required, and a configured source that is unknown or lacks the
/// verb refuses that verb: the host starts, the fact is rejected with a correction, and a call to the verb fails with
/// the same words. A key that names no verb, and a removed key, are refused facts that elect nothing.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiElectionSpec : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "koan-election-" + Guid.NewGuid().ToString("N"));

    public AiElectionSpec()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Executable, "not-a-real-cli"u8.ToArray());
        File.WriteAllText(AuthFile, "{}");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The stub CLI's executable, which resolves, and its sign-in file.
    private string Executable => Path.Combine(_directory, OperatingSystem.IsWindows() ? "stub-cli.exe" : "stub-cli");
    private string AuthFile => Path.Combine(_directory, "stub-auth.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task With_nothing_configured_a_signed_in_cli_beats_a_higher_priority_cloud_source()
    {
        await using var host = await Start(signedIn: true);

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cli'");
        chat.ReasonCode.Should().Be("signed-in-cli");
        var source = AiSourceSlot.Of(host.GetRequiredService<AdapterGraph>(), "stub-cli")!;
        host.GetRequiredService<AiElection>().For(AiVerb.Chat).Source.Should().Be("stub-cli");
        source.Node.Required.Should().BeTrue();
        Elected(host, "embed").Summary.Should().Contain("'stub-cloud'", "only the cloud source embeds");
    }

    [Fact]
    public async Task A_cli_that_is_not_signed_in_is_not_usable_and_priority_decides_saying_why()
    {
        await using var host = await Start(signedIn: false);

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cloud'").And.Contain("stub-cli: ").And.Contain("not signed in");
        chat.ReasonCode.Should().Be("priority");
    }

    [Fact]
    public async Task Configuration_names_the_source_over_every_other_rule()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.Chat", "stub-cloud"));

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cloud'").And.Contain("Koan:Providers:Ai.Chat");
        chat.ReasonCode.Should().Be("configured");
    }

    [Fact]
    public async Task A_verb_key_matches_its_verb_name_case_insensitively()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.chat", "stub-cloud"));

        Elected(host, "chat").Summary.Should().Contain("'stub-cloud'");
    }

    [Fact]
    public async Task A_key_that_names_no_verb_is_refused_and_the_other_verbs_are_unaffected()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.Bogus", "stub-cloud"));

        var bogus = Fact(host, "ai.elected.bogus");
        bogus.State.Should().Be(KoanFactState.Rejected);
        bogus.Correction.Should().StartWith("'Bogus' is not an AI verb; use one of: Chat, Embed,");
        Elected(host, "chat").ReasonCode.Should().Be("signed-in-cli");
        Elected(host, "embed").Summary.Should().Contain("'stub-cloud'");
    }

    [Fact]
    public async Task A_chat_family_name_is_not_a_verb_and_no_longer_names_the_chat_source()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.Understand", "stub-cloud"));

        Fact(host, "ai.elected.understand").State.Should().Be(KoanFactState.Rejected);
        Elected(host, "chat").Summary.Should().Contain("'stub-cli'");
    }

    [Theory]
    [InlineData("Koan:Ai:Provider", "Koan:Providers:Ai = stub-cloud")]
    [InlineData("Koan:Ai:Providers:Chat", "Koan:Providers:Ai.Chat = stub-cloud")]
    [InlineData("Koan:Ai:Chat:Source", "Koan:Providers:Ai.Chat = stub-cloud")]
    [InlineData("Koan:Providers:Ai:Chat", "Koan:Providers:Ai.Chat = stub-cloud")]
    public async Task A_removed_key_is_refused_with_the_key_that_replaced_it_and_elects_nothing(string key, string replacement)
    {
        await using var host = await Start(signedIn: true, (key, "stub-cloud"));

        var refused = host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == "ai.configuration.refused" && fact.Subject == key).Subject;
        refused.State.Should().Be(KoanFactState.Rejected);
        refused.Correction.Should().Contain($"Set {replacement} instead");
        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'stub-cli'");
        chat.ReasonCode.Should().Be("signed-in-cli");
    }

    [Fact]
    public async Task AddInMemoryAi_elects_the_double_through_configuration()
    {
        await using var host = await KoanTestHost.Start(services => services.AddInMemoryAi(), MissingClis, ct: Ct);

        var chat = Elected(host, "chat");
        chat.Summary.Should().Contain("'inmemory-ai'").And.Contain("Koan:Providers:Ai");
        chat.ReasonCode.Should().Be("configured");
    }

    [Fact]
    public async Task A_source_the_test_configures_wins_over_AddInMemoryAi()
    {
        await using var host = await KoanTestHost.Start(
            services =>
            {
                services.AddInMemoryAi();
                services.AddAiProvider(_ => new StubCloud());
            },
            builder =>
            {
                MissingClis(builder);
                builder.WithSetting("Koan:Providers:Ai.Chat", "stub-cloud");
            },
            ct: Ct);

        Elected(host, "chat").Summary.Should().Contain("'stub-cloud'");
        Elected(host, "embed").Summary.Should().Contain("'inmemory-ai'");
    }

    [Fact]
    public async Task An_unknown_configured_source_refuses_its_verb_and_the_host_starts_with_the_others_elected()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.Chat", "nowhere"));

        var chat = Elected(host, "chat");
        chat.State.Should().Be(KoanFactState.Rejected);
        chat.Summary.Should().Contain("nowhere");
        chat.Correction.Should().Contain("stub-cli").And.Contain("stub-cloud");
        host.GetRequiredService<AiElection>().For(AiVerb.Chat).Source.Should().BeNull();
        Elected(host, "embed").Summary.Should().Contain("'stub-cloud'");

        var chatCall = () => Ai.Chat("hello", Ct);
        (await chatCall.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Contain("nowhere").And.Contain("stub-cloud");
    }

    [Fact]
    public async Task A_configured_source_without_the_verb_refuses_that_verb_with_one_that_has_it_and_the_host_starts()
    {
        await using var host = await Start(signedIn: true, ("Koan:Providers:Ai.Embed", "stub-cli"));

        var embed = Elected(host, "embed");
        embed.State.Should().Be(KoanFactState.Rejected);
        embed.Summary.Should().Contain("'stub-cli', which does not support capability 'Embed'");
        embed.Correction.Should().Contain("stub-cloud");
        Elected(host, "chat").Summary.Should().Contain("'stub-cli'");

        var embedCall = () => Ai.Embed("hello", Ct);
        (await embedCall.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Contain("'stub-cli', which does not support capability 'Embed'");
    }

    [Fact]
    public async Task Two_adapters_claiming_one_name_start_the_host_and_the_node_says_why()
    {
        await using var host = await KoanTestHost.Start(
            services =>
            {
                services.AddAiProvider(_ => new StubCloud());
                services.AddAiProvider(_ => new StubCloudTwin());
            },
            MissingClis,
            ct: Ct);

        var node = AiSourceSlot.Of(host.GetRequiredService<AdapterGraph>(), "stub-cloud")!.Node;
        var ready = () => node.Ready(Ct).AsTask();
        await ready.Should().ThrowAsync<Exception>();
        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Message.Should().Contain("Two AI adapters claim the provider name 'stub-cloud'");
        node.Status.Correction.Should().Be("Give each adapter its own provider name.");
    }

    private static KoanFact Elected(KoanTestHost host, string verb)
        => host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == $"ai.elected.{verb}" && fact.Kind == KoanFactKind.Election).Subject;

    private static KoanFact Fact(KoanTestHost host, string code)
        => host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts.Should().ContainSingle(fact => fact.Code == code).Subject;

    // The vendor CLIs this project references must not be found, whatever this machine has installed.
    private static void MissingClis(KoanIntegrationHost.Builder host)
    {
        foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAiCli:Executable", "Koan:Ai:GeminiCli:Executable", "Koan:Ai:Agy:Executable" })
            host.WithSetting(key, "koan-spec-missing-cli");
    }

    private Task<KoanTestHost> Start(bool signedIn, params (string Key, string Value)[] settings)
    {
        var cli = new StubCli(Executable, signedIn ? AuthFile : Path.Combine(_directory, "signed-out.json"));
        return KoanTestHost.Start(
            services =>
            {
                services.AddAiProvider(_ => cli);
                services.AddAiProvider(_ => new StubCloud());
            },
            host =>
            {
                MissingClis(host);
                foreach (var (key, value) in settings) host.WithSetting(key, value);
            },
            ct: Ct);
    }

    /// <summary>A CLI on the sub-layer: its executable resolves, and it is signed in when its auth file exists. Its
    /// version answers from a scripted runner, so nothing runs.</summary>
    private sealed class StubCli(string executable, string authFile)
        : CliAdapterBase(new ScriptedCliRunner(new CliScript(0, "1.0.0 (stub)")))
    {
        public override string Id => "stub-cli";
        public override string Name => "Stub CLI";
        public override AiProfile Ai { get; } = new() { Transport = AiTransport.Subscription, Priority = 1, Routes = [executable] };
        protected override CliProfile Cli { get; } = new() { AuthFiles = [authFile] };

        protected override Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct)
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

    private sealed class StubCloudTwin : IChat
    {
        public string Id => "stub-cloud";
        public string Name => "Stub Cloud Twin";
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Cloud, Priority = 90 };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
