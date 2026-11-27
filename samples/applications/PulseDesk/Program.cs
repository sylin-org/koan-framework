using Koan.Core;
using Koan.Core.Hosting.App;

[assembly: KoanApp(
    Code = "pulse-desk",
    Name = "PulseDesk",
    Description = "Multi-tenant B2B agentic support desk with Canon customer intake, [Pii] field encryption, local semantic search, and traced AI triage.")]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();

public partial class Program;
