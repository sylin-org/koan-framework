using Koan.Core;
using Koan.Web.Options;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.Infrastructure;

/// <summary>
/// WEB-0094: whether a host exposes the zero-build live typed client endpoints
/// (<c>/_koan/client.mjs</c> and <c>/_koan/client.d.ts</c>).
/// Enabled automatically in Development, opt-in outside Development, and opt-out
/// in Development when <see cref="KoanWebOptions.ExposeTypedClient"/> is <c>false</c>.
/// </summary>
public static class TypedClientExposure
{
    public static bool Allowed(IHostEnvironment? env, KoanWebOptions? options)
        => options?.ExposeTypedClient ?? KoanEnv.Gate.DevelopmentOnly(env);
}
