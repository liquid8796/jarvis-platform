# OAuth and MCP integration - 1.0.21

## Connection identity — 1.0.98

Call `jarvis__profile` or `jarvis__whoami` with `{}`, without `_jarvis`. The server resolves the account and enrolled device from validated OAuth credentials, not a caller-supplied ID. Profile discovery uses `_meta["openai/profile"] = true`; details are in the [API identity contract](API.md#oauth-connection-profile-and-identity--1098). The persisted enrollment UUID survives reconnect, refresh and display changes. Two devices under one account remain separate profiles.

The tools work with an offline or paused Agent and do not execute a local command. Invalid account/device/session arguments are rejected and audited without reflecting their values. Deploy server 1.0.98 and refresh client tool definitions to activate the feature; a source push alone does not update a running service. Profile metadata helps identify connections but is not a command to switch accounts automatically.

Regression coverage also checks paused Agents, deleted accounts, malformed Agent catalog metadata, and rejection audit entries that omit supplied selectors and profile contents. Device platform/version/last-seen are stored observations, not a fresh hardware scan.

## ChatGPT plugin setup

MCP URL: `https://jarvis-mcp.auto-hh3d.online/mcp` for the current OCI deployment.
Keep Authentication set to **OAuth**. In **Advanced OAuth settings**, use **Dynamic Client Registration (DCR)**.
The existing DCR endpoint is `/connect/register`; discovery now advertises it explicitly.
Use token endpoint authentication method **none** for this public client; this does not disable OAuth.
PKCE **S256** and the user's Jarvis sign-in/consent are still required. Request `mcp:tools offline_access`.
Do not select CIMD: Jarvis does not implement or advertise that client registration method.

The message "Enter a client ID to use a user-defined OAuth client" is a ChatGPT setup-form validation error.
A user-defined client needs a real registered OAuth client ID. DCR obtains that ID automatically.
An agent device ID, a `jra_` enrollment token, a username or a PFX password is not an OAuth client ID.
No client secret is generated for the public DCR clients implemented here.

## Exact callback approval

Copy the **Callback URL** shown in ChatGPT Advanced OAuth settings for this plugin instance.
An administrator must add that exact value to `Jarvis:OAuthRedirectUris` in the external server configuration.
Do not substitute a generic callback from old instructions, guess its suffix, or allow a domain wildcard.
The server continues to reject every non-allowlisted callback, including an unapproved chatgpt.com callback.
A successful discovery check does not prove that your new callback is already approved.

After the server metadata update, refresh/reopen the plugin form so ChatGPT can discover DCR again.
With the callback approved, select DCR, create/connect the plugin, sign in to Jarvis and consent to one owned device.
For manual/user-defined setup, register the same approved callback at `/connect/register` with
`token_endpoint_auth_method: "none"`, then use the returned `client_id` and leave the secret empty.

## Native clients: GitHub Copilot and Claude Code - 1.0.114

GitHub Copilot and Claude Code are native clients. Each one starts a listener on the user's own computer
and receives the OAuth callback there, on a port it picks at sign-in.

| Client | Callback it registers | Entry for `Jarvis:OAuthRedirectUris` |
| - | - | - |
| GitHub Copilot (app and CLI) | `http://127.0.0.1:{port}/` | `http://127.0.0.1/` |
| Claude Code | `http://localhost:{port}/callback` | `http://localhost/callback` |

A loopback entry without a port approves that callback on any port, as RFC 8252 section 7.3 requires for
native apps. Scheme, host, path and query must still match exactly, and only `http://127.0.0.1` and
`http://localhost` qualify. An entry that names a port, such as `http://127.0.0.1:33418/`, stays exact.
HTTPS callbacks are unchanged: they match exactly, including the port.

Every client that registers through one loopback entry shares one public client record, whatever port it
uses, so ports cannot be used to create unlimited records. The consent page names such a client by its
loopback host, for example `MCP client — 127.0.0.1`. The callback only reaches a program on the user's
own computer and the server cannot tell which one, so approve the consent only for a sign-in you started.

Add the entries to the external server configuration and restart only jarvis-mcp-server:

```json
"OAuthRedirectUris": [
  "https://chatgpt.com/connector_platform_oauth_redirect",
  "http://127.0.0.1/",
  "http://localhost/callback"
]
```

Then add the server in the client and sign in from it:

```powershell
copilot mcp add --transport http jarvis https://<origin>/mcp   # GitHub Copilot
claude mcp add --transport http jarvis https://<origin>/mcp    # Claude Code
```

In the GitHub Copilot app, choose Sign in on the server under Customize > Installed. In Claude Code, run
`/mcp` or `claude mcp login jarvis`. Sign in to Jarvis in the browser and choose which devices to authorize.

1.0.114 also corrects protected-resource discovery. `authorization_servers` now holds the issuer exactly
as the authorization server metadata publishes it, `https://<origin>/` with its trailing slash. It used to
hold the origin without the slash, and GitHub Copilot refused to sign in with "authorization server
advertised an issuer that does not match the URL its metadata was discovered from (RFC 8414 §3.3)".
The MCP TypeScript SDK 2.x, which current Claude Code versions use, rejected it the same way.

Protected-resource metadata also lists `offline_access` beside `mcp:tools`. A client that requests exactly
the advertised resource scopes, as the MCP TypeScript SDK 1.x does, then receives a refresh token instead
of having to sign in again each time the 10-minute access token expires.

If `Jarvis:PublicOrigin` changes, Jarvis 1.0.121 and later update the `/mcp` resource permission at
startup for existing DCR clients whose callbacks are still approved. Before this fix, a client reusing
its ID could get OpenIddict `ID2192` before Jarvis sign-in, even when it requested the new URL.
Start a fresh sign-in against the current MCP URL. You do not need to delete the client registration
or rotate credentials. Callback approval, PKCE and device consent still apply.

## Choosing a computer in ChatGPT

1. Enroll each PC under the same Jarvis account and give it a distinct name. In each Agent’s **Connection center**, enter the matching Device ID and enrollment token, then choose **Save & connect**. Confirm both computers show **Online** in Jarvis Control. If an enrollment shows **Not connected yet**, check the credentials on that PC. Use **Devices → Manage → Rotate token** on that enrollment if its token is lost or expired.
2. Reconnect the Jarvis connector and choose **All my enabled devices (current and future)** on the OAuth consent page. Existing single-device grants keep their original scope until the user explicitly authorizes the broader access. Refresh tool discovery if the client still shows a cached tool list.
3. In one chat, ask “Dùng máy Liquid để liệt kê các file trong workspace”; in another, ask the same for Chubb. The client can call `jarvis__list_devices({})` to discover IDs, names and online status. To use only Liquid, call `session__open({"device":"Liquid"})`. The top-level argument accepts the authorized name or ID for both grant types. The older `_jarvis.device` form also works in this tool. Later calls can use that chat’s `_jarvis.sessionHandle`. Duplicate names require a device ID. Each Agent applies its own local permissions and Arm/Pause state.

## Two clients on one computer

ChatGPT Web and a native OAuth client such as GitHub Copilot or Claude Code can both select the same enrolled PC and workspace. Connect one Jarvis Agent on that PC. In each chat, call `session__open` once and reuse the returned `_jarvis.sessionHandle`. New handles belong to the OAuth client that opened them. The handle is retained across requests and reconnects with that client. With an all-devices grant, pass `device` when opening the session.

An initialized MCP transport also gets an isolated context for ordinary calls without handles. A client that shares one transport between chats should open one explicit session per chat. For work that needs to survive transport teardown, keep an explicit session handle. A stateless client can open a session and pass its handle on subsequent calls.

For two concurrent terminal commands on the same workspace, install the Windows Agent for this release. In **Execution limits**, enable **Allow parallel shells in separate sessions**, choose **Save limits** and allow at least two concurrent calls and process jobs. With this option enabled, coordinate terminal commands that edit the same physical file. Desktop keyboard/mouse access and conflicting managed file edits remain serialized.

## Discovery and authorization

`/.well-known/oauth-protected-resource` and `/.well-known/oauth-protected-resource/mcp` identify `/mcp`
and the configured authorization server, named by its exact issuer. Anonymous POST /mcp returns 401 with a resource_metadata challenge.
Both `/.well-known/oauth-authorization-server` and `/.well-known/openid-configuration` include
registration_endpoint, authorization_endpoint, token_endpoint, PKCE S256 and token auth method none.
The OpenIddict 7.7 `HandleConfigurationRequestContext` handler adds the missing public-client metadata.
URLs are derived from the configured issuer, not request Host values. No CIMD support is claimed.
Discovery does not advertise openid: this flow returns MCP access/refresh grants, not an OIDC identity token.

DCR allows only exact configured redirect URIs and code/refresh grants. The one exception is the port of
a native client's loopback callback, described above. Registered IDs remain stable for
an exact callback set; changing a display name cannot create unlimited client IDs.
Consent requires the web cookie, CSRF validation and an owned enabled device. PKCE S256, mcp:tools and
the exact resource `https://<origin>/mcp` remain mandatory. Tokens preserve the consented device access and the account security stamp.
Access lifetime is 10 minutes; refresh lifetime is seven days subject to rolling tokens and revocation.
Neither query-string access tokens nor agent enrollment tokens authenticate MCP requests.

Connect each Agent and complete OAuth consent for the intended device or all enabled devices. That selected device's live manifest is the discovery source: newly advertised capabilities default to **Auto** and do not require an Import/Enable pass. **Hidden** is the explicit deny state. Empty `tools/list` is not an OAuth client registration failure.

Initialize-based clients advertise `tools.listChanged=true` and can refresh direct definitions when `notifications/tools/list_changed` arrives. Regardless of refresh support, the permanent `jarvis__tool_search` and `jarvis__tool_call` tools remain available so a session can discover and invoke capabilities added after it started. Server 1.0.90 also removes policy rows for capabilities no enrolled device advertises and blocks centrally retired IDs, so stale database metadata cannot keep an old direct or generic tool callable.

## Verification

```powershell
.\scripts\Verify-OAuthDiscovery.ps1 -Origin 'https://jarvis-mcp.auto-hh3d.online' -ExpectedVersion '1.0.121'
```

This uses only public GET requests to check metadata/TLS. It creates no clients/tokens and does not call /mcp.
Tests exercise discovery -> DCR -> consent -> PKCE token -> authenticated MCP initialize/tools/list
against an isolated server fixture. Actual ChatGPT linking still requires the user's callback and consent.

## References

- OpenAI plugin authentication and client registration: https://developers.openai.com/plugins/build/auth
- OpenIddict ASP.NET Core integration: https://documentation.openiddict.com/integrations/aspnet-core.html
- Version-specific API: installed OpenIddict.Server 7.7.0 XML docs and integration tests in this repository.
- See `docs/BUILD-STATUS.md` and `artifacts/verification/oauth-discovery/` for the executed checks.

## Production callback configuration - 2026-09-15

The user supplied the exact callback `https://chatgpt.com/connector_platform_oauth_redirect`.
It was added to external `Jarvis:OAuthRedirectUris` on jarvis01; the prior allowlist was empty.
A private backup was retained on the VM. File ownership/mode and all other configuration were preserved.
Only jarvis-mcp-server was restarted. No application binary was changed; deployed version remains 1.0.20.

Public HTTPS verification completed:
- DCR `/connect/register`: 201 for the supplied callback; public client has no client secret.
- Authorization with that client, callback, resource and S256: 302 to Jarvis login; callback preserved.
- An unapproved callback path: 400 invalid_redirect_uri.
- Anonymous MCP initialize: 401 with resource_metadata challenge.
- Health: 200, status ok, version 1.0.20.

Registered public client ID: `jarvis_4eeeeff9eaf59af2bc113a937cbf8c58f0a0217c6e5fc1b000617bc955bfa06c`.
DCR may register/reuse the client automatically; manual setup may use this ID with token auth `none`.
The user must still complete Jarvis sign-in and device consent inside ChatGPT.
No production user login, access/refresh token issuance or computer tool execution was performed by this check.
Evidence: `artifacts/verification/oauth-callback/verification.json` and `public-client.json` (public metadata only).

## Consent button navigation repair - 1.0.21

Symptom: repeatedly selecting Authorize appears to stay on the same consent page.
Production logs showed authorization responses without a following token exchange.
The consent document inherited `form-action 'self'`. Chromium applies this directive
not only to the same-origin form POST, but also to the subsequent cross-origin redirect.
An HTTP client can receive a valid 302 while the browser refuses that redirect.

BrowserContentSecurityPolicy keeps the original default policy on ordinary routes.
Only an authenticated consent document gets the selected, registered and configured
callback origin appended to form-action. For the configured ChatGPT callback this is
`form-action 'self' https://chatgpt.com`. OpenIddict still checks the exact callback path;
the CSP origin is not a replacement for OAuth redirect URI validation.
No wildcard, global policy removal, inline-script exception, CSRF bypass or client change
is needed. PKCE, device ownership, resource binding and callback registration are unchanged.

After deploying this fix, close the old consent tab and start Connect again in ChatGPT.
An already loaded document retains its old CSP; clicking its button repeatedly will not
fetch the new policy. Use a fresh flow to avoid old or expired OAuth state/code values.
Do not rotate client ID, device token, account password or signing keys for this issue.

### Repeat the browser regression locally

From the repository root, with packages already restored and an installed Chrome or Edge:

```powershell
$folder = Join-Path (Get-Location) 'artifacts/verification/oauth-consent-navigation'
New-Item -ItemType Directory -Force $folder | Out-Null
$env:JARVIS_CONSENT_BROWSER_FIXTURE = Join-Path $folder 'consent-browser-fixture.json'
dotnet test tests/Jarvis.Server.Tests -c Release --no-restore
Remove-Item Env:\JARVIS_CONSENT_BROWSER_FIXTURE
python scripts/Verify-ConsentNavigation.py --fixture "$folder/consent-browser-fixture.json" --browser 'C:\Program Files\Google\Chrome\Application\chrome.exe' --output "$folder/chrome-navigation.json"
```

The optional fixture contains rendered ASP.NET consent HTML with hidden values redacted.
The Python harness needs `websockets` and launches a new isolated headless browser profile.
It uses synthetic loopback redirects to verify browser enforcement, not production accounts.
It verifies the old policy blocks navigation, the patched policy allows Authorize and Cancel,
and a different unapproved origin is still blocked. No CSP/browser sandbox check is disabled.
The separate integration tests exercise actual code/PKCE/token/MCP behavior in the server fixture.

CSP reference: https://www.w3.org/TR/CSP3/#directive-form-action

## Tool publication policy - 1.0.88

In Tool catalog, Select all selects the current search results (or all tools with an empty search). Checkboxes also support individual selection. **Use automatic** follows the selected device's live descriptor, **Publish selected** keeps explicit public metadata while the capability exists, and **Hide selected** blocks direct listing, generic gateway calls and task use. A changed/missing policy row rejects the whole batch; refresh the admin page before retrying. Read-only users never see these controls. `Import installed` is now only an optional metadata mirror for the admin UI, not a prerequisite for runtime discovery.

Arm control on Agent 1.0.22 has no 30-minute expiry. The in-memory choice lasts until manual Pause/Disconnect/Exit, survives transient reconnects without replaying jobs, and is never persisted across application restarts. OAuth token lifetimes, device tokens and per-call deadlines are independent and unchanged.
