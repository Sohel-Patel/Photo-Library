using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Devices;

namespace PhotoLibrary.Server.Tests.Invites;

/// <summary>Short helpers so each invite test reads like a list of steps.</summary>
internal static class InviteTestKit
{
    public const string GoodPassword = "a good long password";

    /// <summary>A server with a home network (192.168.1.20) and a high limit for invite tries (the tests of the limit set their own).</summary>
    public static ApiTestServer NewServer(IDictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>(extraSettings ?? new Dictionary<string, string?>());
        settings.TryAdd("Auth:InviteAttemptsPerMinute", "1000");
        return PairingTestKit.NewServer(settings);
    }

    public static Task<HttpResponseMessage> SendAsync(
        ApiTestServer server, HttpMethod method, string path, string? accessToken = null, object? body = null, string? host = null) =>
        PairingTestKit.SendAsync(server, method, path, accessToken, body, host);

    public static Task<HttpResponseMessage> CreateInviteAsync(ApiTestServer server, TokenResponse admin, string? label = null, string? host = null) =>
        SendAsync(server, HttpMethod.Post, "/api/v1/admin/invites", admin.AccessToken, new InviteCreateRequest { Label = label }, host);

    /// <summary>Makes an invite and fails the test if the server refuses.</summary>
    public static async Task<InviteCreatedResponse> MakeInviteAsync(ApiTestServer server, TokenResponse admin, string? label = null, string? host = null)
    {
        var response = await CreateInviteAsync(server, admin, label, host);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InviteCreatedResponse>())!;
    }

    /// <summary>The secret part of the QR text: the value after "code=".</summary>
    public static string CodeOf(InviteCreatedResponse made)
    {
        const string marker = "&code=";
        var start = made.InviteLink.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var end = made.InviteLink.IndexOf('&', start);
        return end < 0 ? made.InviteLink[start..] : made.InviteLink[start..end];
    }

    public static Task<HttpResponseMessage> PeekAsync(ApiTestServer server, string code) =>
        SendAsync(server, HttpMethod.Post, "/api/v1/invites/peek", body: new InvitePeekRequest { Code = code });

    public static Task<HttpResponseMessage> AcceptAsync(
        ApiTestServer server, string code, string userName = "anna", string password = GoodPassword, string deviceName = "Galaxy S21 FE") =>
        SendAsync(server, HttpMethod.Post, "/api/v1/invites/accept",
            body: new InviteAcceptRequest { Code = code, UserName = userName, Password = password, DeviceName = deviceName });

    /// <summary>Accepts an invite and fails the test if the server refuses.</summary>
    public static async Task<PairResponse> AcceptOkAsync(
        ApiTestServer server, string code, string userName = "anna", string password = GoodPassword, string deviceName = "Galaxy S21 FE")
    {
        var response = await AcceptAsync(server, code, userName, password, deviceName);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PairResponse>())!;
    }

    public static async Task<IReadOnlyList<InviteListItem>> ListAsync(ApiTestServer server, TokenResponse admin)
    {
        var response = await SendAsync(server, HttpMethod.Get, "/api/v1/admin/invites", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<InviteListItem>>())!;
    }

    public static Task<HttpResponseMessage> CancelAsync(ApiTestServer server, TokenResponse admin, Guid id) =>
        SendAsync(server, HttpMethod.Delete, $"/api/v1/admin/invites/{id}", admin.AccessToken);

    /// <summary>The text of a problem answer (the "title" of the 401 / 409 answers).</summary>
    public static Task<string?> ProblemTitleAsync(HttpResponseMessage response) => PairingTestKit.ProblemTitleAsync(response);

    /// <summary>The words of one field of a 400 answer (for example "userName" or "password"), or null when the field has none.</summary>
    public static async Task<string?> FieldErrorAsync(HttpResponseMessage response, string field)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("errors").TryGetProperty(field, out var messages) ? messages[0].GetString() : null;
    }
}
