using System.Diagnostics.CodeAnalysis;

namespace Koan.Core.Http;

/// <summary>
/// The one reading of "is this text an absolute http or https address". <see cref="Uri.TryCreate(string, UriKind, out Uri)"/>
/// with <see cref="UriKind.Absolute"/> is not that question: on Unix it parses a rooted path such as <c>/auth/token</c>
/// as an absolute <c>file:</c> address, so the same text is relative on Windows and absolute on Linux. Code that
/// decides between "a URL elsewhere" and "a path in this application" asks here, and gets the same answer everywhere.
/// </summary>
public static class HttpAddress
{
    /// <summary>True when <paramref name="value"/> is an absolute address whose scheme is http or https.</summary>
    public static bool TryAbsolute([NotNullWhen(true)] string? value, [NotNullWhen(true)] out Uri? address)
    {
        if (!string.IsNullOrWhiteSpace(value)
            && Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            address = parsed;
            return true;
        }

        address = null;
        return false;
    }

    /// <summary>True when <paramref name="value"/> is an absolute http or https address.</summary>
    public static bool IsAbsolute([NotNullWhen(true)] string? value) => TryAbsolute(value, out _);
}
