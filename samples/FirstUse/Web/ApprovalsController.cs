using Koan.FirstUse.Domain;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.FirstUse.Web;

[Route("api/approvals")]
public sealed class ApprovalsController : EntityController<Approval>;
