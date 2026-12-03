using System.Text.Json;
using Koan.Core.Security;
using Microsoft.Extensions.Logging;

namespace Koan.Core.Tests.Security;

/// <summary>The Secrets mandate of core 3 of the adapter-convergence specs: a <see cref="Secret"/> never prints.</summary>
public sealed class SecretSpec
{
    private const string Value = "sk-live-0123456789abcdef";

    [Fact]
    public void ToString_is_the_marker()
    {
        var secret = new Secret(Value);

        secret.ToString().Should().Be(Secret.Marker);
        ((object)secret).ToString().Should().Be(Secret.Marker);
    }

    [Fact]
    public void An_interpolated_or_composite_string_carries_the_marker_only()
    {
        var secret = new Secret(Value);

        $"key={secret}".Should().Be($"key={Secret.Marker}");
        $"key={secret,30:X}".Should().NotContain(Value);
        string.Format(System.Globalization.CultureInfo.InvariantCulture, "key={0}", secret).Should().NotContain(Value);
    }

    [Fact]
    public void A_formatted_log_message_carries_the_marker_only()
    {
        var sink = new CapturingLoggerProvider();
        using (var factory = LoggerFactory.Create(builder => builder.AddProvider(sink).SetMinimumLevel(LogLevel.Trace)))
        {
            var logger = factory.CreateLogger("adapter");
            var secret = new Secret(Value);
            logger.LogInformation("Connecting with {Credential}", secret);
            logger.LogWarning(new InvalidOperationException($"refused {secret}"), "Refused {Credential}", secret);
        }

        sink.Lines.Should().HaveCount(2);
        sink.Lines.Should().AllSatisfy(line => line.Should().NotContain(Value));
        sink.Lines[0].Should().Be($"Connecting with {Secret.Marker}");
    }

    [Fact]
    public void Json_serialization_carries_no_value()
    {
        var json = JsonSerializer.Serialize(new { Password = new Secret(Value) });

        json.Should().NotContain(Value);
    }

    [Fact]
    public void An_exception_built_from_it_carries_no_value()
    {
        var secret = new Secret(Value);
        var failure = new InvalidOperationException($"The store refused the credential {secret}.");

        failure.Message.Should().NotContain(Value);
        failure.ToString().Should().NotContain(Value);
    }

    [Fact]
    public void Reveal_is_the_one_way_to_the_value()
    {
        new Secret(Value).Reveal().Should().Be(Value);
    }

    [Fact]
    public void Equality_holds_for_equal_values_and_fails_for_unequal_values_of_any_length()
    {
        var secret = new Secret(Value);

        (secret == new Secret(Value)).Should().BeTrue();
        secret.Equals((object)new Secret(Value)).Should().BeTrue();
        secret.GetHashCode().Should().Be(new Secret(Value).GetHashCode());

        (secret == new Secret("sk-live-0123456789abcdeF")).Should().BeFalse("same length, last character differs");
        (secret == new Secret("sk")).Should().BeFalse("a shorter value");
        (secret == new Secret(Value + "0")).Should().BeFalse("a longer value that starts with it");
        (secret != new Secret(Value + "0")).Should().BeTrue();
        (secret == null).Should().BeFalse();
        ((Secret?)null == null).Should().BeTrue();
    }

    [Fact]
    public void An_absent_credential_is_null_not_empty()
    {
        var empty = () => new Secret(string.Empty);

        empty.Should().Throw<ArgumentException>();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Lines);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var line = formatter(state, exception);
                if (exception is not null) line += " | " + exception;
                lock (lines) lines.Add(line);
            }
        }
    }
}
