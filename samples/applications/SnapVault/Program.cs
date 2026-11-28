using Koan.Core;
using Koan.Core.Hosting.App;

[assembly: KoanApp(
    Code = "snap-vault",
    Name = "SnapVault",
    Description = "Multi-studio agentic photo vault and client proofing platform")]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
app.MapFallbackToFile("index.html");
await app.RunAsync();

public partial class Program;
