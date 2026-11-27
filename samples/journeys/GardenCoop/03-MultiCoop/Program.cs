using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.AspNetCore.Builder;

[assembly: KoanApp(
    Name = "Garden Cooperative · Multi-Co-op",
    Description = "Multi-tenant neighborhood co-ops with dev personas, role-based [Access] gates, and MCP isolation.",
    Tags = new[] { "sample", "gardening", "tenancy", "identity", "local-ai" }
)]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();

public partial class Program;
