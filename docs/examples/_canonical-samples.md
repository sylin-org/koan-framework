---
status: draft
last_updated: 2025-10-09
framework_version: v1.0.0
type: GUIDE
domain: framework
audience: [developers, architects, maintainers]
validation:
  date_last_tested: 2026-06-18
  status: reviewed
  scope: front matter normalized against the docs lint; prose not re-verified
---

# Canonical Code Samples

Use these snippets across docs to keep examples consistent and drift-free.

## Minimal Program.cs

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

## Entity model and CRUD

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Completed { get; set; }
}

// Create
var todo = await new Todo { Title = "Buy milk" }.Save();

// Read by id
var loaded = await Todo.Get(todo.Id);

// Update
loaded.Completed = true;
await loaded.Save();

// Remove
await loaded.Remove();
```

## Controller (EntityController)

```csharp
[Route("api/[controller]")]
public class TodosController : EntityController<Todo>;
```

## Streaming & paging

```csharp
await foreach (var item in Todo.AllStream(ct))
{
    // process
}

var page = await Todo.FirstPage(pageSize: 50);
var next = await page.NextPage();
```

## AI usage (Ai facade)

```csharp
using Koan.AI;

[ApiController]
[Route("api/chat")]
public class ChatController : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Chat([FromBody] string input, CancellationToken ct)
    {
        var reply = await Ai.Chat(input, ct);
        return Ok(reply);
    }
}
```
