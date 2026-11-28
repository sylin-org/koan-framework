using System.ComponentModel.DataAnnotations;
using Koan.Web.Admin.Infrastructure;

namespace Koan.Web.Admin.Options;

public sealed class KoanAdminOptions
{
    /// <summary>Enables the Development-only dashboard. Non-Development hosts remain inactive.</summary>
    public bool Enabled { get; set; } = true;

    [Required]
    [StringLength(64, MinimumLength = 1)]
    public string PathPrefix { get; set; } = KoanAdminDefaults.Prefix;

    /// <summary>Enables the Development-only unified /_koan Development Studio. Non-Development hosts remain inactive.</summary>
    public bool StudioEnabled { get; set; } = true;

    /// <summary>Root route segment for the unified Development Studio (default: "_koan").</summary>
    [Required]
    [StringLength(64, MinimumLength = 1)]
    public string StudioRoute { get; set; } = KoanAdminDefaults.StudioRoute;

    [Required]
    public KoanAdminAuthorizationOptions Authorization { get; set; } = new();
}
