using System.Security.Claims;
using Jarvis.McpServer.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
namespace Jarvis.McpServer.Security;

public static class CurrentAccess
{
    public const string DeviceClaim = "jarvis_device";
    public const string AllDevicesClaim = "jarvis_devices_access";
    public const string AllDevicesValue = "all_enabled";
    public const string StampClaim = "jarvis_stamp";
    public const string Scope = "mcp:tools";
    public static string UserId(ClaimsPrincipal user) => user.FindFirstValue(OpenIddictConstants.Claims.Subject)
        ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new UnauthorizedAccessException();
    public static async Task<AppUser> RequireAsync(ClaimsPrincipal principal, AppDbContext db, bool admin, CancellationToken ct)
    {
        var id = UserId(principal);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user?.Status != "active" || (admin && user.Role != "admin")) throw new UnauthorizedAccessException();
        var cookieStamp = principal.FindFirstValue(new ClaimsIdentityOptions().SecurityStampClaimType);
        if (cookieStamp is not null && cookieStamp != user.SecurityStamp) throw new UnauthorizedAccessException("Web session revoked.");
        return user;
    }
    public sealed record DeviceIdentity(string Id, string Name);
    public sealed record McpGrant(AppUser User, bool AllDevices, IReadOnlyList<DeviceIdentity> Devices);

    // A missing single-device claim is not an account grant. Only the explicit opt-in claim grants that access.
    internal static (bool AllDevices, string? BoundDeviceId)? ReadDeviceAccess(ClaimsPrincipal principal)
    {
        var ids = principal.FindAll(DeviceClaim).Select(c => c.Value).ToArray();
        var modes = principal.FindAll(AllDevicesClaim).Select(c => c.Value).ToArray();
        return (ids, modes) switch
        {
            ([], [AllDevicesValue]) => (true, null),
            ([var id], []) when !string.IsNullOrWhiteSpace(id) => (false, id),
            _ => null
        };
    }

    public static async Task<McpGrant> RequireMcpGrantAsync(HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var user = await RequireAsync(http.User, db, false, ct);
        if (!http.User.HasScope(Scope) || user.SecurityStamp is null || http.User.FindFirstValue(StampClaim) != user.SecurityStamp)
            throw new UnauthorizedAccessException("MCP grant revoked.");
        var access = ReadDeviceAccess(http.User) ?? throw new UnauthorizedAccessException("Invalid device authorization.");
        var query = db.Devices.AsNoTracking().Where(d => d.OwnerId == user.Id && d.Enabled);
        if (!access.AllDevices) query = query.Where(d => d.Id == access.BoundDeviceId);
        var devices = await query.OrderBy(d => d.Name).ThenBy(d => d.Id)
            .Select(d => new DeviceIdentity(d.Id, d.Name)).ToListAsync(ct);
        if (!access.AllDevices && devices.Count != 1)
            throw new UnauthorizedAccessException("Selected device is not available to this user.");
        return new(user, access.AllDevices, devices);
    }

}
