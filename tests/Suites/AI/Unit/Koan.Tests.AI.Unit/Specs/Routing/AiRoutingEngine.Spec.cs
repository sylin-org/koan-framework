using Koan.AI.Contracts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Pipeline;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Routing;

public sealed class AiRoutingEngineSpec
{
    private static AiCategoryRouter CreateRouter(InMemoryAdapterRegistry adapters, FakeSourceRegistry sources)
        => new(adapters, sources, Options.Create(new AiOptions()));

    [Fact]
    public void ResolveChat_without_hints_selects_highest_priority_source()
    {
        var adapters = new InMemoryAdapterRegistry();
        adapters.Add(new TestAdapter("alpha"));
        adapters.Add(new TestAdapter("beta"));

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "alpha-chat" }
            }));
        sources.RegisterSource(CreateSource(
            name: "beta",
            provider: "beta",
            priority: 90,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "beta-chat" }
            }));

        var router = CreateRouter(adapters, sources);

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") }
        });

        resolution.Source.Name.Should().Be("beta");
        resolution.Adapter.Id.Should().Be("beta");
        resolution.Member.Name.Should().Be("beta::primary");
        resolution.EffectiveModel.Should().Be("beta-chat");
    }

    [Fact]
    public void ResolveChat_with_member_hint_pins_member_and_model()
    {
        var adapters = new InMemoryAdapterRegistry();
        adapters.Add(new TestAdapter("alpha"));

        var memberCapabilities = new Dictionary<string, AiCapabilityConfig>
        {
            ["Chat"] = new() { Model = "alpha-special" }
        };

        var members = new[]
        {
            CreateMember("alpha", "primary", order: 0, MemberHealthState.Healthy),
            CreateMember("alpha", "secondary", order: 1, MemberHealthState.Healthy, memberCapabilities)
        };

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "alpha-default" }
            },
            members: members));

        var router = CreateRouter(adapters, sources);

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hey") },
            Route = new AiRouteHints { AdapterId = "alpha::secondary" }
        });

        resolution.Member.Name.Should().Be("alpha::secondary");
        resolution.EffectiveModel.Should().Be("alpha-special");
    }

    [Fact]
    public void ResolveChat_with_explicit_source_and_model_preserves_both()
    {
        var router = CreateRouterWithSources(
            CreateSource(
                "alpha",
                "alpha",
                50,
                new Dictionary<string, AiCapabilityConfig>
                {
                    ["Chat"] = new() { Model = "alpha-default" }
                }),
            CreateSource(
                "beta",
                "beta",
                90,
                new Dictionary<string, AiCapabilityConfig>
                {
                    ["Chat"] = new() { Model = "beta-default" }
                }));

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "alpha" }
        });

        resolution.Source.Name.Should().Be("alpha");
        resolution.EffectiveModel.Should().Be("explicit-model");
    }

    [Fact]
    public void ResolveChat_with_explicit_member_and_model_preserves_both()
    {
        var alphaMembers = new[]
        {
            CreateMember(
                "alpha",
                "primary",
                0,
                MemberHealthState.Healthy,
                new Dictionary<string, AiCapabilityConfig>
                {
                    ["Chat"] = new() { Model = "primary-default" }
                }),
            CreateMember(
                "alpha",
                "secondary",
                1,
                MemberHealthState.Healthy,
                new Dictionary<string, AiCapabilityConfig>
                {
                    ["Chat"] = new() { Model = "secondary-default" }
                })
        };
        var router = CreateRouterWithSources(
            CreateSource("alpha", "alpha", 50, null, alphaMembers),
            CreateSource(
                "beta",
                "beta",
                90,
                new Dictionary<string, AiCapabilityConfig>
                {
                    ["Chat"] = new() { Model = "beta-default" }
                }));

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "alpha::secondary" }
        });

        resolution.Source.Name.Should().Be("alpha");
        resolution.Member.Name.Should().Be("alpha::secondary");
        resolution.EffectiveModel.Should().Be("explicit-model");
    }

    [Fact]
    public void ResolveChat_with_missing_explicit_source_and_model_lists_usable_sources()
    {
        var router = CreateRouterWithSources(
            CreateSource(
                "alpha",
                "alpha",
                50,
                new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "alpha-default" } }),
            CreateSource(
                "beta",
                "beta",
                90,
                new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "beta-default" } }));

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "missing" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Source 'missing' not found*Usable sources for capability 'Chat': beta, alpha");
    }

    [Fact]
    public void ResolveChat_with_disabled_explicit_source_and_model_lists_usable_sources()
    {
        var disabled = CreateSource(
            "alpha",
            "alpha",
            100,
            new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "alpha-default" } }) with
        {
            IsEnabled = false
        };
        var router = CreateRouterWithSources(
            disabled,
            CreateSource(
                "beta",
                "beta",
                90,
                new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "beta-default" } }));

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "alpha" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("AI source 'alpha' is disabled*Usable sources for capability 'Chat': beta");
    }

    [Fact]
    public void ResolveChat_with_incompatible_explicit_source_and_model_lists_usable_sources()
    {
        var router = CreateRouterWithSources(
            CreateSource(
                "alpha",
                "alpha",
                100,
                new Dictionary<string, AiCapabilityConfig> { ["Embedding"] = new() { Model = "alpha-embedding" } }),
            CreateSource(
                "beta",
                "beta",
                90,
                new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "beta-default" } }));

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "alpha" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Source 'alpha' does not support capability 'Chat'. Usable sources: beta");
    }

    [Fact]
    public void ResolveChat_with_model_and_no_source_retains_priority_election()
    {
        var router = CreateRouterWithSources(
            CreateSource(
                "alpha",
                "alpha",
                50,
                new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "alpha-default" } }),
            CreateSource(
                "beta",
                "beta",
                90,
                new Dictionary<string, AiCapabilityConfig> { ["Chat"] = new() { Model = "beta-default" } }));

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model"
        });

        resolution.Source.Name.Should().Be("beta");
        resolution.EffectiveModel.Should().Be("explicit-model");
    }

    [Fact]
    public void ResolveChat_skips_unhealthy_member_when_first_in_order()
    {
        var adapters = new InMemoryAdapterRegistry();
        adapters.Add(new TestAdapter("alpha"));

        var members = new[]
        {
            CreateMember("alpha", "down", order: 0, MemberHealthState.Unhealthy),
            CreateMember("alpha", "healthy", order: 1, MemberHealthState.Healthy)
        };

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "alpha-chat" }
            },
            members: members));

        var router = CreateRouter(adapters, sources);

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") }
        });

        resolution.Member.Name.Should().Be("alpha::healthy");
    }

    [Fact]
    public void ResolveEmbeddings_with_model_and_no_capability_falls_back_to_first_source()
    {
        var adapters = new InMemoryAdapterRegistry();
        adapters.Add(new TestAdapter("alpha"));
        adapters.Add(new TestAdapter("beta"));

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "beta",
            provider: "beta",
            priority: 90,
            capabilities: new Dictionary<string, AiCapabilityConfig>()));
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>()));

        var router = CreateRouter(adapters, sources);

        var resolution = router.ResolveEmbeddings(new AiEmbeddingsRequest
        {
            Model = "text-embedding-x",
            Input = new List<string> { "hello" }
        });

        resolution.Source.Name.Should().Be("beta");
        resolution.EffectiveModel.Should().Be("text-embedding-x");
    }

    [Fact]
    public void ResolveChat_with_unknown_source_hint_throws_informative_error()
    {
        var adapters = new InMemoryAdapterRegistry();
        adapters.Add(new TestAdapter("alpha"));

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "alpha-chat" }
            }));

        var router = CreateRouter(adapters, sources);

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") },
            Route = new AiRouteHints { AdapterId = "missing" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Source 'missing' not found*");
    }

    [Fact]
    public void ResolveChat_without_registered_adapter_throws()
    {
        var adapters = new InMemoryAdapterRegistry();

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "alpha-chat" }
            }));

        var router = CreateRouter(adapters, sources);

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("No adapter found for provider 'alpha'*");
    }

    [Fact]
    public void ResolveChat_with_missing_member_hint_surfaces_available_members()
    {
        var adapters = new InMemoryAdapterRegistry();
        adapters.Add(new TestAdapter("alpha"));

        var sources = new FakeSourceRegistry();
        sources.RegisterSource(CreateSource(
            name: "alpha",
            provider: "alpha",
            priority: 50,
            capabilities: new Dictionary<string, AiCapabilityConfig>
            {
                ["Chat"] = new() { Model = "alpha-chat" }
            }));

        var router = CreateRouter(adapters, sources);

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") },
            Route = new AiRouteHints { AdapterId = "alpha::missing" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Member 'alpha::missing' not found in source 'alpha'*");
    }

    private static AiSourceDefinition CreateSource(
        string name,
        string provider,
        int priority,
        IReadOnlyDictionary<string, AiCapabilityConfig>? capabilities,
        IEnumerable<AiMemberDefinition>? members = null)
    {
        var capabilityMap = capabilities ?? new Dictionary<string, AiCapabilityConfig>();
        var memberList = members?.ToList() ?? new List<AiMemberDefinition>
        {
            CreateMember(name, "primary", order: 0, MemberHealthState.Healthy, capabilityMap)
        };

        return new AiSourceDefinition
        {
            Name = name,
            Provider = provider,
            Priority = priority,
            Members = memberList,
            Capabilities = capabilityMap
        };
    }

    private static AiCategoryRouter CreateRouterWithSources(params AiSourceDefinition[] sources)
    {
        var adapters = new InMemoryAdapterRegistry();
        var registry = new FakeSourceRegistry();
        foreach (var source in sources)
        {
            adapters.Add(new TestAdapter(source.Provider));
            registry.RegisterSource(source);
        }

        return CreateRouter(adapters, registry);
    }

    private static AiMemberDefinition CreateMember(
        string source,
        string memberKey,
        int order,
        MemberHealthState health,
        IReadOnlyDictionary<string, AiCapabilityConfig>? capabilities = null)
        => new()
        {
            Name = $"{source}::{memberKey}",
            ConnectionString = $"test://{source}/{memberKey}",
            Order = order,
            HealthState = health,
            Capabilities = capabilities
        };

    private sealed class FakeSourceRegistry : IAiSourceRegistry
    {
        private readonly Dictionary<string, AiSourceDefinition> _sources = new(StringComparer.OrdinalIgnoreCase);

        public void RegisterSource(AiSourceDefinition source)
        {
            _sources[source.Name] = source;
        }

        public AiSourceDefinition? GetSource(string name)
            => _sources.TryGetValue(name, out var source) ? source : null;

        public bool TryGetSource(string name, out AiSourceDefinition? source)
        {
            source = GetSource(name);
            return source is not null;
        }

        public IReadOnlyCollection<string> GetSourceNames()
            => _sources.Keys.OrderBy(static name => name, StringComparer.OrdinalIgnoreCase).ToArray();

        public IReadOnlyCollection<AiSourceDefinition> GetAllSources()
            => _sources.Values
                .OrderByDescending(static s => s.Priority)
                .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        public bool HasSource(string name)
            => _sources.ContainsKey(name);

        public IReadOnlyCollection<AiSourceDefinition> GetSourcesWithCapability(string capabilityName)
            => _sources.Values
                .Where(source => source.IsEnabled && HasCapability(source, capabilityName))
                .OrderByDescending(static s => s.Priority)
                .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        private static bool HasCapability(AiSourceDefinition source, string capabilityName)
        {
            if (source.Capabilities.ContainsKey(capabilityName))
            {
                return true;
            }

            return source.Members.Any(member => member.Capabilities?.ContainsKey(capabilityName) == true);
        }
    }

    private sealed class TestAdapter : IChatStream, IEmbed
    {
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local };
        private readonly string _id;

        public TestAdapter(string id)
        {
            _id = id;
        }

        public string Id => _id;
        public string Name => _id;
        public string Type => _id;

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { AdapterId = _id });

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Model = request.Model ?? _id });

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }
}
