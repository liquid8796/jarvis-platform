using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.McpServer.Domain;
using Jarvis.Protocol;
using Microsoft.AspNetCore.DataProtection;
using SdkServer = ModelContextProtocol.Server.McpServer;

namespace Jarvis.McpServer.Transport;

/// <summary>
/// Application sessions are independent of MCP transport sessions. Protected handles are only
/// correlation capabilities: every call still requires live OAuth, device and local tool authorization.
/// </summary>
public sealed class McpSessionContext
{
    private const int CurrentClaimsVersion = 3;
    private readonly IDataProtector _protector;
    // The SDK can provide a different server wrapper per request on the same HTTP transport.
    // Register and retire the SDK-issued ID with the lifetime of its actual transport loop.
    private readonly ConcurrentDictionary<string, TransportSessions> _transports = new();

    private sealed class TransportSessions
    {
        internal readonly Dictionary<(string Owner, string Device, string Client), ImplicitSession> Bindings = new();
        internal bool Retired;
    }

    internal async Task RunTransportAsync(SdkServer server, IAgentRouter router, ILogger logger, CancellationToken ct)
    {
        var id = server.SessionId ?? throw new InvalidOperationException("Expected an initialized MCP transport.");
        var state = new TransportSessions();
        if (!_transports.TryAdd(id, state)) throw new InvalidOperationException("Duplicate live MCP transport.");
        try { await server.RunAsync(ct); }
        finally
        {
            _transports.TryRemove(new(id, state));
            lock (state.Bindings) state.Retired = true;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Task.WhenAll(state.Bindings.Select(async pair =>
            {
                var binding = pair.Value;
                try
                {
                    await binding.OpenLock.WaitAsync(timeout.Token);
                    try
                    {
                        // Retire even an unacknowledged open; the Agent may already have created it.
                        // A chat's explicit handles were never registered here and survive reconnects.
                        var closed = await router.CallAsync(pair.Key.Owner, pair.Key.Device, "session.close",
                            WireJson.Element(new { }), binding.Id, timeout.Token);
                        if (closed.IsError) logger.LogDebug("Agent could not retire an implicit MCP session.");
                    }
                    finally { binding.OpenLock.Release(); }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException
                    or UnauthorizedAccessException or System.Net.WebSockets.WebSocketException)
                { logger.LogDebug("Implicit MCP session cleanup did not complete ({ErrorType}).", ex.GetType().Name); }
            }));
        }
    }

    private sealed class ImplicitSession
    {
        internal readonly string Id = AgentSessionRules.NewSessionId();
        internal readonly SemaphoreSlim OpenLock = new(1, 1);
        internal bool Opened;
    }

    internal async Task<string> ForTransportAsync(SdkServer? transport, string ownerId, string deviceId,
        string? clientId, Func<string, Task> open, CancellationToken ct)
    {
        if (transport?.SessionId is not { } id || string.IsNullOrWhiteSpace(clientId) || !_transports.TryGetValue(id, out var state))
            throw new AgentRequestException("SESSION_REQUIRED", "Open a session using session__open and include its _jarvis.sessionHandle on calls from this chat.");
        ImplicitSession binding;
        lock (state.Bindings)
        {
            if (state.Retired) throw new AgentRequestException("SESSION_REQUIRED", "The transport has ended. Reconnect or use a session handle.");
            var key = (ownerId, deviceId, clientId);
            if (!state.Bindings.TryGetValue(key, out binding!)) state.Bindings.Add(key, binding = new());
        }
        await binding.OpenLock.WaitAsync(ct);
        try
        {
            lock (state.Bindings)
                if (state.Retired) throw new AgentRequestException("SESSION_REQUIRED", "The transport has ended. Reconnect or use a session handle.");
            if (!binding.Opened)
            {
                await open(binding.Id);
                binding.Opened = true;
            }
            return binding.Id;
        }
        finally { binding.OpenLock.Release(); }
    }

    public McpSessionContext(IDataProtectionProvider provider) =>
        _protector = provider.CreateProtector("Jarvis.Mcp.ApplicationSession.v1");

    public IssuedMcpSession Issue(string ownerId, string deviceId, string? clientId = null)
    {
        ValidateOwner(ownerId, deviceId);
        var claims = new SessionClaims(CurrentClaimsVersion, ownerId, deviceId, AgentSessionRules.NewSessionId(), ClientId: clientId);
        return new(claims.SessionId, _protector.Protect(JsonSerializer.Serialize(claims, WireJson.Options)), null);
    }

    public string Resolve(string ownerId, string deviceId, string? handle, string? clientId = null)
    {
        ValidateOwner(ownerId, deviceId);
        if (string.IsNullOrWhiteSpace(handle))
            throw new AgentRequestException("SESSION_REQUIRED", "Call session__open once per chat and include _jarvis.sessionHandle on subsequent tool calls.");
        var claims = ReadHandle(ownerId, handle, clientId);
        if (!StringComparer.Ordinal.Equals(claims.DeviceId, deviceId)) throw Invalid();
        return claims.SessionId;
    }

    internal string DeviceFromHandle(string ownerId, string handle, string? clientId) => ReadHandle(ownerId, handle, clientId).DeviceId;

