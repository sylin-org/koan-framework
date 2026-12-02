using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace AotRelational;

/// <summary>The ordinary Entity HTTP surface over a <see cref="Guid"/> key, answered in process by the floor probe.</summary>
[Route(AotProjectsController.Route)]
public sealed class AotProjectsController : EntityController<AotProject>
{
    public const string Route = "api/aot-projects";
}
