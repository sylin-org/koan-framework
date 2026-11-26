using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Testing.Integration;

/// <summary>
/// 3-line integration test host wrapping <see cref="KoanIntegrationHost"/> with <c>AddKoan()</c>,
/// ambient <see cref="AppHost.PushScope"/> ownership for the current async flow, and concise principal helpers.
/// </summary>
public sealed class KoanTestHost : IAsyncDisposable
{
    private readonly IntegrationHost _host;
    private readonly IDisposable _scope;
    private bool _disposed;

    private KoanTestHost(IntegrationHost host, IDisposable scope)
    {
        _host = host;
        _scope = scope;
    }

    /// <summary>The DI container produced by the host.</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>Resolve a required service from <see cref="Services"/>.</summary>
    public T GetRequiredService<T>() where T : notnull => _host.Services.GetRequiredService<T>();

    /// <summary>
    /// Boot a real <c>AddKoan()</c> integration host and push <see cref="AppHost.PushScope"/> for the calling async flow
    /// until <see cref="DisposeAsync"/> runs.
    /// </summary>
    public static Task<KoanTestHost> StartAsync(
        Action<IServiceCollection>? configureServices = null,
        Action<KoanIntegrationHost.Builder>? configureHost = null,
        CancellationToken ct = default)
    {
        var builder = KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddKoan();
                configureServices?.Invoke(services);
            });

        configureHost?.Invoke(builder);

        var host = builder.Build();
        var scope = AppHost.PushScope(host.Services);
        return StartCoreAsync(host, scope, ct);
    }

    /// <summary>
    /// Construct an authenticated <see cref="ClaimsPrincipal"/> carrying <see cref="AuthSubject.SubClaim"/>,
    /// <see cref="ClaimTypes.NameIdentifier"/>, optional <see cref="ClaimTypes.Role"/> claims, and optional
    /// <c>tenant_id</c>/<c>tid</c> claims.
    /// </summary>
    public static ClaimsPrincipal CreatePrincipal(
        string subject,
        IEnumerable<string>? roles = null,
        string? tenantId = null,
        string authenticationType = "Test")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(authenticationType);

        var claims = new List<Claim>
        {
            new(AuthSubject.SubClaim, subject),
            new(ClaimTypes.NameIdentifier, subject),
        };

        if (roles is not null)
        {
            foreach (var role in roles)
            {
                if (!string.IsNullOrWhiteSpace(role))
                {
                    claims.Add(new Claim(ClaimTypes.Role, role));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            claims.Add(new Claim("tenant_id", tenantId));
            claims.Add(new Claim("tid", tenantId));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _scope.Dispose();
        return _host.DisposeAsync();
    }

    private static async Task<KoanTestHost> StartCoreAsync(
        IntegrationHost host,
        IDisposable scope,
        CancellationToken ct)
    {
        try
        {
            await host.StartAsync(ct).ConfigureAwait(false);
            return new KoanTestHost(host, scope);
        }
        catch (Exception startFailure)
        {
            scope.Dispose();
            try
            {
                await host.DisposeAfterFailedStartAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(
                    "Integration host startup and cleanup both failed.",
                    startFailure,
                    cleanupFailure);
            }

            throw;
        }
    }
}
