namespace Koan.Web.Admin.Contracts;

/// <summary>A package a recipe names, and whether this host composed a module with that identity.</summary>
/// <param name="Id">The NuGet package id, for example <c>Sylin.Koan.Web</c>.</param>
/// <param name="Active">True when a composed module identity equals the package id (with or without <c>Sylin.</c>).</param>
public sealed record KoanStudioCapabilityPackage(string Id, bool Active);
