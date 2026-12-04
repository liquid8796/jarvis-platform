using Jarvis.McpServer.Security;
namespace Jarvis.McpServer.Infrastructure;
public sealed class JarvisOptions
{
    public string PublicOrigin { get; set; } = "http://localhost:18765";
    public string? AgentOrigin { get; set; }
    public string DataDirectory { get; set; } = "data";
    public bool AllowRegistration { get; set; } = true;
    public bool AutoApproveRegistration { get; set; }
    public int ToolTimeoutSeconds { get; set; } = 120;
    public string[] OAuthRedirectUris { get; set; } = [];
    public string Resource => PublicOrigin.TrimEnd('/') + "/mcp";
    public Uri Issuer => new(PublicOrigin.TrimEnd('/') + "/");
    public string AgentServerUrl => AgentOrigin ?? PublicOrigin;
    public void Validate(bool development)
    {
        PublicOrigin = NormalizeOrigin(PublicOrigin, nameof(PublicOrigin), development);
        if (AgentOrigin is not null) AgentOrigin = NormalizeOrigin(AgentOrigin, nameof(AgentOrigin), development);
        if (ToolTimeoutSeconds is < 5 or > 240) throw new InvalidOperationException("Tool timeout must be 5..240 seconds.");
        if (OAuthRedirectUris.Length > 16 || OAuthRedirectUris.Distinct(StringComparer.Ordinal).Count() != OAuthRedirectUris.Length)
            throw new InvalidOperationException("Configure no more than 16 unique exact callback URIs.");
        foreach (var redirect in OAuthRedirectUris)
        {
            var uri = new Uri(redirect, UriKind.Absolute);
            // A native client can only receive its callback on its own loopback interface (RFC 8252).
            var loopback = uri.Scheme == "http" && (OAuthRedirectPolicy.IsLoopback(redirect) || (development && uri.IsLoopback));
            if (uri.Fragment.Length != 0 || uri.UserInfo.Length != 0 || (uri.Scheme != "https" && !loopback))
                throw new InvalidOperationException("OAuth callbacks must be exact HTTPS URIs, or http://127.0.0.1 or http://localhost callbacks of native clients.");
        }
    }
    private static string NormalizeOrigin(string value, string name, bool development)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin) ||
            origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.AbsolutePath != "/")
            throw new InvalidOperationException($"Jarvis:{name} must be an origin without path, query, fragment or credentials.");
        if (origin.Scheme != "https" && !(development && origin.Scheme == "http" && origin.IsLoopback))
            throw new InvalidOperationException($"Jarvis:{name} requires HTTPS, except for loopback development.");
        return value.TrimEnd('/');
    }
}
