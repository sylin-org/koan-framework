using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.EntityFamilyFixtures;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Model;

/// <summary>
/// A declared Entity the descriptor refuses does not fail the host: composition warns once with the correction, the
/// other Entities serve, and the Entity refuses its own first use with the same correction.
/// </summary>
public sealed class InvalidDeclarationBootSpec
{
    [Fact]
    public async Task An_invalid_declaration_warns_at_boot_and_refuses_its_first_use_while_the_host_serves()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(DescriptorInvalidVersion).Module.ModuleHandle);
        var logs = new CapturingLoggerProvider();

        await using var runtime = await DataCoreRuntimeFixture.Create(
            configureServices: services => services.AddSingleton<ILoggerProvider>(logs));

        var catalog = runtime.Services.GetRequiredService<EntityCatalog>();
        catalog.Refused.Should().ContainKey(typeof(DescriptorInvalidVersion));
        catalog.Descriptors.Select(static d => d.EntityType).Should().NotContain(typeof(DescriptorInvalidVersion));

        logs.Warnings.Where(static w => w.Contains(nameof(DescriptorInvalidVersion), StringComparison.Ordinal))
            .Should().ContainSingle()
            .Which.Should().Contain("Stamp").And.Contain("long, int, and string");

        var saved = await new ImportedFamilyMedia { Kind = "serves" }.Save();
        (await ImportedFamilyMedia.Get(saved.Id))!.Kind.Should().Be("serves");

        var firstUse = async () => await new DescriptorInvalidVersion().Save();
        (await firstUse.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage($"*{nameof(DescriptorInvalidVersion)}.Stamp*long, int, and string*");
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _warnings = new();

        public IReadOnlyCollection<string> Warnings => _warnings;

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_warnings);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning) warnings.Enqueue(formatter(state, exception));
            }
        }
    }
}