    private SessionClaims ReadHandle(string ownerId, string handle, string? clientId)
    {
        if (handle.Length > 4096) throw Invalid();
        try
        {
            var claims = JsonSerializer.Deserialize<SessionClaims>(_protector.Unprotect(handle), WireJson.Options);
            if (claims is null || claims.Version is not (1 or 2 or CurrentClaimsVersion) || !AgentSessionRules.IsSessionId(claims.SessionId) ||
                (claims.Version == CurrentClaimsVersion && !StringComparer.Ordinal.Equals(claims.ClientId, clientId)) ||
                !StringComparer.Ordinal.Equals(claims.OwnerId, ownerId) || string.IsNullOrWhiteSpace(claims.DeviceId))
                throw Invalid();
            return claims;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        { throw Invalid(); }
    }

    public JsonElement AugmentSchema(JsonElement installedSchema, bool required, bool selectDevice = false, bool openingSession = false)
    {
        var schema = JsonNode.Parse(installedSchema.GetRawText())?.AsObject() ?? throw new ArgumentException("Object schema required.");
        var properties = schema["properties"] as JsonObject;
        if (properties is null) { properties = new JsonObject(); schema["properties"] = properties; }
        if (properties.ContainsKey("_jarvis")) throw new InvalidOperationException("The installed tool uses reserved session metadata '_jarvis'.");
        var envelope = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["description"] = "Private context of this chat. Retain the handle from session__open; never copy another chat's handle.",
            ["properties"] = new JsonObject
            {
                ["sessionHandle"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 4096 }
            }
        };
        if (selectDevice || openingSession)
        {
            envelope["properties"]!["device"] = new JsonObject
            {
                ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 128,
                ["description"] = "Enrolled device ID or unique full name from jarvis__list_devices. Match the PC requested by the user."
            };
            envelope["minProperties"] = 1;
            envelope["description"] = "Specify device, or reuse the sessionHandle already bound to this chat's chosen PC. " +
                "If both are supplied they must identify the same PC.";
            if (openingSession)
            {
                // Flat input for clients that expose only top-level tool arguments. Enforce
                // the grant's device-or-handle requirement during routing, before dispatch.
                properties["device"] = envelope["properties"]!["device"]!.DeepClone();
            }
        }
        if ((!selectDevice && !openingSession) || required) envelope["required"] = new JsonArray("sessionHandle");
        properties["_jarvis"] = envelope;
        if (required || (selectDevice && !openingSession))
        {
            var requiredProperties = schema["required"] as JsonArray;
            if (requiredProperties is null) { requiredProperties = new JsonArray(); schema["required"] = requiredProperties; }
            if (!requiredProperties.Any(value => value?.GetValue<string>() == "_jarvis")) requiredProperties.Add("_jarvis");
        }
        return JsonSerializer.SerializeToElement(schema, WireJson.Options);
    }

    public ExtractedMcpSession Extract(JsonElement arguments, bool selectDevice = false, bool openingSession = false)
    {
        if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("Tool arguments must be an object.");
        var clean = JsonNode.Parse(arguments.GetRawText())!.AsObject();
        string? handle = null;
        string? device = null;
        string? openDevice = null;
        if (openingSession && clean.ContainsKey("device"))
        {
            openDevice = ReadString(clean, "device", 128, "DEVICE_INVALID", prefix: "").Trim();
            clean.Remove("device");
        }
        if (clean.Remove("_jarvis", out var metadata))
        {
            if (metadata is not JsonObject envelope || envelope.Count == 0 ||
                envelope.Any(kv => kv.Key != "sessionHandle" && !(selectDevice && kv.Key == "device")))
                throw new AgentRequestException("SESSION_INVALID", selectDevice
                    ? "_jarvis accepts device, sessionHandle, or both for the same authorized PC."
                    : "_jarvis must contain only a non-empty sessionHandle returned by session__open.");
            if (envelope.ContainsKey("sessionHandle"))
                handle = ReadString(envelope, "sessionHandle", 4096, "SESSION_INVALID");
            if (envelope.ContainsKey("device"))
                device = ReadString(envelope, "device", 128, "DEVICE_INVALID").Trim();
        }
        return new(JsonSerializer.SerializeToElement(clean, WireJson.Options), handle, device, openDevice);
    }

    private static string ReadString(JsonObject envelope, string key, int maxLength, string errorCode, string prefix = "_jarvis.")
    {
        if (envelope[key] is JsonValue value && value.TryGetValue<string>(out var text) &&
            !string.IsNullOrWhiteSpace(text) && text.Length <= maxLength) return text;
        throw new AgentRequestException(errorCode, $"{prefix}{key} must be a non-empty string up to {maxLength} characters.");
    }

    private static void ValidateOwner(string ownerId, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(ownerId) || ownerId.Length > 256 || string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 100)
            throw new AgentRequestException("SESSION_INVALID", "Authenticated owner and enrolled device are required.");
    }
    private static AgentRequestException Invalid() => new("SESSION_INVALID", "The session handle is invalid for this authenticated account and enrolled agent. No command was dispatched.");
    private sealed record SessionClaims(int Version, string OwnerId, string DeviceId, string SessionId, DateTimeOffset? ExpiresAt = null, string? ClientId = null);
}

public sealed record IssuedMcpSession(string SessionId, string SessionHandle, DateTimeOffset? ExpiresAt);
public sealed record ExtractedMcpSession(JsonElement Arguments, string? SessionHandle, string? Device = null, string? OpenDevice = null);
