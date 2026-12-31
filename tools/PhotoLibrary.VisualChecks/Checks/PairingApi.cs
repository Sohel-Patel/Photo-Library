using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>What the server answered to a try that may have been refused with "too many tries" (429).</summary>
/// <param name="Status">The status of the last answer.</param>
/// <param name="Tries">How many tries were sent until that answer.</param>
/// <param name="RetryAfterSeconds">The <c>Retry-After</c> header of the answer, if it had one.</param>
/// <param name="Title">The "title" of the problem answer, if it had one.</param>
internal sealed record BurnResult(HttpStatusCode Status, int Tries, int? RetryAfterSeconds, string? Title);

/// <summary>
/// The server's login and pairing API, called from this computer, for check 3.5 Part B: it makes pairing codes for the phone to "scan",
/// and it uses up the two "too many tries" limits (the phone's own requests reach the server from the same network address,
/// 127.0.0.1, because <c>adb reverse</c> forwards them through this computer).
/// </summary>
internal sealed class PairingApi(Uri server, DevCredentials credentials) : IDisposable
{
    /// <summary>The device name of this helper's own logins, so the check can tell them from the phone's devices in the database.</summary>
    public const string HelperDeviceName = "PC check helper";

    // The header: a server of check 5.4 treats everything else on this computer as the home network (plain HTTP is then refused).
    private readonly HttpClient _http = new() { BaseAddress = server, DefaultRequestHeaders = { { "X-Check-On-The-Server-PC", "1" } } };

    public async Task<Guid> ServerIdAsync(CancellationToken token) =>
        (await _http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", token))?.ServerId
            ?? throw new VisualCheckException("The server gave no ServerId.");

    /// <summary>Logs in as the dev user (the person who owns the codes) and makes a new pairing code. A new code cancels the older unused ones.</summary>
    public async Task<PairingCodeResponse> MakeCodeAsync(CancellationToken token)
    {
        using var login = await _http.PostAsJsonAsync(
            "api/v1/auth/login",
            new LoginRequest { UserName = credentials.UserName, Password = credentials.Password, DeviceName = HelperDeviceName },
            token);
        if (!login.IsSuccessStatusCode)
        {
            throw new VisualCheckException($"The helper could not log in to make a pairing code (the server answered {(int)login.StatusCode}).");
        }

        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>(token))!;
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/pairing-codes");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var response = await _http.SendAsync(request, token);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new VisualCheckException($"The server did not make a pairing code (it answered {(int)response.StatusCode}).");
        }

        return (await response.Content.ReadFromJsonAsync<PairingCodeResponse>(token))!;
    }

    /// <summary>Sends wrong pairing tries until the server says 429 (at most <paramref name="limit"/> tries).</summary>
    public Task<BurnResult> UseUpPairingTriesAsync(CancellationToken token, int limit = 40) =>
        BurnAsync("api/v1/devices/pair", () => JsonContent.Create(new PairRequest { Code = "AAAAAAAAAAAAAAAAAAAAAA", DeviceName = HelperDeviceName }), limit, token);

    /// <summary>
    /// Sends wrong logins for a user that does not exist until the server says 429 (at most <paramref name="limit"/> tries). A user that does
    /// not exist cannot be locked out, so the dev user's account stays free.
    /// </summary>
    public Task<BurnResult> UseUpLoginTriesAsync(CancellationToken token, int limit = 60) =>
        BurnAsync(
            "api/v1/auth/login",
            () => JsonContent.Create(new LoginRequest { UserName = "nobody-at-all", Password = "not a password 1", DeviceName = HelperDeviceName }),
            limit,
            token);

    private async Task<BurnResult> BurnAsync(string path, Func<HttpContent> body, int limit, CancellationToken token)
    {
        var last = new BurnResult(HttpStatusCode.OK, 0, null, null);
        for (var tries = 1; tries <= limit; tries++)
        {
            using var response = await _http.PostAsync(path, body(), token);
            last = new BurnResult(response.StatusCode, tries, null, null);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                int? retry = response.Headers.TryGetValues("Retry-After", out var values) && int.TryParse(values.First(), out var seconds) ? seconds : null;
                string? title = null;
                try
                {
                    using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
                    title = problem.RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;
                }
                catch (JsonException)
                {
                    // no problem text: the title stays empty
                }

                return last with { RetryAfterSeconds = retry, Title = title };
            }
        }

        return last;
    }

    public void Dispose() => _http.Dispose();
}
