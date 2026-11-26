using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Analytics.Tests;

public sealed class ClassifiedAnalyticsGuardSpec
{
    public sealed class AnalyticsDetail
    {
        [Secret]
        public string NestedSecret { get; set; } = "";
    }

    public sealed class GuardedAnalyticsProbe : Entity
    {
        public string Category { get; set; } = "";

        [Secret]
        public string Secret { get; set; } = "";

#pragma warning disable KOAN002
        [Secret]
        public decimal SecretAmount { get; set; }
#pragma warning restore KOAN002

        [IgnoreStorage]
        public string ComputedTag { get; set; } = "";

        [IgnoreStorage]
        public decimal ComputedScore { get; set; }

        [NotMapped]
        public string TransientFlag { get; set; } = "";

        [NotMapped]
        public decimal TransientAmount { get; set; }

        public AnalyticsDetail Detail { get; set; } = new();
    }

    [Fact]
    public void AnalyticsRecipe_By_refuses_classified_and_unpersisted_fields()
    {
        Action byClassified = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-by-classified-{Guid.CreateVersion7():N}",
            q => q.By(x => x.Secret).Count());
        byClassified.Should().Throw<NotSupportedException>();

        Action byIgnored = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-by-ignored-{Guid.CreateVersion7():N}",
            q => q.By(x => x.ComputedTag).Count());
        byIgnored.Should().Throw<NotSupportedException>();

        Action byNotMapped = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-by-notmapped-{Guid.CreateVersion7():N}",
            q => q.By(x => x.TransientFlag).Count());
        byNotMapped.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void AnalyticsRecipe_Sum_refuses_classified_and_unpersisted_fields()
    {
        Action sumClassified = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-sum-classified-{Guid.CreateVersion7():N}",
            q => q.Sum(x => x.SecretAmount));
        sumClassified.Should().Throw<NotSupportedException>();

        Action sumIgnored = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-sum-ignored-{Guid.CreateVersion7():N}",
            q => q.Sum(x => x.ComputedScore));
        sumIgnored.Should().Throw<NotSupportedException>();

        Action sumNotMapped = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-sum-notmapped-{Guid.CreateVersion7():N}",
            q => q.Sum(x => x.TransientAmount));
        sumNotMapped.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void AnalyticsRecipe_Where_refuses_classified_and_unpersisted_fields()
    {
        Action whereClassified = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-where-classified-{Guid.CreateVersion7():N}",
            q => q.Where(x => x.Secret == "secret").Count());
        whereClassified.Should().Throw<NotSupportedException>();

        Action whereNestedClassified = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-where-nested-{Guid.CreateVersion7():N}",
            q => q.Where(x => x.Detail.NestedSecret == "secret").Count());
        whereNestedClassified.Should().Throw<NotSupportedException>();

        Action whereIgnored = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-where-ignored-{Guid.CreateVersion7():N}",
            q => q.Where(x => x.ComputedTag == "tag").Count());
        whereIgnored.Should().Throw<NotSupportedException>();

        Action whereNotMapped = () => Analytics.Question<GuardedAnalyticsProbe, string>(
            $"guard-where-notmapped-{Guid.CreateVersion7():N}",
            q => q.Where(x => x.TransientFlag == "flag").Count());
        whereNotMapped.Should().Throw<NotSupportedException>();
    }
}
