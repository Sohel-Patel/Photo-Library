using System.Net;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The "one admin + one member" helper of the checks (task 4.6c), against a pretend server that records every call.</summary>
public sealed class CheckAccountsTests
{
    private const string AdminToken = "admin-access-token";
    private const string SecretCode = "SECRETCODE1234567890ab";

    private static DevCredentials Member() =>
        DevCredentials.TryRead(name => name switch
        {
            DevCredentials.UserVariable => "dev-member",
            DevCredentials.PasswordVariable => "dev-password-1",
            _ => null,
        }, out var credentials, out _)
            ? credentials!
            : throw new InvalidOperationException();

    /// <summary>Answers like the server and writes down method, path, token and body of every call.</summary>
    private sealed class PretendServer : HttpMessageHandler
    {
        public List<(string Method, string Path, string? Token, string Body)> Calls { get; } = [];

        public HttpStatusCode AcceptAnswer { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add((request.Method.Method, path, request.Headers.Authorization?.Parameter, body));

            return path switch
            {
                "/api/v1/setup" => new HttpResponseMessage(HttpStatusCode.NoContent),
                "/api/v1/auth/login" => JsonAnswer(new TokenResponse(AdminToken, DateTimeOffset.UtcNow.AddMinutes(15), "refresh", DateTimeOffset.UtcNow.AddDays(30))),
                "/api/v1/admin/invites" => JsonAnswer(new InviteCreatedResponse(
                    Guid.NewGuid(), $"http://pc:5080/invite#v=1&id=abc&code={SecretCode}", ["http://pc:5080"], DateTimeOffset.UtcNow.AddMinutes(60)), HttpStatusCode.Created),
                "/api/v1/invites/accept" => new HttpResponseMessage(AcceptAnswer) { Content = new StringContent("{\"errors\":{\"userName\":[\"This name is already taken.\"]}}") },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage JsonAnswer<T>(T value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = System.Net.Http.Json.JsonContent.Create(value) };
    }

    [Fact]
    public async Task CheckAccounts_UsesTheAdminOnlyForAdminCalls()
    {
        var server = new PretendServer();
        using var http = new HttpClient(server) { BaseAddress = new Uri("http://localhost:5999/") };

        var accounts = await CheckAccounts.SetUpAsync(http, Member(), "Test server", CancellationToken.None);

        // The admin's token travels only to admin/invites.
        Assert.Equal(["/api/v1/admin/invites"], server.Calls.Where(call => call.Token == AdminToken).Select(call => call.Path));
        // The setup, the admin's login and the accept carry no token at all.
        Assert.All(server.Calls.Where(call => call.Path != "/api/v1/admin/invites"), call => Assert.Null(call.Token));
        // The order is the family's order: setup, login, invite, accept.
        Assert.Equal(
            ["/api/v1/setup", "/api/v1/auth/login", "/api/v1/admin/invites", "/api/v1/invites/accept"],
            server.Calls.Select(call => call.Path));
        // The admin is the setup account; the member is the dev user and is made by the accept.
        Assert.Equal(CheckAccounts.AdminUserName, accounts.Admin.UserName);
        Assert.Contains("dev-member", server.Calls.Single(call => call.Path == "/api/v1/invites/accept").Body);
        Assert.Contains(CheckAccounts.AdminUserName, server.Calls.Single(call => call.Path == "/api/v1/setup").Body);
        Assert.DoesNotContain("dev-member", server.Calls.Single(call => call.Path == "/api/v1/setup").Body);
        Assert.Equal(Member().UserName, accounts.Member.UserName);
        Assert.NotEqual(accounts.Member.Password, accounts.Admin.Password);
    }

    [Fact]
    public async Task CheckAccounts_SendsTheCodeOfTheInviteLinkToAccept()
    {
        var server = new PretendServer();
        using var http = new HttpClient(server) { BaseAddress = new Uri("http://localhost:5999/") };

        await CheckAccounts.SetUpAsync(http, Member(), "Test server", CancellationToken.None);

        Assert.Contains(SecretCode, server.Calls.Single(call => call.Path == "/api/v1/invites/accept").Body);
    }

    [Fact]
    public async Task CheckAccounts_AcceptRefused_StopsWithTheServersWords_ButNoSecret()
    {
        var server = new PretendServer { AcceptAnswer = HttpStatusCode.BadRequest };
        using var http = new HttpClient(server) { BaseAddress = new Uri("http://localhost:5999/") };

        var failure = await Assert.ThrowsAsync<VisualCheckException>(() => CheckAccounts.SetUpAsync(http, Member(), "Test server", CancellationToken.None));

        Assert.Contains("400", failure.Message);
        Assert.Contains("already taken", failure.Message);
        Assert.DoesNotContain("dev-password-1", failure.Message);
        Assert.DoesNotContain(SecretCode, failure.Message);
    }

    [Fact]
    public void InviteCode_IsTakenFromTheLink()
    {
        Assert.Equal("abc123", CheckAccounts.CodeOf("http://pc:5080/invite#v=1&id=xyz&code=abc123&also=http%3A%2F%2Fb"));
    }

    [Fact]
    public void InviteLinkWithoutACode_IsAnError()
    {
        Assert.Throws<VisualCheckException>(() => CheckAccounts.CodeOf("http://pc:5080/invite#v=1&id=xyz"));
        Assert.Throws<VisualCheckException>(() => CheckAccounts.CodeOf("http://pc:5080/invite?code=abc"));
    }

    [Fact]
    public void MadeUpPassword_IsLong_AndNewEveryTime()
    {
        var first = CheckAccounts.MadeUpPassword();

        Assert.True(first.Length >= 20);
        Assert.NotEqual(first, CheckAccounts.MadeUpPassword());
    }

    [Fact]
    public void DevAdmin_HasADefaultName_AndTheDevPassword()
    {
        var admin = Member().Admin;

        Assert.Equal(DevCredentials.DefaultAdminUserName, admin.UserName);
        Assert.Equal("dev-password-1", admin.Password);
        Assert.NotEqual(Member().UserName, admin.UserName);
    }

    [Fact]
    public void DevAdmin_NameCanBeSetWithItsVariable()
    {
        DevCredentials.TryRead(name => name switch
        {
            DevCredentials.UserVariable => "dev-member",
            DevCredentials.PasswordVariable => "dev-password-1",
            DevCredentials.AdminUserVariable => "  my-admin ",
            _ => null,
        }, out var credentials, out _);

        Assert.Equal("my-admin", credentials!.Admin.UserName);
    }

    [Fact]
    public void DevAdminName_SameAsTheMember_IsRefused_WithoutShowingNames()
    {
        var ok = DevCredentials.TryRead(name => name switch
        {
            DevCredentials.UserVariable => "samename",
            DevCredentials.PasswordVariable => "dev-password-1",
            DevCredentials.AdminUserVariable => "SameName",
            _ => null,
        }, out _, out var error);

        Assert.False(ok);
        Assert.Contains(DevCredentials.AdminUserVariable, error);
        Assert.DoesNotContain("samename", error, StringComparison.OrdinalIgnoreCase);
    }
}
