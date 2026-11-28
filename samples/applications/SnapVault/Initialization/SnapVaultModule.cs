using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Core;
using Koan.Tenancy;
using Koan.Web.Context;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SnapVault.Domain;

namespace SnapVault.Initialization;

public class SnapVaultModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWebContextContributor, SnapVaultContextContributor>());
        services.Configure<StaticFileOptions>(o => o.OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache");
    }

    public override Task Start(IServiceProvider services, CancellationToken ct)
        => AnalysisCatalog.SeedDefaultStyles(services.GetRequiredService<ILoggerFactory>().CreateLogger("SnapVault"), ct);

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.SetSetting("SnapVault", b => b.Value("local-first photo studio with durable ingest, media recipes, client proofing, and plug-and-play AI/vector enrichment"));
    }
}

internal class SnapVaultContextContributor : IWebContextContributor
{
    private static readonly object GrantItemKey = new();

    public int Order => 200;

    public async ValueTask ContributeAsync(WebContext context)
    {
        var http = context.HttpContext;
        var eventId = http.Request.Query["event"].ToString();
        var guestMember = http.User.IsInRole(GalleryGrant.TenantRole);

        if (string.IsNullOrWhiteSpace(eventId))
        {
            if (guestMember && RequiresGalleryContext(http.Request.Path))
            {
                context.Reject();
            }

            return;
        }

        var currentTenant = Tenant.Current?.Id;
        if (!string.IsNullOrEmpty(currentTenant) && !guestMember)
        {
            context.Where<PhotoAsset>(photo => photo.EventId == eventId);
            return;
        }

        if (context.SubjectId is not { Length: > 0 } subjectId)
        {
            context.Reject();
            return;
        }

        var grant = await GalleryGrant.Where(g => g.IdentityId == subjectId && g.EventId == eventId && g.IsActive)
            .First(http.RequestAborted)
            .ConfigureAwait(false);
        if (grant is not null && !grant.Allows(GalleryGrant.Permission.View))
        {
            grant = null;
        }

        if (grant is null || (!string.IsNullOrEmpty(currentTenant) && !string.Equals(currentTenant, grant.StudioTenantId, StringComparison.Ordinal)))
        {
            context.Reject();
            return;
        }

        if (string.IsNullOrEmpty(currentTenant))
        {
            context.Use(() => Tenant.Use(grant.StudioTenantId));
        }

        http.Items[GrantItemKey] = grant;
        context.Where<PhotoAsset>(photo => photo.EventId == grant.EventId);
    }

    internal static GalleryGrant? CurrentGrant(HttpContext context)
        => context.Items.TryGetValue(GrantItemKey, out var value) ? value as GalleryGrant : null;

    private static bool RequiresGalleryContext(PathString path)
        => path.StartsWithSegments("/api/photosets", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/proofing", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/media", StringComparison.OrdinalIgnoreCase);
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public class OperatorOnlyAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var runtime = context.HttpContext.RequestServices.GetService<TenancyRuntime>();
        var isGuest = SnapVaultContextContributor.CurrentGrant(context.HttpContext) is not null
            || context.HttpContext.User.IsInRole(GalleryGrant.TenantRole);

        if (isGuest || (Tenant.Current is null && runtime?.Posture != TenancyPosture.Open))
        {
            context.Result = new ObjectResult(new { error = "Studio operator access required." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
        }
    }
}
