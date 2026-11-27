using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace TaskGraph;

[Route("api/todos")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 10, MaxSize = 200)]
public sealed class TodoController : EntityController<Todo>
{
    [HttpPost("reset-demo")]
    public async Task<IActionResult> ResetDemo(CancellationToken ct) => Ok(await Todo.SeedDemo(ct));

    [HttpGet("{id}/context")]
    public async Task<ActionResult<RelationshipGraph<Todo>>> Context(string id, CancellationToken ct) =>
        await Todo.Get(id, ct) is { } todo ? Ok(await todo.Relatives(ct)) : NotFound();

    [HttpGet("relationships/set")]
    public async Task<ActionResult<IReadOnlyList<RelationshipGraph<Todo>>>> Set(
        [FromQuery] int limit = 3, CancellationToken ct = default)
    {
        var todos = await Todo.FirstPage(Math.Clamp(limit, 1, 20), ct);
        return Ok(await todos.Relatives(ct));
    }

    [HttpGet("relationships/stream")]
    public async Task<ActionResult<IReadOnlyList<RelationshipGraph<Todo>>>> Stream(
        [FromQuery] int limit = 3, CancellationToken ct = default)
    {
        var contexts = new List<RelationshipGraph<Todo>>();
        await foreach (var context in Todo.AllStream(batchSize: 2).Relatives(ct))
        {
            contexts.Add(context);
            if (contexts.Count >= Math.Clamp(limit, 1, 20)) break;
        }
        return Ok(contexts);
    }
}

[Route("api/categories")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 10, MaxSize = 200)]
public sealed class CategoryController : EntityReadController<Category>;

[Route("api/users")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 10, MaxSize = 200)]
public sealed class UserController : EntityReadController<User>;

[Route("api/todo-items")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 10, MaxSize = 200)]
public sealed class TodoItemController : EntityReadController<TodoItem>;
