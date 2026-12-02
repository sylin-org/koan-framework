using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Microsoft.AspNetCore.Authorization;

namespace AotRelational;

/// <summary>
/// The value-key floor's parent (ARCH-0150): a <see cref="Guid"/>-keyed Entity on the Document layout with an enum
/// property and a compile-time <see cref="IConfiguredEntity"/> state machine, served over HTTP by
/// <see cref="AotProjectsController"/>, with a Restrict child (<see cref="AotTask"/>) and a Cascade child
/// (<see cref="AotComment"/>). Anonymous on purpose: the fixture carries no identity provider.
/// </summary>
[AllowAnonymous]
[Storage(Name = "aot_projects", Layout = StorageLayout.Document)]
public sealed class AotProject : Entity<Guid>, IConfiguredEntity
{
    public const string ActivateVerb = "activate";

    public string Name { get; set; } = string.Empty;

    public AotStage Stage { get; set; }

    public static void Configure() => AotProject.Lifecycle.States(p => p.Stage, s => s
        .Initial(AotStage.Draft)
        .On(ActivateVerb, from: AotStage.Draft, to: AotStage.Active));
}
