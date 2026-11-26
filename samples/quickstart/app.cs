#:sdk Microsoft.NET.Sdk.Web
#:package Sylin.Koan.App@1.*
#:package Sylin.Koan.Data.Connector.Sqlite@1.*

using System.ComponentModel.DataAnnotations;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();

public sealed class Todo : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = "";
    public bool Done { get; set; }
    [Version]
    public long Version { get; set; }
}

[Route("api/todos")]
public sealed class TodosController : EntityController<Todo>;
