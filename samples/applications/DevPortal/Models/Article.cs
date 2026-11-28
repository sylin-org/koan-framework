using System.ComponentModel.DataAnnotations;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using TimestampAttribute = Koan.Data.Abstractions.Annotations.TimestampAttribute;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Transfers;
using Koan.Mcp;
using Koan.Web.OpenGraph;

namespace DevPortal.Models;

public enum ArticleStatus { Draft, Approved }

public enum PublicationChannel { Preview, Documents, Relational }

[Mcp("Developer portal article", Name = "article")]
public class Article : Entity, IConfiguredEntity
{
    [Required, MaxLength(140), Searchable(Weight = 2.0)] public string Title { get; set; } = string.Empty;
    [MaxLength(500), Searchable] public string Summary { get; set; } = string.Empty;
    public ArticleStatus Status { get; set; } = ArticleStatus.Draft;
    [Timestamp(OnSave = true)] public DateTimeOffset UpdatedAt { get; set; }

    public static void Configure()
    {
        SocialCards.For<Article>("/articles/{id}", id => Article.Get(id))
            .Title(article => article.Title)
            .Description(article => article.Summary)
            .Url(article => $"/articles/{article.Id}")
            .Type("article");

        Article.Lifecycle.States(a => a.Status, s =>
            s.On("approve", ArticleStatus.Draft, ArticleStatus.Approved));
    }

    [Mcp("Approve a draft article for publication")]
    public Task Approve(CancellationToken ct = default)
        => this.Transition("approve", ct: ct);

    public static Task<TransferResult> PublishApproved(
        PublicationChannel channel,
        CancellationToken ct = default)
        => Article.Copy(article => article.Status == ArticleStatus.Approved)
            .To(source: channel.ToString())
            .Run(ct);
}
