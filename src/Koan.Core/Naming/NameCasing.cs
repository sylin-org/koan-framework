namespace Koan.Core.Naming;

/// <summary>The case rule of a name grammar (core layer 5.7): how an issued name's readable part is cased.</summary>
public enum NameCasing
{
    AsIs = 0,
    Lower,
    Upper,
    Pascal,
    Camel,
    Snake,
    Kebab
}

/// <summary>The case rule, applied.</summary>
public static class NameCasingRule
{
    extension(NameCasing casing)
    {
        /// <summary><paramref name="value"/> under this case rule; words split at <c>_</c>, <c>-</c>, space and an upper-case letter.</summary>
        public string Apply(string value) => casing switch
        {
            NameCasing.AsIs => value,
            NameCasing.Lower => value.ToLowerInvariant(),
            NameCasing.Upper => value.ToUpperInvariant(),
            NameCasing.Snake => Delimited(value, '_'),
            NameCasing.Kebab => Delimited(value, '-'),
            NameCasing.Pascal => PascalOrCamel(value, pascal: true),
            NameCasing.Camel => PascalOrCamel(value, pascal: false),
            _ => value
        };
    }

    private static string PascalOrCamel(string input, bool pascal)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var parts = Words(input);
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (i == 0 && !pascal) parts[i] = p[..1].ToLowerInvariant() + p[1..];
            else parts[i] = p[..1].ToUpperInvariant() + p[1..].ToLowerInvariant();
        }
        return string.Concat(parts);
    }

    private static string Delimited(string input, char separator)
    {
        var parts = Words(input);
        for (var i = 0; i < parts.Count; i++) parts[i] = parts[i].ToLowerInvariant();
        return string.Join(separator, parts);
    }

    private static List<string> Words(string input)
    {
        var list = new List<string>();
        var sb = new System.Text.StringBuilder();
        foreach (var ch in input)
        {
            if (ch == '_' || ch == '-' || ch == ' ')
            {
                if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
            }
            else if (char.IsUpper(ch) && sb.Length > 0)
            {
                list.Add(sb.ToString()); sb.Clear(); sb.Append(ch);
            }
            else sb.Append(ch);
        }
        if (sb.Length > 0) list.Add(sb.ToString());
        return list;
    }
}
