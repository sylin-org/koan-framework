using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.AI.Resilience;

/// <summary>
/// Builds the <see cref="HttpClient"/> a hosted AI connector owns: an <see cref="AiTransientRetryHandler"/> over a
/// <see cref="SocketsHttpHandler"/> (pooled connections recycled every 5 minutes, cookies off). Usable directly
/// from a <c>KoanModule.Register</c> factory lambda:
/// <code>
/// services.TryAddSingleton(sp => new OpenAiAdapter(
///     AiHttpClientFactory.Create(sp, TimeSpan.FromSeconds(timeoutSeconds)),
///     sp.GetRequiredService&lt;ILogger&lt;OpenAiAdapter&gt;&gt;(),
///     options));
/// </code>
/// </summary>
/// <remarks>
/// <see cref="HttpClient.Timeout"/> bounds the whole exchange, retry waits included. The caller owns the returned
/// client; disposing it disposes the handler chain.
/// </remarks>
public static class AiHttpClientFactory
{
    /// <summary>Creates a retrying client from the host's <see cref="AiRetryOptions"/> (<c>Koan:Ai:Retry</c>) and
    /// <see cref="TimeProvider"/>, each falling back to its default when the host registered none.</summary>
    /// <param name="services">The host service provider (the <c>sp</c> of a registration lambda).</param>
    /// <param name="timeout">The per-exchange timeout; zero or negative means no timeout.</param>
    public static HttpClient Create(IServiceProvider services, TimeSpan timeout)
        => Create(services, timeout, baseAddress: null);

    /// <summary>Creates a retrying client with a base address from the host's <see cref="AiRetryOptions"/> and
    /// <see cref="TimeProvider"/>, each falling back to its default when the host registered none.</summary>
    /// <param name="services">The host service provider.</param>
    /// <param name="timeout">The per-exchange timeout; zero or negative means no timeout.</param>
    /// <param name="baseAddress">The client's base address, or null for none.</param>
    public static HttpClient Create(IServiceProvider services, TimeSpan timeout, Uri? baseAddress)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Create(ResolveRetryOptions(services), ResolveTimeProvider(services), timeout, baseAddress);
    }

    /// <summary>Creates a retrying client from explicit policy and clock, for adapters that build per-endpoint
    /// clients after composition (capture the <see cref="AiRetryOptions"/> at registration and pass it here).</summary>
    /// <param name="options">The retry policy (its values are copied).</param>
    /// <param name="timeProvider">The clock used for retry waits.</param>
    /// <param name="timeout">The per-exchange timeout; zero or negative means no timeout.</param>
    /// <param name="baseAddress">The client's base address, or null for none.</param>
    public static HttpClient Create(AiRetryOptions options, TimeProvider timeProvider, TimeSpan timeout, Uri? baseAddress)
    {
        var client = new HttpClient(CreateHandler(options, timeProvider), disposeHandler: true)
        {
            Timeout = timeout > TimeSpan.Zero ? timeout : Timeout.InfiniteTimeSpan
        };

        if (baseAddress is not null)
        {
            client.BaseAddress = baseAddress;
        }

        return client;
    }

    /// <summary>Creates the handler chain alone: <see cref="AiTransientRetryHandler"/> over a new
    /// <see cref="SocketsHttpHandler"/>.</summary>
    /// <param name="options">The retry policy (its values are copied).</param>
    /// <param name="timeProvider">The clock used for retry waits.</param>
    public static HttpMessageHandler CreateHandler(AiRetryOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        return new AiTransientRetryHandler(options, timeProvider)
        {
            InnerHandler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(AiResilienceConstants.Defaults.PooledConnectionLifetimeMinutes),
                UseCookies = false
            }
        };
    }

    /// <summary>The host's bound <see cref="AiRetryOptions"/>, or the defaults when the AI runtime registered none.
    /// Invalid configured values fail here with the options validation error.</summary>
    /// <param name="services">The host service provider.</param>
    public static AiRetryOptions ResolveRetryOptions(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<IOptions<AiRetryOptions>>()?.Value ?? new AiRetryOptions();
    }

    /// <summary>The host's registered <see cref="TimeProvider"/>, or <see cref="TimeProvider.System"/>.</summary>
    /// <param name="services">The host service provider.</param>
    public static TimeProvider ResolveTimeProvider(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<TimeProvider>() ?? TimeProvider.System;
    }
}
