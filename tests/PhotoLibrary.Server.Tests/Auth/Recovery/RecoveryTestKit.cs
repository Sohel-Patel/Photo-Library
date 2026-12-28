using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Admin.Recovery;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Tests.Devices;

namespace PhotoLibrary.Server.Tests.Auth.Recovery;

/// <summary>Small helpers for the tests of the admin's recovery code (task 4.10).</summary>
internal static class RecoveryTestKit
{
    public const string NewPassword = "a brand new password";

    /// <summary>Runs the setup wizard's last request and returns the first recovery code from its answer.</summary>
    public static async Task<string> SetupAsync(ApiTestServer server)
    {
        var response = await server.SetupAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<SetupResponse>();
        Assert.False(string.IsNullOrWhiteSpace(body?.RecoveryCode));
        return body!.RecoveryCode;
    }

    public static Task<HttpResponseMessage> RecoverAsync(
        ApiTestServer server, string code, string userName = ApiTestServer.AdminName, string newPassword = NewPassword) =>
        server.Client.PostAsJsonAsync("/api/v1/auth/recover",
            new RecoverRequest { UserName = userName, RecoveryCode = code, NewPassword = newPassword });

    public static async Task<string> RecoverOkAsync(ApiTestServer server, string code, string newPassword = NewPassword)
    {
        var response = await RecoverAsync(server, code, newPassword: newPassword);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RecoverResponse>())!.NewRecoveryCode;
    }

    public static Task<HttpResponseMessage> MakeCodeAsync(ApiTestServer server, TokenResponse token, string currentPassword) =>
        PairingTestKit.SendAsync(server, HttpMethod.Post, "/api/v1/admin/recovery-code", token.AccessToken,
            new MakeRecoveryCodeRequest { CurrentPassword = currentPassword });

    public static async Task<RecoveryCodeStatusResponse> StatusAsync(ApiTestServer server, TokenResponse token)
    {
        var response = await server.GetAsync("/api/v1/admin/recovery-code", token.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RecoveryCodeStatusResponse>())!;
    }

    /// <summary>Logs in as the admin with the given password; fails the test if it does not work.</summary>
    public static async Task<TokenResponse> LoginAdminAsync(this ApiTestServer server, string password)
    {
        var response = await server.LoginAsync(ApiTestServer.AdminName, password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    public static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())?.Title;
}
