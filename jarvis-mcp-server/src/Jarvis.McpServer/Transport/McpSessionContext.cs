using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Protocol;
using Microsoft.AspNetCore.DataProtection;

namespace Jarvis.McpServer.Transport;

/// <summary>
/// Application sessions are independent of MCP transport sessions. Protected handles are only
/// correlation capabilities: every call still requires live OAuth, device and local tool authorization.
/// </summary>
public sealed class McpSessionContext
{
    private const int CurrentClaimsVersion = 2;
    private readonly IDataProtector _protector;

    public McpSessionContext(IDataProtectionProvider provider) =>
        _protector = provider.CreateProtector("Jarvis.Mcp.ApplicationSession.v1");

    public IssuedMcpSession Issue(string ownerId, string deviceId)
    {
        ValidateOwner(ownerId, deviceId);
        var claims = new SessionClaims(CurrentClaimsVersion, ownerId, deviceId, AgentSessionRules.NewSessionId());
        return new(claims.SessionId, _protector.Protect(JsonSerializer.Serialize(claims, WireJson.Options)), null);
    }

    public string Resolve(string ownerId, string deviceId, string? handle)
    {
        ValidateOwner(ownerId, deviceId);
        if (string.IsNullOrWhiteSpace(handle))
            throw new AgentRequestException("SESSION_REQUIRED", "Call session__open once per chat and include _jarvis.sessionHandle on subsequent tool calls.");
        var claims = ReadHandle(ownerId, handle);
        if (!StringComparer.Ordinal.Equals(claims.DeviceId, deviceId)) throw Invalid();
        return claims.SessionId;
    }

    internal string DeviceFromHandle(string ownerId, string handle) => ReadHandle(ownerId, handle).DeviceId;

    private SessionClaims ReadHandle(string ownerId, string handle)
    {
        if (handle.Length > 4096) throw Invalid();
        try
        {
            var claims = JsonSerializer.Deserialize<SessionClaims>(_protector.Unprotect(handle), WireJson.Options);
            if (claims is null || claims.Version is not (1 or CurrentClaimsVersion) || !AgentSessionRules.IsSessionId(claims.SessionId) ||
                !StringComparer.Ordinal.Equals(claims.OwnerId, ownerId) || string.IsNullOrWhiteSpace(claims.DeviceId))
                throw Invalid();
            return claims;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        { throw Invalid(); }
    }

    public JsonElement AugmentSchema(JsonElement installedSchema, bool required, bool selectDevice = false)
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
        if (selectDevice)
        {
            envelope["properties"]!["device"] = new JsonObject
            {
                ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 128,
                ["description"] = "Enrolled device ID or unique full name from jarvis__list_devices. Match the PC requested by the user."
            };
            envelope["minProperties"] = 1;
            envelope["description"] = "Specify device, or reuse the sessionHandle already bound to this chat's chosen PC. " +
                "If both are supplied they must identify the same PC.";
        }
        if (!selectDevice || required) envelope["required"] = new JsonArray("sessionHandle");
        properties["_jarvis"] = envelope;
        if (required || selectDevice)
        {
            var requiredProperties = schema["required"] as JsonArray;
            if (requiredProperties is null) { requiredProperties = new JsonArray(); schema["required"] = requiredProperties; }
            if (!requiredProperties.Any(value => value?.GetValue<string>() == "_jarvis")) requiredProperties.Add("_jarvis");
        }
        return JsonSerializer.SerializeToElement(schema, WireJson.Options);
    }

    public ExtractedMcpSession Extract(JsonElement arguments, bool selectDevice = false)
    {
        if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("Tool arguments must be an object.");
        var clean = JsonNode.Parse(arguments.GetRawText())!.AsObject();
        string? handle = null;
        string? device = null;
        if (clean.Remove("_jarvis", out var metadata))
        {
            if (metadata is not JsonObject envelope || envelope.Count == 0 ||
                envelope.Any(kv => kv.Key != "sessionHandle" && !(selectDevice && kv.Key == "device")))
                throw new AgentRequestException("SESSION_INVALID", "_jarvis must contain only a non-empty sessionHandle returned by session__open.");
            if (envelope.ContainsKey("sessionHandle"))
                handle = ReadString(envelope, "sessionHandle", 4096, "SESSION_INVALID");
            if (envelope.ContainsKey("device"))
                device = ReadString(envelope, "device", 128, "DEVICE_INVALID").Trim();
        }
        return new(JsonSerializer.SerializeToElement(clean, WireJson.Options), handle, device);
    }

    private static string ReadString(JsonObject envelope, string key, int maxLength, string errorCode)
    {
        if (envelope[key] is JsonValue value && value.TryGetValue<string>(out var text) &&
            !string.IsNullOrWhiteSpace(text) && text.Length <= maxLength) return text;
        throw new AgentRequestException(errorCode, $"_jarvis.{key} must be a non-empty string up to {maxLength} characters.");
    }

    private static void ValidateOwner(string ownerId, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(ownerId) || ownerId.Length > 256 || string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 100)
            throw new AgentRequestException("SESSION_INVALID", "Authenticated owner and enrolled device are required.");
    }
    private static AgentRequestException Invalid() => new("SESSION_INVALID", "The session handle is invalid for this authenticated account and enrolled agent. No command was dispatched.");
    private sealed record SessionClaims(int Version, string OwnerId, string DeviceId, string SessionId, DateTimeOffset? ExpiresAt = null);
}

public sealed record IssuedMcpSession(string SessionId, string SessionHandle, DateTimeOffset? ExpiresAt);
public sealed record ExtractedMcpSession(JsonElement Arguments, string? SessionHandle, string? Device = null);
