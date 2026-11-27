using Koan.Core;
using Koan.Core.Hosting.App;

[assembly: KoanApp(
    Code = "first-use",
    Name = "FirstUse",
    Description = "A small approval queue that people and authorized agents can inspect and update.")]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();

public partial class Program;
