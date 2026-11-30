namespace Jarvis.McpServer.Security;

/// <summary>Decides whether the administrator's allowlist approves an OAuth callback.
/// An identical entry approves a callback. A native client receives its callback on a loopback
/// port it picks at sign-in, so a loopback entry without a port approves that callback on any
/// port (RFC 8252 section 7.3). Scheme, host, path and query still have to be identical.</summary>
public static class OAuthRedirectPolicy
{
    private static readonly string[] LoopbackOrigins = ["http://127.0.0.1", "http://localhost"];

    /// <summary>Returns the allowlist entry that approves the callback, or null.</summary>
    public static string? Approve(string? redirect, IEnumerable<string> allowlist)
    {
        if (string.IsNullOrEmpty(redirect)) return null;
        var anyPort = WithoutPort(redirect);
        return allowlist.FirstOrDefault(entry => string.Equals(entry, redirect, StringComparison.Ordinal) ||
            (anyPort is not null && string.Equals(entry, anyPort, StringComparison.Ordinal)));
    }

    /// <summary>True for an entry that approves a native client's callback on any port.</summary>
    public static bool IsAnyPortLoopback(string entry) =>
        LoopbackOrigins.Any(origin => entry.StartsWith(origin + "/", StringComparison.Ordinal));

    /// <summary>True for a callback on the loopback interface, with or without a port.</summary>
    public static bool IsLoopback(string redirect) => IsAnyPortLoopback(redirect) || WithoutPort(redirect) is not null;

    /// <summary>"http://127.0.0.1:49152/cb" becomes "http://127.0.0.1/cb". Null unless the value is exactly
    /// a loopback origin, a port and a path, so a lookalike host is never read as loopback.</summary>
    private static string? WithoutPort(string redirect)
    {
        foreach (var origin in LoopbackOrigins)
        {
            if (!redirect.StartsWith(origin + ":", StringComparison.Ordinal)) continue;
            var rest = redirect.AsSpan(origin.Length + 1);
            var digits = rest.IndexOf('/');
            return digits is >= 1 and <= 5 && rest[0] != '0' && !rest[..digits].ContainsAnyExcept("0123456789") &&
                   int.Parse(rest[..digits]) <= 65535
                ? string.Concat(origin, rest[digits..])
                : null;
        }
        return null;
    }
}
