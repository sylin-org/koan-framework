using System.Text.Json.Nodes;

namespace Koan.Web.Auth.Infrastructure;

internal static class UserInfoMapper
{
    // Maps roles, permissions, and extra claims from a UserInfo JsonObject
    public static (string[] Roles, string[] Permissions, List<KeyValuePair<string, string>> Extras) Map(JsonObject? user)
    {
        if (user is null) return ([], [], new());

        var rolesArr = user["roles"] as JsonArray;
        var permsArr = user["permissions"] as JsonArray;
        var claimsObj = user["claims"] as JsonObject;

        var roles = rolesArr is not null
            ? rolesArr.Select(AsString)
                      .Where(static s => !string.IsNullOrWhiteSpace(s))
                      .Select(static s => s!)
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .ToArray()
            : [];

        var perms = permsArr is not null
            ? permsArr.Select(AsString)
                      .Where(static s => !string.IsNullOrWhiteSpace(s))
                      .Select(static s => s!)
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .ToArray()
            : [];

        var extras = new List<KeyValuePair<string, string>>();
        if (claimsObj is not null)
        {
            foreach (var prop in claimsObj)
            {
                if (prop.Value is JsonArray arr)
                {
                    foreach (var v in arr)
                    {
                        var s = AsString(v);
                        if (!string.IsNullOrWhiteSpace(s)) extras.Add(new(prop.Key, s));
                    }
                }
                else
                {
                    var s = AsString(prop.Value);
                    if (!string.IsNullOrWhiteSpace(s)) extras.Add(new(prop.Key, s));
                }
            }
        }

        return (roles, perms, extras);
    }

    private static string? AsString(JsonNode? node)
        => node switch
        {
            null => null,
            JsonValue jv when jv.TryGetValue<string>(out var s) => s,
            JsonValue jv => jv.ToString(),
            _ => node.ToJsonString()
        };
}
