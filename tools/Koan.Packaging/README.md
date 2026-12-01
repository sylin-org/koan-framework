# Koan.Packaging

Repository-local package inventory, stateless release planning, quality reporting, product-surface inspection,
and the outcome-first recipe router.

```powershell
dotnet run --project tools/Koan.Packaging -- inventory
dotnet run --project tools/Koan.Packaging -- plan-release --output artifacts/release/release-plan.json --props artifacts/release/package-versions.g.props
dotnet run --project tools/Koan.Packaging -- quality
dotnet run --project tools/Koan.Packaging -- product-surface --check
dotnet run --project tools/Koan.Packaging -- outcomes --output docs/reference/outcomes.json
dotnet run --project tools/Koan.Packaging -- outcomes --check
```

`inventory` evaluates packable MSBuild projects and verifies single-root `version.json` ownership.
`plan-release` queries `nuget.org` `.nuspec` provenance (read-only) and diffs the Git DAG to plan
per-package `2.0.*` versions without per-project `version.json` files or synthetic stamp commits.
`quality` reports package metadata and documentation posture. `product-surface` compiles the declared
public capability surface; check mode rejects drift in the checked-in Markdown projection. `outcomes`
compiles `docs/reference/outcomes.json` from `product/outcome-intents.json`, every `docs/recipes/*.md`
frontmatter, and `product/claims.json`, so a need stated in plain English routes to recipes, packages,
claims, and install lines; check mode rejects drift and any broken package or recipe link.

Publication and artifact packing remain owned by the scripts and GitHub Actions workflow documented
in [NuGet publishing](../../docs/engineering/nuget-publishing.md).
