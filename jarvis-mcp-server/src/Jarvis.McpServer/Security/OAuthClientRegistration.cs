using System.Security.Cryptography;
using System.Text;
using Jarvis.McpServer.Infrastructure;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Jarvis.McpServer.Security;

internal static class OAuthClientRegistration
{
    private const string ClientIdPrefix = "jarvis_";

    public static string GetClientId(IEnumerable<string> callbacks) =>
        ClientIdPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join("\n", callbacks.Order(StringComparer.Ordinal)))));

    public static async Task ReconcileResourcePermissionsAsync(IOpenIddictApplicationManager clients, JarvisOptions options)
    {
        var currentPermission = Permissions.Prefixes.Resource + options.Resource;
        var stale = new List<(object Client, string Permission)>();
        await foreach (var client in clients.ListAsync())
        {
            var clientId = await clients.GetClientIdAsync(client);
            if (clientId?.StartsWith(ClientIdPrefix, StringComparison.Ordinal) != true ||
                !await clients.HasClientTypeAsync(client, ClientTypes.Public))
                continue;

            var resources = (await clients.GetPermissionsAsync(client))
                .Where(p => p.StartsWith(Permissions.Prefixes.Resource, StringComparison.Ordinal)).ToArray();
            if (resources.Length != 1 || resources[0] == currentPermission ||
                !Uri.TryCreate(resources[0][Permissions.Prefixes.Resource.Length..], UriKind.Absolute, out var previousResource) ||
                previousResource.AbsolutePath != "/mcp")
                continue;

            // Only rebind registrations whose callback set is still approved and matches the generated ID.
            var callbacks = await clients.GetRedirectUrisAsync(client);
            if (callbacks.IsDefaultOrEmpty || clientId != GetClientId(callbacks) ||
                !callbacks.All(callback => options.OAuthRedirectUris.Contains(callback, StringComparer.Ordinal)))
                continue;

            stale.Add((client, resources[0]));
        }

        // Finish reading before writing to the same SQLite store.
        foreach (var (client, previousPermission) in stale)
        {
            var descriptor = new OpenIddictApplicationDescriptor();
            await clients.PopulateAsync(descriptor, client);
            descriptor.Permissions.Remove(previousPermission);
            descriptor.Permissions.Add(currentPermission);
            await clients.UpdateAsync(client, descriptor);
        }
    }
}
