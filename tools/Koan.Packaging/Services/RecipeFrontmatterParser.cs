using System.Text;
using System.Text.RegularExpressions;
using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;

namespace Koan.Packaging.Services;

/// <summary>
/// Reads the constrained YAML frontmatter subset recipes use: top-level scalar keys (plain, double-quoted,
/// or single-quoted, on one line) and the <c>ingredients</c> block list of quoted strings. Nested blocks
/// under other keys are skipped.
/// </summary>
internal static partial class RecipeFrontmatterParser
{
    private const char ByteOrderMark = (char)0xFEFF;
    private const char DoubleQuote = '"';
    private const char SingleQuote = '\'';
    private const char Backslash = '\\';
    private const char KeySeparator = ':';
    private const string ListItemPrefix = "- ";
    private const string EmptyFlowList = "[]";

    public static RecipeFrontmatter Parse(string content)
    {
        var text = content.TrimStart(ByteOrderMark).Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = text.Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd() != PackagingConstants.Outcomes.FrontmatterFence)
        {
            throw new InvalidOperationException("the file does not begin with a '---' YAML frontmatter block.");
        }

        var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
        var ingredients = new List<string>();
        var closed = false;
        string? currentKey = null;
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd();
            if (line == PackagingConstants.Outcomes.FrontmatterFence)
            {
                closed = true;
                break;
            }

            if (line.Length == 0) continue;
            if (!char.IsWhiteSpace(line[0]))
            {
                var separator = line.IndexOf(KeySeparator);
                if (separator <= 0)
                {
                    throw new InvalidOperationException($"frontmatter line {index + 1} is not a 'key: value' entry.");
                }

                currentKey = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                if (currentKey == PackagingConstants.Outcomes.IngredientsKey)
                {
                    if (value.Length > 0 && value != EmptyFlowList)
                    {
                        throw new InvalidOperationException(
                            "'ingredients' must be a block list of quoted \"role | provides | packages\" strings.");
                    }
                    continue;
                }

                if (!scalars.TryAdd(currentKey, Unquote(value, currentKey)))
                {
                    throw new InvalidOperationException($"frontmatter key '{currentKey}' is declared more than once.");
                }
                continue;
            }

            if (currentKey == PackagingConstants.Outcomes.IngredientsKey)
            {
                var item = line.Trim();
                if (!item.StartsWith(ListItemPrefix, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"frontmatter line {index + 1}: each ingredient must be a single-line '- \"role | provides | packages\"' item.");
                }
                ingredients.Add(Unquote(item[ListItemPrefix.Length..].Trim(), PackagingConstants.Outcomes.IngredientsKey));
                continue;
            }

            if (currentKey is not null &&
                PackagingConstants.Outcomes.RequiredScalarKeys.Contains(currentKey, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"frontmatter key '{currentKey}' must be a single-line scalar.");
            }
        }

        if (!closed)
        {
            throw new InvalidOperationException("the YAML frontmatter block is not closed with '---'.");
        }

        return new RecipeFrontmatter(scalars, ingredients);
    }

    public static OutcomeIngredient ParseIngredient(string text)
    {
        var parts = text.Split(PackagingConstants.Outcomes.IngredientSeparator);
        if (parts.Length < 3)
        {
            throw new InvalidOperationException(
                $"ingredient '{text}' must have the form \"role | provides | packages\".");
        }

        var role = parts[0].Trim();
        var provides = string.Join(PackagingConstants.Outcomes.IngredientSeparator, parts[1..^1]).Trim();
        var packagesText = parts[^1].Trim();
        if (role.Length == 0 || provides.Length == 0 || packagesText.Length == 0)
        {
            throw new InvalidOperationException(
                $"ingredient '{text}' must name a role, what it provides, and its packages.");
        }

        var normalizedRole = NormalizeRole(role);
        if (packagesText.Contains(PackagingConstants.Outcomes.CombinedSeparator))
        {
            var combined = SplitIds(packagesText, PackagingConstants.Outcomes.CombinedSeparator);
            if (combined is not null)
            {
                return new OutcomeIngredient(normalizedRole, provides, combined, PackagingConstants.Outcomes.CombineAll, null);
            }
        }
        else
        {
            var alternatives = SplitIds(packagesText, PackagingConstants.Outcomes.AlternativeSeparator);
            if (alternatives is not null)
            {
                var combine = alternatives.Count == 1
                    ? PackagingConstants.Outcomes.CombineSingle
                    : PackagingConstants.Outcomes.CombineAny;
                return new OutcomeIngredient(normalizedRole, provides, alternatives, combine, null);
            }
        }

        var mentioned = PackageIdMention().Matches(packagesText)
            .Select(match => match.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new OutcomeIngredient(normalizedRole, provides, mentioned, PackagingConstants.Outcomes.CombineAny, packagesText);
    }

    public static bool IsPackageId(string value) => PackageIdToken().IsMatch(value);

    public static bool IsRequiredRole(string role) =>
        role == PackagingConstants.Outcomes.RoleOne || role == PackagingConstants.Outcomes.RoleOneOrMore;

    private static string NormalizeRole(string role)
    {
        var lowered = role.ToLowerInvariant();
        return lowered is PackagingConstants.Outcomes.RoleOne
            or PackagingConstants.Outcomes.RoleOneOrMore
            or PackagingConstants.Outcomes.RoleOptional
            ? lowered
            : role;
    }

    private static IReadOnlyList<string>? SplitIds(string text, char separator)
    {
        var parts = text.Split(separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts.All(IsPackageId)) return null;
        return parts.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string Unquote(string value, string key)
    {
        if (value.Length == 0) return value;
        if (value[0] == SingleQuote)
        {
            if (value.Length < 2 || value[^1] != SingleQuote)
            {
                throw new InvalidOperationException($"frontmatter key '{key}' has an unterminated single-quoted value.");
            }
            return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        if (value[0] != DoubleQuote) return value;
        if (value.Length < 2 || value[^1] != DoubleQuote || IsEscaped(value, value.Length - 1))
        {
            throw new InvalidOperationException($"frontmatter key '{key}' has an unterminated double-quoted value.");
        }

        var builder = new StringBuilder(value.Length);
        for (var index = 1; index < value.Length - 1; index++)
        {
            var character = value[index];
            if (character != Backslash || index + 1 >= value.Length - 1)
            {
                builder.Append(character);
                continue;
            }

            var escaped = value[++index];
            builder.Append(escaped switch
            {
                'n' => '\n',
                't' => '\t',
                _ => escaped
            });
        }

        return builder.ToString();
    }

    private static bool IsEscaped(string value, int position)
    {
        var backslashes = 0;
        for (var index = position - 1; index >= 0 && value[index] == Backslash; index--) backslashes++;
        return backslashes % 2 == 1;
    }

    [GeneratedRegex(@"^Sylin\.Koan\.[A-Za-z0-9.]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageIdToken();

    [GeneratedRegex(@"Sylin\.Koan\.[A-Za-z0-9.]*[A-Za-z0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex PackageIdMention();
}
