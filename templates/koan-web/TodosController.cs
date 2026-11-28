using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace KoanWebApp;

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
