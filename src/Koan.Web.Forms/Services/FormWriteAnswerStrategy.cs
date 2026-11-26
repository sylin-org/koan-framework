using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.Forms.Services;

internal sealed class FormWriteAnswerStrategy : IWriteAnswerStrategy
{
    public IActionResult Answer(ControllerBase controller, string location, object? body, bool created)
        => controller.Written(location, body, created);
}
