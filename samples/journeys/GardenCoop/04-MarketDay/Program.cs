using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.AspNetCore.Builder;

[assembly: KoanApp(
    Name = "Garden Cooperative · Market Day",
    Description = "Full-stack agentic co-op with AiPlaybook, AiImage, AiAgent, Media, Analytics, and plug-and-play AI connectors.",
    Tags = new[] { "sample", "gardening", "ai", "agent", "media", "analytics", "tenancy" }
)]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();

public partial class Program;
