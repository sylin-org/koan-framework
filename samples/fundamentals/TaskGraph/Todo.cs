using System.ComponentModel.DataAnnotations;
using Koan.Cache.Abstractions.Policies;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Analytics;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;

namespace TaskGraph;

[Cacheable(120)]
public class Category : Entity
{
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    [MaxLength(500)] public string Description { get; set; } = string.Empty;
}

public class User : Entity
{
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    [Required, EmailAddress, MaxLength(254), Trim, Lowercase] public string Email { get; set; } = string.Empty;
}

public class TodoItem : Entity
{
    [Required, MaxLength(240)] public string Description { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    [Range(1, 5)] public int Priority { get; set; } = 1;

    [Parent<Todo>(OnDelete = DeleteBehavior.Cascade)]
    public string TodoId { get; set; } = string.Empty;
}

public class Todo : Entity, IConfiguredEntity
{
    [Required, MaxLength(120)] public string Title { get; set; } = string.Empty;
    [MaxLength(500)] public string Description { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }

    [Parent<User>]
    public string UserId { get; set; } = string.Empty;

    [Parent<Category>]
    public string CategoryId { get; set; } = string.Empty;

    public static void Configure() =>
        Analytics.Question<Todo>("open-todos", q => q.Where(t => !t.IsCompleted).Count());

    public static async Task<DemoSeedResult> SeedDemo(CancellationToken ct = default)
    {
        User[] users =
        [
            new() { Id = "user-alex", Name = "Alex Rivera", Email = "alex@example.test" },
            new() { Id = "user-sam", Name = "Sam Chen", Email = "sam@example.test" }
        ];
        Category[] categories =
        [
            new() { Id = "category-work", Name = "Work", Description = "Work that advances the release." },
            new() { Id = "category-home", Name = "Home", Description = "Life outside the release." }
        ];
        Todo[] todos =
        [
            new() { Id = "todo-proposal", Title = "Review the project proposal", Description = "Confirm that scope and outcomes describe the same product.", UserId = users[0].Id, CategoryId = categories[0].Id },
            new() { Id = "todo-release-notes", Title = "Write release notes", Description = "Explain the value in language customers recognize.", UserId = users[0].Id, CategoryId = categories[0].Id },
            new() { Id = "todo-groceries", Title = "Buy groceries", Description = "Restock ingredients for dinner.", UserId = users[1].Id, CategoryId = categories[1].Id }
        ];
        TodoItem[] items =
        [
            new() { Id = "item-scope", TodoId = todos[0].Id, Description = "Check the scope", Priority = 1, IsCompleted = true },
            new() { Id = "item-outcomes", TodoId = todos[0].Id, Description = "Check the outcomes", Priority = 2 },
            new() { Id = "item-highlights", TodoId = todos[1].Id, Description = "Summarize the highlights", Priority = 1 },
            new() { Id = "item-produce", TodoId = todos[2].Id, Description = "Choose fresh produce", Priority = 1 }
        ];

        await EntityContext.Atomic(async token =>
        {
            await TodoItem.RemoveAll(RemoveStrategy.Safe, token);
            await Todo.RemoveAll(RemoveStrategy.Safe, token);
            await User.RemoveAll(RemoveStrategy.Safe, token);
            await Category.RemoveAll(RemoveStrategy.Safe, token);

            await users.Save(token);
            await categories.Save(token);
            await todos.Save(token);
            await items.Save(token);
        }, ct);

        return new(users.Length, categories.Length, todos.Length, items.Length, todos[0].Id);
    }
}

public record DemoSeedResult(int Users, int Categories, int Todos, int TodoItems, string RepresentativeTodoId);
