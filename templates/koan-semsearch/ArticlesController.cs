using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace KoanSemSearchApp;

[Route("api/articles")]
public class ArticlesController : EntityController<Article>;
