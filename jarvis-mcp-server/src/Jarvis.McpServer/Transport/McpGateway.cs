using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.McpServer.Application;
using Jarvis.McpServer.Domain;
using Jarvis.McpServer.Infrastructure;
using Jarvis.McpServer.Security;
using Jarvis.Protocol;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using OpenIddict.Abstractions;
using SdkServer = ModelContextProtocol.Server.McpServer;

namespace Jarvis.McpServer.Transport;

/// <summary>
/// Selected-device live-schema adapter. Direct tools are dynamic; permanent search/call gateways keep
/// capabilities usable even when a client has not refreshed a changed tools/list yet.
/// </summary>
public sealed class McpGateway(
    AppDbContext db,
    IAgentRouter router,
    IAuditWriter audit,
    IHttpContextAccessor http,
    AgentTaskService tasks,
    McpSessionContext sessions,
    ApplicationSessionDeletionStore sessionDeletions,
    DeviceToolCatalog deviceTools,
    ConnectionIdentityService identityService)
{
    private HttpContext Http => http.HttpContext ?? throw new InvalidOperationException("MCP HTTP request required.");

    public async Task<ListToolsResult> ListAsync(CancellationToken ct)
    {
        var grant = await CurrentAccess.RequireMcpGrantAsync(Http, db, ct);
        var allDevices = grant.AllDevices;
        var catalogs = await deviceTools.ResolveManyAsync(grant.User.Id, grant.Devices.Select(d => d.Id).ToArray(), ct);
        var byDevice = catalogs.Values;
        var scoped = byDevice.Any(catalog => catalog.Any(t => t.Descriptor.Id == "session.open"));
        var direct = DirectTools(byDevice, allDevices);
        var tools = direct.Values.Select(tool => PublicTool(
            tool.PublicDescriptor, tool.PublicName, tool.Description, scoped, allDevices)).ToList();
        tools.AddRange(DynamicAgentToolGateway.List(scoped, sessions, allDevices));
        tools.AddRange(McpIdentityTools.List(allDevices));

        // Session/workspace lifecycle tools bypass administrator aliases.
        if (scoped)
        {
            var lifecycle = byDevice.Where(catalog => catalog.Any(t => t.Descriptor.Id == "session.open"))
                .SelectMany(catalog => catalog.Where(t => AgentSessionRules.IsTool(t.Descriptor.Id) && t.Descriptor.Id != "session.close"));
            foreach (var group in lifecycle.GroupBy(t => t.Descriptor.Id, StringComparer.Ordinal))
            {
                var tool = group.First().Descriptor;
                tools.Add(PublicTool(tool, tool.Id.Replace(".", "__", StringComparison.Ordinal), tool.Description, true, allDevices));
            }
        }

        if (grant.Devices.Any(device => tasks.SupportsTasks(grant.User.Id, device.Id)))
        {
            foreach (var tool in AgentTaskMcpTools.List())
            {
                if (scoped || allDevices) tool.InputSchema = sessions.AugmentSchema(tool.InputSchema, required: false, allDevices);
                tools.Add(tool);
            }
        }

        return new ListToolsResult { Tools = tools.OrderBy(t => t.Name, StringComparer.Ordinal).ToList() };
    }

    private static IReadOnlyDictionary<string, ResolvedDeviceTool> DirectTools(
        IEnumerable<IReadOnlyList<ResolvedDeviceTool>> catalogs, bool allDevices)
    {
        // If a public alias has an ambiguous or conflicting definition across PCs, the client
        // must use per-device search and canonical tool_call, even with a stale cached tools/list.
        var direct = new Dictionary<string, ResolvedDeviceTool>(StringComparer.Ordinal);
        var candidates = catalogs.SelectMany(catalog => catalog.Where(IsDirectVisible)
            .GroupBy(t => t.PublicName, StringComparer.Ordinal));
        foreach (var group in candidates.GroupBy(local => local.Key, StringComparer.Ordinal))
        {
            if (group.Any(local => local.Count() != 1)) continue;
            var definitions = group.Select(local => local.Single()).ToArray();
            var first = definitions[0];
            if (allDevices && (UsesReservedMetadata(first.Descriptor) || definitions.Skip(1).Any(t => !Compatible(first, t)))) continue;
            direct.Add(group.Key, first);
        }
        return direct;
    }

    private static bool UsesReservedMetadata(ToolDescriptor tool) =>
        tool.InputSchema.TryGetProperty("properties", out var props) && props.TryGetProperty("_jarvis", out _);

    private static bool Compatible(ResolvedDeviceTool left, ResolvedDeviceTool right) =>
        left.Descriptor.Id == right.Descriptor.Id && left.Descriptor.ReadOnly == right.Descriptor.ReadOnly &&
        left.Descriptor.Sensitive == right.Descriptor.Sensitive && left.Description == right.Description &&
        JsonElement.DeepEquals(left.Descriptor.InputSchema, right.Descriptor.InputSchema);

    private Tool PublicTool(ToolDescriptor descriptor, string name, string description, bool scoped, bool allDevices)
    {
        var requiresSession = scoped && descriptor.Id != "session.open" && AgentSessionRules.IsTool(descriptor.Id);
        var contextHint = !scoped || descriptor.Id == "session.open" ? "" : requiresSession
            ? " Requires this chat's _jarvis.sessionHandle returned by session__open."
            : " Optionally include this chat's _jarvis.sessionHandle for explicit session workspace and ownership.";
        var title = McpToolMetadata.TitleFor(name);
        return new()
        {
            Name = name,
            Title = title,
            Description = descriptor.Id == "session.open"
                ? "Open this chat on the PC requested by the user. Pass device as its exact enrolled name or ID from jarvis__list_devices. " + description
                : description + contextHint,
            InputSchema = scoped || allDevices ? sessions.AugmentSchema(descriptor.InputSchema, requiresSession, allDevices, descriptor.Id == "session.open") : descriptor.InputSchema,
            OutputSchema = McpOutputSchemas.ToolReply,
            Annotations = new ToolAnnotations
            {
                Title = title,
                ReadOnlyHint = descriptor.ReadOnly,
                DestructiveHint = !descriptor.ReadOnly,
                OpenWorldHint = true
            }
        };
    }

    public async Task<CallToolResult> CallAsync(CallToolRequestParams request, CancellationToken ct, SdkServer? transport = null)
    {
        var grant = await CurrentAccess.RequireMcpGrantAsync(Http, db, ct);
        var user = grant.User;
        var clientId = Http.User.GetClaim(OpenIddictConstants.Claims.ClientId) ?? Http.User.GetPresenters().SingleOrDefault();
        if (ConnectionIdentityToolNames.IsReserved(request.Name))
        {
            var invalid = request.Arguments is { Count: > 0 };
            await audit.WriteAsync(new()
            {
                UserId = user.Id, DeviceId = grant.AllDevices ? null : grant.Devices.Single().Id, Action = "tool." + request.Name,
                Outcome = invalid ? "rejected:INVALID_ARGUMENTS" : "completed", CorrelationId = Guid.NewGuid().ToString("N")
            }, ct);
            if (invalid) return McpIdentityTools.InvalidArguments();
            if (grant.AllDevices || request.Name == ConnectionIdentityToolNames.ListDevices)
            {
                var devices = grant.Devices.Select(d => new RoutableDevice(d.Id, d.Name, router.IsOnline(user.Id, d.Id))).ToList();
                return request.Name == ConnectionIdentityToolNames.ListDevices ? McpIdentityTools.Devices(devices) :
                    McpIdentityTools.AccountIdentity(request.Name, user, devices, identityService.Server);
            }
            return McpIdentityTools.Result(request.Name, await identityService.ReadAsync(user.Id, grant.Devices.Single().Id, ct));
        }
        var arguments = JsonSerializer.SerializeToElement(
            request.Arguments ?? new Dictionary<string, JsonElement>(), WireJson.Options);
        if (arguments.GetRawText().Length > 262144)
            return Error("Tool arguments exceed 256 KiB.", request.Name);

        ExtractedMcpSession? targetContext = null;
        CurrentAccess.DeviceIdentity device;
        try
        {
            var openingSession = request.Name == "session__open";
            if (grant.AllDevices || openingSession)
            {
                targetContext = sessions.Extract(arguments, selectDevice: true, openingSession: openingSession);
                var boundId = targetContext.SessionHandle is null ? null : sessions.DeviceFromHandle(user.Id, targetContext.SessionHandle, clientId);
                var selector = targetContext.OpenDevice ?? targetContext.Device;
                // Only an already single-device grant supplies its own default. Each explicit
                // name, ID or handle must resolve within the same consented set and agree.
                device = !grant.AllDevices && selector is null && boundId is null
                    ? grant.Devices.Single()
                    : SelectTarget(grant.Devices, selector, boundId);
                if (targetContext.OpenDevice is not null && targetContext.Device is not null &&
                    SelectTarget(grant.Devices, targetContext.Device, boundId).Id != device.Id)
                    throw new AgentRequestException("DEVICE_CONFLICT", "device and _jarvis.device identify different PCs. No session was opened.");
            }
            else
            {
                if (arguments.TryGetProperty("_jarvis", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
                    metadata.TryGetProperty("device", out _))
                    throw new AgentRequestException("DEVICE_BOUND", "This OAuth connection is bound to one computer. Authorize all devices to use _jarvis.device.");
                device = grant.Devices.Single();
            }
        }
        catch (AgentRequestException ex)
        {
            await audit.WriteAsync(new() { UserId = user.Id, Action = "tool." + request.Name,
                Outcome = "rejected:" + ex.Code, CorrelationId = Guid.NewGuid().ToString("N") }, ct);
            return Error(ex.Message, request.Name, ex.Code);
        }
        IReadOnlyDictionary<string, ResolvedDeviceTool>? accountDirect = null;
        IReadOnlyList<ResolvedDeviceTool> resolved;
        if (grant.AllDevices && !AgentSessionRules.IsPublicTool(request.Name) && !RemoteTaskRules.IsReservedName(request.Name)
            && !DynamicAgentToolGateway.IsCall(request.Name))
        {
            var catalogs = await deviceTools.ResolveManyAsync(user.Id, grant.Devices.Select(d => d.Id).ToArray(), ct);
            if (!catalogs.TryGetValue(device.Id, out var targetTools))
                return Error("Selected device is no longer available.", request.Name);
            resolved = targetTools;
            accountDirect = DirectTools(catalogs.Values, allDevices: true);
        }
        else resolved = await deviceTools.ResolveAsync(user.Id, device.Id, ct);
        var capabilities = resolved.ToDictionary(t => t.Descriptor.Id, t => t.Descriptor, StringComparer.Ordinal);
        var scoped = capabilities.ContainsKey("session.open");
        if (targetContext is not null)
        {
            arguments = targetContext.Arguments;
            if (!scoped && targetContext.SessionHandle is not null)
                return Error("This device no longer supports the bound application session.", request.Name);
        }
        IssuedMcpSession? issued = null;
        string? handle = null;
        var forwarded = false;
        string? sessionId = null;

        async Task<string> ExecutionSessionAsync(ToolDescriptor? tool = null)
        {
            if (sessionId is not null) return sessionId;
            // These built-ins neither allocate nor consume agent session state. Reads which
            // record file observations or use a persistent browser/process are deliberately excluded.
            if ((!scoped || transport?.SessionId is null) && tool is { ReadOnly: true, Sensitive: false,
                    Id: "filesystem.list_directory" or "filesystem.Glob" or "filesystem.Grep" })
                return AgentSessionRules.NewEphemeralExecutionId();
            if (!scoped)
                throw new AgentRequestException("AGENT_UPGRADE_REQUIRED", "This Agent does not advertise application sessions. Upgrade it before starting isolated work.");
            var implicitId = await sessions.ForTransportAsync(transport, user.Id, device.Id, clientId, async id =>
            {
                await sessionDeletions.ThrowIfDeletedAsync(user.Id, device.Id, id, ct);
                var result = await router.CallAsync(user.Id, device.Id, "session.open",
                    WireJson.Element(new { label = "MCP connection" }), id, ct);
                if (result.IsError) throw new InvalidOperationException(result.Text);
                using var metadata = JsonDocument.Parse(result.Text);
                if (!metadata.RootElement.TryGetProperty("sessionId", out var returned) || returned.GetString() != id)
                    throw new InvalidOperationException("Agent returned a mismatched session identity.");
            }, ct);
            await sessionDeletions.ThrowIfDeletedAsync(user.Id, device.Id, implicitId, ct);
            return implicitId;
        }

        try
        {
            if (scoped)
            {
                var context = targetContext ?? sessions.Extract(arguments);
                arguments = context.Arguments;
                handle = context.SessionHandle;
                if (request.Name == "session__open" && handle is null)
                {
                    issued = sessions.Issue(user.Id, device.Id, clientId);
                    sessionId = issued.SessionId;
                    handle = issued.SessionHandle;
                }
                else if (handle is not null)
                {
                    sessionId = sessions.Resolve(user.Id, device.Id, handle, clientId);
                    await sessionDeletions.ThrowIfDeletedAsync(user.Id, device.Id, sessionId, ct);
                }
                else if (RequiresExplicitSession(request.Name))
                {
                    sessionId = sessions.Resolve(user.Id, device.Id, null);
                }
            }

            if (DynamicAgentToolGateway.IsSearch(request.Name))
            {
                if (!SchemaGuard.Matches(SchemaGuard.Compile(DynamicAgentToolGateway.SearchInputSchema), arguments))
                    return Error("Arguments do not match jarvis__tool_search schema.", request.Name);
                return SearchTools(resolved, arguments, accountDirect);
            }

            if (DynamicAgentToolGateway.IsCall(request.Name))
            {
                if (!SchemaGuard.Matches(SchemaGuard.Compile(DynamicAgentToolGateway.CallInputSchema), arguments))
                    return Error("Arguments do not match jarvis__tool_call schema.", request.Name);
                var targetToolId = arguments.GetProperty("toolId").GetString()!;
                var target = resolved.SingleOrDefault(t => StringComparer.Ordinal.Equals(t.Descriptor.Id, targetToolId));
                if (target is null)
                    return Error("Tool is not installed on your selected device. Search the live catalog again.", request.Name);
                if (!target.Visible)
                    return Error("Tool is hidden by administrator policy.", request.Name);
                if (AgentSessionRules.IsTool(target.Descriptor.Id))
                    return Error("Session/workspace control tools must use their dedicated MCP names.", request.Name);

                var nestedArguments = arguments.GetProperty("arguments");
                if (!SchemaGuard.Matches(SchemaGuard.Compile(target.Descriptor.InputSchema), nestedArguments))
                    return Error("Arguments do not match the live installed tool schema.", request.Name);

                forwarded = true;
                return await DispatchAsync(
                    user.Id, device.Id, request.Name, target.Descriptor.Id, nestedArguments, await ExecutionSessionAsync(target.Descriptor),
                    null, null, ct);
            }

            if (RemoteTaskRules.IsReservedName(request.Name))
            {
                forwarded = true;
                if (sessionId is not null && request.Name == "agent_task_tools")
                {
                    var check = await router.CallAsync(
                        user.Id, device.Id, "session.get", WireJson.Element(new { }), sessionId, ct);
                    if (check.IsError) return Error(check.Text, request.Name);
                }

                var clean = new CallToolRequestParams
                {
                    Name = request.Name,
                    Arguments = arguments.Deserialize<Dictionary<string, JsonElement>>(WireJson.Options)
                };
                return await AgentTaskMcpTools.CallAsync(
                    tasks, user.Id, device.Id, clean, ct, request.Name == "agent_task_tools" ? sessionId : await ExecutionSessionAsync());
            }

            ToolDescriptor? tool;
            if (AgentSessionRules.IsPublicTool(request.Name))
            {
                if (!scoped ||
                    !capabilities.TryGetValue(request.Name.Replace("__", ".", StringComparison.Ordinal), out tool))
                    return Error("Session tools are not installed on this agent. Upgrade the agent and refresh tools.");
            }
            else
            {
                var matches = resolved
                    .Where(IsDirectVisible)
                    .Where(t => StringComparer.Ordinal.Equals(t.PublicName, request.Name))
                    .ToArray();
                if (matches.Length == 0 &&
                    AgentToolCatalogRules.TryResolveLegacyPublicName(request.Name, out var legacyToolId) &&
                    AgentToolCatalogRules.TryGetPreferredPublicName(legacyToolId, out var preferredName))
                {
                    // Existing ChatGPT turns may still hold the pre-1.0.97 Unity names. Keep those
                    // snapshots callable while the row still uses the new default. An administrator
                    // alias remains authoritative and intentionally disables the historical alias.
                    matches = resolved
                        .Where(IsDirectVisible)
                        .Where(t => StringComparer.Ordinal.Equals(t.Descriptor.Id, legacyToolId) &&
                            StringComparer.Ordinal.Equals(t.PublicName, preferredName))
                        .ToArray();
                }
                if (matches.Length == 0)
                    return Error("Tool is hidden, unavailable or unknown. Use jarvis__tool_search to inspect the live selected-device catalog.");
                if (matches.Length > 1)
                    return Error("Tool name is ambiguous. Use jarvis__tool_search and jarvis__tool_call with a canonical tool ID.");
                if (accountDirect is not null && !accountDirect.ContainsKey(matches[0].PublicName))
                    return Error("Direct tool definition differs across devices. Use jarvis__tool_search and jarvis__tool_call with the canonical ID.");
                tool = matches[0].Descriptor;
            }

            if (!SchemaGuard.Matches(SchemaGuard.Compile(tool.InputSchema), arguments))
                return Error("Arguments do not match the installed tool's JSON schema.");

            var toolId = tool.Id;
            if (toolId == "session.open" && issued is null)
            {
                // Resuming must not recreate a missing/closed session from an old handle.
                toolId = "session.get";
                arguments = WireJson.Element(new { });
            }

            forwarded = true;
            return await DispatchAsync(
                user.Id, device.Id, request.Name, toolId, arguments, await ExecutionSessionAsync(tool),
                request.Name == "session__open" ? handle : null, issued?.ExpiresAt, ct);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException or
            System.Net.WebSockets.WebSocketException or OperationCanceledException)
        {
            var code = (ex as AgentRequestException)?.Code
                ?? (ex is OperationCanceledException ? "CANCELLED_OR_TIMEOUT" : "GATEWAY_REJECTED");
            if (!forwarded)
            {
                using var auditTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await audit.WriteAsync(new()
                    {
                        UserId = user.Id,
                        DeviceId = device.Id,
                        Action = "tool." + request.Name,
                        Outcome = "rejected:" + code,
                        CorrelationId = Guid.NewGuid().ToString("N")
                    }, auditTimeout.Token);
                }
                catch (Exception auditError) when (auditError is OperationCanceledException or InvalidOperationException or DbUpdateException)
                {
                    _ = auditError;
                }
            }

            return Error(ex is OperationCanceledException
                ? "Call cancelled or timed out. Completion may be unknown; verify state before repeating mutating actions."
                : ex.Message, request.Name, (ex as AgentRequestException)?.Code);
        }
    }

    private static CurrentAccess.DeviceIdentity SelectTarget(
        IReadOnlyList<CurrentAccess.DeviceIdentity> authorizedDevices, string? selector, string? boundId)
    {
        if (selector is null && boundId is null)
            throw new AgentRequestException("DEVICE_REQUIRED", "Use jarvis__list_devices, then call session__open with the device argument set to the requested name or ID. On later calls pass _jarvis.sessionHandle.");
        var target = authorizedDevices.FirstOrDefault(d => string.Equals(d.Id, selector ?? boundId, StringComparison.OrdinalIgnoreCase));
        if (target is null && selector is not null)
        {
            var named = authorizedDevices.Where(d => string.Equals(d.Name, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (named.Length > 1)
                throw new AgentRequestException("DEVICE_AMBIGUOUS", "Several authorized PCs have that name. Use the device ID from jarvis__list_devices.");
            target = named.SingleOrDefault();
        }
        if (target is null)
            throw new AgentRequestException("DEVICE_UNAVAILABLE", "Device is unavailable to this connection. Check jarvis__list_devices.");
        if (boundId is not null && !string.Equals(target.Id, boundId, StringComparison.Ordinal))
            throw new AgentRequestException("SESSION_INVALID", "This session handle belongs to another device. Open a session on the requested PC.");
        return target;
    }

    private static CallToolResult SearchTools(
        IReadOnlyList<ResolvedDeviceTool> resolved,
        JsonElement arguments, IReadOnlyDictionary<string, ResolvedDeviceTool>? accountDirect)
    {
        var query = arguments.TryGetProperty("query", out var queryNode)
            ? queryNode.GetString()?.Trim()
            : null;
        var category = arguments.TryGetProperty("category", out var categoryNode)
            ? categoryNode.GetString()?.Trim()
            : null;
        var limit = arguments.TryGetProperty("limit", out var limitNode)
            ? limitNode.GetInt32()
            : 20;

        var visible = resolved.Where(IsGatewayVisible).ToArray();
        var directCounts = visible.Where(IsDirectVisible).GroupBy(t => t.PublicName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var matches = visible
            .Where(t => string.IsNullOrEmpty(category) ||
                StringComparer.OrdinalIgnoreCase.Equals(t.Descriptor.Category, category))
            .Where(t => string.IsNullOrEmpty(query) ||
                Contains(t.Descriptor.Id, query) ||
                Contains(t.PublicName, query) ||
                Contains(t.Description, query) ||
                Contains(t.Descriptor.Category, query))
            .OrderBy(t => t.Descriptor.Id, StringComparer.Ordinal)
            .Take(limit)
            .Select(t => new
            {
                id = t.Descriptor.Id,
                name = t.PublicName,
                category = t.Descriptor.Category,
                description = t.Description,
                inputSchema = t.Descriptor.InputSchema,
                readOnly = t.Descriptor.ReadOnly,
                sensitive = t.Descriptor.Sensitive,
                publicationMode = t.PublicationMode.ToString(),
                direct = IsDirectVisible(t) && directCounts.TryGetValue(t.PublicName, out var count) && count == 1 && (accountDirect?.ContainsKey(t.PublicName) ?? true)
            })
            .ToArray();

        var body = WireJson.Element(new { tools = matches });
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = body.GetRawText() }],
            IsError = false,
            StructuredContent = body
        };
    }

    private static bool Contains(string value, string query) =>
        value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static bool IsGatewayVisible(ResolvedDeviceTool tool) =>
        tool.Visible && !AgentSessionRules.IsTool(tool.Descriptor.Id);

    private static bool IsDirectVisible(ResolvedDeviceTool tool) =>
        IsGatewayVisible(tool) &&
        !RemoteTaskRules.IsReservedName(tool.PublicName) &&
        !AgentSessionRules.IsPublicTool(tool.PublicName) &&
        !DynamicAgentToolNames.IsReserved(tool.PublicName);

    private static bool RequiresExplicitSession(string name) =>
        AgentSessionRules.IsPublicTool(name) && name != "session__open";

    private async Task<CallToolResult> DispatchAsync(
        string owner,
        string device,
        string name,
        string toolId,
        JsonElement arguments,
        string sessionId,
        string? handle,
        DateTimeOffset? expiresAt,
        CancellationToken ct)
    {
        var correlation = Guid.NewGuid().ToString("N");
        var timer = Stopwatch.StartNew();
        await audit.WriteAsync(new()
        {
            UserId = owner,
            DeviceId = device,
            Action = "tool." + name,
            Outcome = "started",
            CorrelationId = correlation
        }, ct);
        var outcome = "error";
        try
        {
            var reply = await router.CallAsync(owner, device, toolId, arguments, sessionId, ct);
            if (handle is not null && !reply.IsError)
            {
                var body = JsonNode.Parse(reply.Text)?.AsObject()
                    ?? throw new InvalidDataException("Invalid session metadata reply.");
                if (body["sessionId"]?.GetValue<string>() != sessionId)
                    throw new InvalidDataException("Agent returned a mismatched session identity.");
                body["sessionHandle"] = handle;
                if (expiresAt is { } expiry) body["handleExpiresAt"] = JsonValue.Create(expiry);
                reply = reply with { Text = body.ToJsonString(WireJson.Options) };
            }

            var content = new List<ContentBlock> { new TextContentBlock { Text = reply.Text } };
            if (reply.Images is not null)
                content.AddRange(reply.Images.Select(i =>
                    ImageContentBlock.FromBytes(Convert.FromBase64String(i.Base64), i.MimeType)));
            McpPromptContext.AppendTo(content, reply.UserPromptContext, reply.IsError);
            outcome = reply.IsError ? "error" : "completed";
            return new CallToolResult
            {
                Content = content,
                IsError = reply.IsError,
                StructuredContent = WireJson.Element(new { text = reply.Text, isError = reply.IsError })
            };
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled-or-timeout";
            throw;
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await audit.WriteAsync(new()
            {
                UserId = owner,
                DeviceId = device,
                Action = "tool." + name,
                Outcome = outcome,
                CorrelationId = correlation,
                DurationMs = timer.ElapsedMilliseconds
            }, timeout.Token);
        }
    }

    private static CallToolResult Error(string message, string? toolName = null, string? errorCode = null)
    {
        if (toolName is not null && RemoteTaskRules.IsReservedName(toolName))
        {
            var body = toolName == "agent_task_tools"
                ? WireJson.Element(new { error = message })
                : WireJson.Element(new { error = message, errorCode });
            return new()
            {
                IsError = true,
                Content = [new TextContentBlock { Text = body.GetRawText() }],
                StructuredContent = body
            };
        }

        return new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = message }],
            StructuredContent = WireJson.Element(new { text = message, isError = true })
        };
    }
}
