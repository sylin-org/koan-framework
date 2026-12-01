using Koan.Core;
using Koan.Core.Hosting.App;

[assembly: KoanApp(
    Code = "paradigm-shift",
    Name = "ParadigmShift",
    Description = "A legacy order desk adopted in place, projected to every surface, and cut over to a document store without changing its code.")]

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();

public partial class Program;
