using Jarvis.McpServer.Security;
namespace Jarvis.Server.Tests;

public sealed class OAuthRedirectPolicyTests
{
    private static readonly string[] Allowlist =
        ["https://client.example/callback", "http://127.0.0.1/", "http://localhost/callback", "http://localhost:8080/pinned"];

    [Theory]
    [InlineData("https://client.example/callback", "https://client.example/callback")]
    [InlineData("http://127.0.0.1:33418/", "http://127.0.0.1/")]
    [InlineData("http://127.0.0.1/", "http://127.0.0.1/")]
    [InlineData("http://localhost:49152/callback", "http://localhost/callback")]
    [InlineData("http://localhost:8080/pinned", "http://localhost:8080/pinned")]
    public void Callback_is_approved_by_its_entry(string redirect, string entry) =>
        Assert.Equal(entry, OAuthRedirectPolicy.Approve(redirect, Allowlist));

    [Theory]
    [InlineData("https://client.example:8443/callback")]
    [InlineData("http://localhost:8081/pinned")]
    [InlineData("http://127.0.0.1:33418/callback")]
    [InlineData("http://127.0.0.1:33418")]
    [InlineData("http://127.0.0.1:33418/?next=1")]
    [InlineData("http://127.0.0.1.attacker.example:33418/")]
    [InlineData("http://127.0.0.1:33418@attacker.example/")]
    [InlineData("http://localhost.attacker.example:49152/callback")]
    [InlineData("http://127.0.0.1:0/")]
    [InlineData("http://127.0.0.1:65536/")]
    [InlineData("http://127.0.0.1:+80/")]
    [InlineData("http://127.0.0.1:080/")]
    [InlineData("HTTP://127.0.0.1:33418/")]
    [InlineData("http://[::1]:33418/")]
    [InlineData("")]
    [InlineData(null)]
    public void Only_the_port_of_an_approved_loopback_callback_may_vary(string? redirect) =>
        Assert.Null(OAuthRedirectPolicy.Approve(redirect, Allowlist));
}
