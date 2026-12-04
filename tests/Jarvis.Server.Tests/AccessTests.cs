using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jarvis.McpServer.Infrastructure;
namespace Jarvis.Server.Tests;
public sealed class AccessTests
{
    [Fact] public async Task Anonymous_Mcp_exposes_discovery_not_tools()
    {
        using var app=new ServerFixture();using var client=app.Client();
        var response=await client.PostAsJsonAsync("/mcp",new { jsonrpc="2.0",id=1,method="tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized,response.StatusCode);
        Assert.Contains("resource_metadata",response.Headers.WwwAuthenticate.ToString());
        var metadata=await client.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource");
        Assert.Equal("https://jarvis.test/mcp",metadata.GetProperty("resource").GetString());
    }
    [Fact] public async Task Unsafe_cookie_request_requires_CSRF()
    { using var app=new ServerFixture();using var client=app.Client();Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync("/api/auth/login",new {email=ServerFixture.AdminEmail,password=ServerFixture.Password})).StatusCode); }
    [Fact] public async Task New_registration_is_pending_and_cannot_sign_in()
    {
        using var app=new ServerFixture();using var client=app.Client();await ServerFixture.Csrf(client);
        (await client.PostAsJsonAsync("/api/auth/register",new{email="pending@example.test",displayName="Pending",password=ServerFixture.Password})).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync("/api/auth/login",new{email="pending@example.test",password=ServerFixture.Password})).StatusCode);
    }
    [Fact] public async Task Member_cannot_manage_admin_tools_or_another_users_device()
    {
        using var app=new ServerFixture();using var admin=await app.Admin();
        (await admin.PostAsJsonAsync("/api/admin/users",new{email="member@example.test",displayName="Member",password=ServerFixture.Password,role="user",status="active"})).EnsureSuccessStatusCode();
        var enrollment=await (await admin.PostAsJsonAsync("/api/devices",new{name="Admin PC"})).Content.ReadFromJsonAsync<JsonElement>();
        using var member=app.Client();await ServerFixture.Csrf(member);
        (await member.PostAsJsonAsync("/api/auth/login",new{email="member@example.test",password=ServerFixture.Password})).EnsureSuccessStatusCode();await ServerFixture.Csrf(member);
        Assert.Equal(HttpStatusCode.Forbidden,(await member.GetAsync("/api/admin/tools")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await member.DeleteAsync("/api/devices/"+enrollment.GetProperty("deviceId").GetString())).StatusCode);
    }
    [Theory]
    [InlineData(null,"https://jarvis.test")]
    [InlineData("https://192.0.2.10/","https://192.0.2.10")]
    public async Task Device_enrollment_and_rotation_use_agent_origin_without_changing_oauth(string? agentOrigin,string serverUrl)
    {
        using var app=new ServerFixture(agentOrigin);using var admin=await app.Admin();
        var created=await (await admin.PostAsJsonAsync("/api/devices",new{name="Workstation"})).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(serverUrl,created.GetProperty("serverUrl").GetString());
        string token=created.GetProperty("token").GetString()!;Assert.StartsWith("jra_",token);Assert.Equal(68,token.Length);
        Assert.DoesNotContain(token,await admin.GetStringAsync("/api/devices"));
        var changed=await (await admin.PostAsJsonAsync("/api/devices/"+created.GetProperty("deviceId").GetString()+"/rotate",new{})).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(serverUrl,changed.GetProperty("serverUrl").GetString());
        Assert.NotEqual(token,changed.GetProperty("token").GetString());
        var metadata=await admin.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource");
        Assert.Equal("https://jarvis.test/mcp",metadata.GetProperty("resource").GetString());
        Assert.Equal("https://jarvis.test/",metadata.GetProperty("authorization_servers")[0].GetString());
        var discovery=await admin.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server");
        Assert.Equal("https://jarvis.test/",discovery.GetProperty("issuer").GetString());
    }
    [Fact] public async Task Current_admin_cannot_delete_self()
    {
        using var app=new ServerFixture();using var admin=await app.Admin();
        var session=await admin.GetFromJsonAsync<JsonElement>("/api/auth/session");
        Assert.Equal(HttpStatusCode.Conflict,(await admin.DeleteAsync("/api/admin/users/"+session.GetProperty("user").GetProperty("id").GetString())).StatusCode);
    }
    [Fact] public async Task Dynamic_registration_rejects_unapproved_callback()
    { using var app=new ServerFixture();using var client=app.Client();Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync("/connect/register",new{redirect_uris=new[]{"https://untrusted.example/cb"}})).StatusCode); }
    [Fact] public async Task Public_client_identity_does_not_depend_on_untrusted_display_name()
    {
        using var app=new ServerFixture();using var client=app.Client();
        var first=await (await client.PostAsJsonAsync("/connect/register",new{redirect_uris=new[]{"https://client.example/callback"},client_name="A"})).Content.ReadFromJsonAsync<JsonElement>();
        var second=await (await client.PostAsJsonAsync("/connect/register",new{redirect_uris=new[]{"https://client.example/callback"},client_name="B"})).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first.GetProperty("client_id").GetString(),second.GetProperty("client_id").GetString());
    }
    [Fact] public void Production_does_not_allow_plain_http() => Assert.Throws<InvalidOperationException>(() => new JarvisOptions{PublicOrigin="http://localhost:18765"}.Validate(false));
    [Theory]
    [InlineData("http://192.0.2.10")]
    [InlineData("http://localhost:18765")]
    [InlineData("https://192.0.2.10/agent/connect")]
    [InlineData("https://192.0.2.10/?query=value")]
    [InlineData("https://192.0.2.10/#fragment")]
    [InlineData("https://user:password@192.0.2.10")]
    [InlineData("")]
    [InlineData("/agent/connect")]
    public void Production_rejects_invalid_agent_origins(string agentOrigin) =>
        Assert.Throws<InvalidOperationException>(() => new JarvisOptions{PublicOrigin="https://jarvis.test",AgentOrigin=agentOrigin}.Validate(false));
    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://localhost/callback")]
    [InlineData("http://127.0.0.1:33418/")]
    public void Production_accepts_loopback_callbacks_of_native_clients(string callback) =>
        new JarvisOptions{PublicOrigin="https://jarvis.test",OAuthRedirectUris=[callback]}.Validate(false);
    [Theory]
    [InlineData("http://client.example/callback")]
    [InlineData("http://127.0.0.1.attacker.example/")]
    [InlineData("http://localhost@attacker.example/callback")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://[::1]/callback")]
    public void Production_rejects_other_plain_http_callbacks(string callback) =>
        Assert.Throws<InvalidOperationException>(() => new JarvisOptions{PublicOrigin="https://jarvis.test",OAuthRedirectUris=[callback]}.Validate(false));
}
