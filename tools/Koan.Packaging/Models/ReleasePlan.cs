namespace Koan.Packaging.Models;

internal sealed record ReleasePlan(
    string Train,
    string HeadCommit,
    IReadOnlyList<ReleasePlanPackage> Packages);

internal sealed record ReleasePlanPackage(
    string PackageId,
    string ProjectPath,
    string Version,
    string? PublishedVersion,
    string? PublishedCommit,
    bool Publish,
    bool Referenceable,
    string Reason);
