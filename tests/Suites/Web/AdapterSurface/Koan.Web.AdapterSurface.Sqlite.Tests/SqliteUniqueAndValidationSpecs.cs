using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.AdapterSurface.Sqlite.Tests;

public sealed class SqliteUniqueAndValidationSpecs(SqliteAdapterFactory factory) : IClassFixture<SqliteAdapterFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Post_duplicate_Unique_returns_409_Conflict_with_unique_value_word()
    {
        await factory.ResetAsync();
        var slug = $"slug-{Guid.CreateVersion7():n}";

        var first = await factory.Client.PostAsJsonAsync("/api/unique-slug-items", new { slug, title = "First" }, Ct);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));

        var duplicate = await factory.Client.PostAsJsonAsync("/api/unique-slug-items", new { slug, title = "Second" }, Ct);
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict, await duplicate.Content.ReadAsStringAsync(Ct));

        var problem = JsonNode.Parse(await duplicate.Content.ReadAsStringAsync(Ct))!.AsObject();
        problem["status"]?.GetValue<int>().Should().Be(409);
        problem["kind"]?.GetValue<string>().Should().Be("conflict");
        problem["word"]?.GetValue<string>().Should().Be(UniqueValueConflictException.FailureCode);
    }

    [Fact]
    public async Task Post_with_multiple_invalid_fields_returns_400_BadRequest_with_errors_dictionary()
    {
        await factory.ResetAsync();

        var response = await factory.Client.PostAsJsonAsync(
            "/api/validated-registrations",
            new { name = "", email = "not-an-email", code = "bad", quantity = 0, confirmEmail = "mismatch@example.com" },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));

        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        problem["status"]?.GetValue<int>().Should().Be(400);
        problem["kind"]?.GetValue<string>().Should().Be("invalid");

        var errors = problem["errors"]!.AsObject();
        var body = problem.ToJsonString();
        errors.ContainsKey("name").Should().BeTrue(body);
        errors.ContainsKey("email").Should().BeTrue(body);
        errors.ContainsKey("code").Should().BeTrue(body);
        errors.ContainsKey("quantity").Should().BeTrue(body);
        errors.ContainsKey("confirmEmail").Should().BeTrue(body);
    }
}

[StorageName("unique_slug_items")]
public sealed class UniqueSlugItem : Entity
{
    [Unique]
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
}

[Route("api/unique-slug-items")]
public sealed class UniqueSlugItemsController : EntityController<UniqueSlugItem>;

[StorageName("validated_registrations")]
public sealed class ValidatedRegistration : Entity, IValidatableObject
{
    [Required]
    public string Name { get; set; } = "";

    [EmailAddress]
    public string Email { get; set; } = "";

    public string? ConfirmEmail { get; set; }

    [RegularExpression(@"^[A-Z]{2}-\d{3}$")]
    public string Code { get; set; } = "AA-001";

    [Range(1, 100)]
    public int Quantity { get; set; } = 1;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ConfirmEmail is not null && !string.Equals(Email, ConfirmEmail, StringComparison.OrdinalIgnoreCase))
        {
            yield return new ValidationResult("ConfirmEmail must match Email.", [nameof(ConfirmEmail)]);
        }
    }
}

[Route("api/validated-registrations")]
public sealed class ValidatedRegistrationsController : EntityController<ValidatedRegistration>;
