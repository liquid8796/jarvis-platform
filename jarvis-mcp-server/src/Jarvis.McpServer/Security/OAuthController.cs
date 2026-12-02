using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Jarvis.McpServer.Infrastructure;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
namespace Jarvis.McpServer.Security;

public sealed class OAuthController(AppDbContext db, JarvisOptions options, IOpenIddictApplicationManager clients,
    IAntiforgery antiforgery) : Controller
{
    private const string AllDevicesChoice = "@all";
    private static readonly HashSet<string> LocalFormFields = new(StringComparer.OrdinalIgnoreCase)
        { "decision", "deviceId", "__RequestVerificationToken" };

    [HttpGet("/connect/authorize")]
    public async Task<IActionResult> Consent(CancellationToken ct)
    {
        var request = OpenIddictServerAspNetCoreHelpers.GetOpenIddictServerRequest(HttpContext) ?? throw new InvalidOperationException("Missing OAuth request.");
        if (!ValidResource(request) || !request.GetScopes().Contains(CurrentAccess.Scope)) return BadRequest("Expected resource and mcp:tools scope.");
        if (User.Identity?.IsAuthenticated != true)
            return Redirect("/?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));
        var user = await CurrentAccess.RequireAsync(User, db, false, ct);
        var devices = await db.Devices.AsNoTracking().Where(d => d.OwnerId == user.Id && d.Enabled)
            .OrderBy(d => d.Name).ThenBy(d => d.Id).Select(d => new { d.Id, d.Name }).ToListAsync(ct);
        var client = await clients.FindByClientIdAsync(request.ClientId!, ct);
        if (client is null) return BadRequest("Unknown OAuth client.");
        if (string.IsNullOrEmpty(request.RedirectUri) ||
            !await clients.ValidateRedirectUriAsync(client, request.RedirectUri, ct))
            return BadRequest("Invalid OAuth client callback.");
        // Set this on the originating consent document, before the browser submits.
        // A same-origin POST can then follow its verified cross-origin OAuth redirect.
        Response.Headers.ContentSecurityPolicy = BrowserContentSecurityPolicy.ForOAuthConsent(
            request.RedirectUri, options.OAuthRedirectUris);
        string E(string? value) => HtmlEncoder.Default.Encode(value ?? "");
        var token = antiforgery.GetAndStoreTokens(HttpContext);
        var choices = string.Join("", devices.Select(d => $"<option value=\"{E(d.Id)}\">{E(d.Name)}</option>"));
        if (devices.Count != 0)
            choices += $"<option value=\"{AllDevicesChoice}\">All my enabled devices (current and future)</option>";
        var name = await clients.GetDisplayNameAsync(client, ct) ?? request.ClientId!;
        var badge = name.Length > 0 && char.IsLetterOrDigit(name[0]) ? char.ToUpperInvariant(name[0]).ToString() : "?";
        // OpenIddict extracts POST parameters from the form, not the action query string.
        // Preserve repeated values and HTML-encode both names and values. Local controls
        // are generated below and must never be supplied by the authorization query.
        var parameters = string.Join("", Request.Query
            .Where(p => !LocalFormFields.Contains(p.Key))
            .SelectMany(p => p.Value.Select(value =>
                $"<input type=\"hidden\" name=\"{E(p.Key)}\" value=\"{E(value)}\">")));
        var html = $$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <meta name="color-scheme" content="dark light"><title>Authorize · Jarvis Control</title>
        <link rel="icon" href="/favicon.svg" type="image/svg+xml"><link rel="stylesheet" href="/styles.css"></head>
        <body><main class="auth-shell"><section class="auth-card consent-card">
        <div class="consent-brand" aria-hidden="true"><div class="brand-orb">J</div><span class="consent-link"></span><div class="client-badge">{{E(badge)}}</div></div>
        <p class="eyebrow">SECURE CONNECTION</p>
        <h1>Connect your workspace.</h1><p>Choose the computers <strong>{{E(name)}}</strong> can use with your Jarvis account.</p>
        <ul class="consent-perms"><li>Read and edit files in your workspace</li><li>Run commands and processes</li><li>Control your browser and desktop apps</li></ul>
        <div class="notice">The agent still requires your local approval for sensitive actions.
        Never authorize a client you do not recognize.</div>
        <form method="post" action="{{E(Request.Path)}}">
        {{parameters}}
        <input type="hidden" name="__RequestVerificationToken" value="{{E(token.RequestToken)}}">
        <label>Allow access to<select name="deviceId" required>{{choices}}</select></label>
        <p class="muted small">Choose one computer to limit this connection to it. Choosing all devices lets this client target any enabled computer on your account, including devices you enroll later.</p>
        {{(devices.Count == 0 ? "<p class=\"form-error\">No enabled device yet. Enroll a device in Jarvis Control first, then try again.</p>" : "")}}
        <div class="button-row"><button name="decision" value="allow" class="primary" {{(devices.Count == 0 ? "disabled" : "")}}>Authorize access</button>
        <button name="decision" value="deny" formnovalidate>Cancel</button></div></form>
        <p class="muted small">Access tokens expire in 10 minutes. Disabling a device stops access to that computer. Disabling your account stops access to all devices.</p></section></main></body></html>
        """;
        Response.Headers.CacheControl = "no-store";
        return Content(html, "text/html");
    }
    [HttpPost("/connect/authorize"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Accept([FromForm] string decision, [FromForm] string? deviceId, CancellationToken ct)
    {
        var request = OpenIddictServerAspNetCoreHelpers.GetOpenIddictServerRequest(HttpContext) ?? throw new InvalidOperationException("Missing OAuth request.");
        if (decision != "allow") return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var user = await CurrentAccess.RequireAsync(User, db, false, ct);
        if (!ValidResource(request) || !request.GetScopes().Contains(CurrentAccess.Scope)) return BadRequest("Invalid resource/scope.");
        if (Request.Form["deviceId"].Count != 1 || Request.Form["decision"].Count != 1)
            return BadRequest("Choose exactly one device access option.");
        var allDevices = deviceId == AllDevicesChoice;
        if (!await db.Devices.AnyAsync(d => d.OwnerId == user.Id && d.Enabled && (allDevices || d.Id == deviceId), ct))
            return BadRequest("Select your own enabled device.");
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, user.Id);
        if (allDevices) identity.SetClaim(CurrentAccess.AllDevicesClaim, CurrentAccess.AllDevicesValue);
        else identity.SetClaim(CurrentAccess.DeviceClaim, deviceId);
        identity.SetClaim(CurrentAccess.StampClaim, user.SecurityStamp);
        identity.SetScopes(request.GetScopes().Where(s => s is CurrentAccess.Scope or Scopes.OfflineAccess));
        identity.SetResources(options.Resource);
        identity.SetDestinations(_ => [Destinations.AccessToken]);
        return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
    [HttpPost("/connect/token"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> Exchange(CancellationToken ct)
    {
        var request = OpenIddictServerAspNetCoreHelpers.GetOpenIddictServerRequest(HttpContext) ?? throw new InvalidOperationException("Missing OAuth request.");
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType()) return BadRequest("Unsupported grant.");
        // Clients can omit resource on refresh. They may never replace the resource bound to the grant.
        if (request.GetResources().Length != 0 && !ValidResource(request)) return BadRequest("Invalid resource.");
        var result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (result.Principal is null) return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var id = result.Principal.GetClaim(Claims.Subject);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        var access = CurrentAccess.ReadDeviceAccess(result.Principal);
        if (user?.Status != "active" || user.SecurityStamp is null || user.SecurityStamp != result.Principal.GetClaim(CurrentAccess.StampClaim) ||
            access is null || (!access.Value.AllDevices &&
            !await db.Devices.AnyAsync(d => d.Id == access.Value.BoundDeviceId && d.OwnerId == id && d.Enabled, ct)))
            return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        return SignIn(result.Principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
    private bool ValidResource(OpenIddictRequest request) => request.GetResources().Length == 1 && request.GetResources()[0] == options.Resource;

    public sealed record Registration(string[]? Redirect_uris, string? Client_name, string? Token_endpoint_auth_method,
        string[]? Grant_types, string[]? Response_types);
    [HttpPost("/connect/register"), IgnoreAntiforgeryToken, EnableRateLimiting("registration")]
    public async Task<IActionResult> Register([FromBody] Registration registration, CancellationToken ct)
    {
        var redirects = registration.Redirect_uris ?? [];
        var approved = redirects.Select(r => OAuthRedirectPolicy.Approve(r, options.OAuthRedirectUris)).ToArray();
        if (redirects.Length is < 1 or > 4 || approved.Contains(null))
            return BadRequest(new { error = "invalid_redirect_uri", error_description = "Administrator must allowlist the exact OAuth callback first." });
        if (registration.Token_endpoint_auth_method is not (null or "none") ||
            registration.Grant_types?.Any(g => g is not ("authorization_code" or "refresh_token")) == true ||
            registration.Response_types?.Any(r => r != "code") == true)
            return BadRequest(new { error = "invalid_client_metadata" });
        // An exact callback set identifies a public client. A caller cannot create unlimited records by changing display names.
        // A native client is identified by its approving entries, not by the port it happens to listen on.
        var callbacks = approved.Select(entry => entry!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var fingerprint = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join("\n", callbacks)))).ToLowerInvariant();
        var clientId = "jarvis_" + fingerprint;
        var existing = await clients.FindByClientIdAsync(clientId, ct);
        if (existing is null)
        {
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = clientId, ClientType = ClientTypes.Public, ConsentType = ConsentTypes.Explicit,
                // OpenIddict accepts any port on a native client's loopback callback registered without one.
                ApplicationType = callbacks.Any(OAuthRedirectPolicy.IsAnyPortLoopback) ? ApplicationTypes.Native : null,
                DisplayName = "MCP client — " + new Uri(redirects[0]).Host
            };
            foreach (var uri in callbacks) descriptor.RedirectUris.Add(new Uri(uri));
            descriptor.Permissions.UnionWith([Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
                Permissions.Endpoints.Revocation, Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code, Permissions.Prefixes.Scope + CurrentAccess.Scope,
                Permissions.Prefixes.Resource + options.Resource]);
            descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
            await clients.CreateAsync(descriptor, ct);
        }
        Response.Headers.CacheControl = "no-store";
        return StatusCode(201, new { client_id = clientId, client_name = registration.Client_name ?? "MCP client", redirect_uris = redirects,
            token_endpoint_auth_method = "none", grant_types = new[] { "authorization_code", "refresh_token" }, response_types = new[] { "code" } });
    }
}





