using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;

namespace PhotoLibrary.UI.Auth;

/// <summary>The result of a login: either it worked, or a message to show to the person.</summary>
public sealed record LoginResult(bool Succeeded, string? ErrorMessage)
{
    public static readonly LoginResult Success = new(true, null);

    public static LoginResult Failed(string message) => new(false, message);
}

/// <summary>Why a pairing with a QR code did not work.</summary>
public enum PairProblem
{
    None,

    /// <summary>The server refused the code: used, expired or not valid (the message is the server's own words).</summary>
    CodeRefused,

    /// <summary>The server said "too many tries" (429). This is NOT a bad code: the code was not looked at and may still work in a minute.</summary>
    TooManyTries,

    CannotReach,

    /// <summary>Another server answered at the address. The code was not sent.</summary>
    DifferentServer,

    /// <summary>Anything else (for example a server error).</summary>
    Other,
}

/// <summary>The result of a pairing: logged in as <see cref="UserName"/>, or a message to show to the person. Never holds the code.</summary>
public sealed record PairResult(PairProblem Problem, string? Message, string? UserName)
{
    public bool Succeeded => Problem == PairProblem.None;
}

/// <summary>
/// Login, logout and the access token for API requests. It keeps the token pair in an <see cref="ITokenStore"/>
/// and gets a new pair by itself before the access token ends:
/// <list type="number">
/// <item>a timer fires when 20 % of the access token's life is left;</item>
/// <item>before each request, <see cref="GetAccessTokenAsync"/> refreshes first if that moment has passed
/// (timers are slowed down in background tabs and when the laptop sleeps);</item>
/// <item>if the server still says 401, <see cref="AuthorizingHandler"/> asks <see cref="RefreshAsync"/> once more.</item>
/// </list>
/// If the server refuses the refresh token, the tokens are deleted: the person must log in again.
/// </summary>
/// <param name="http">Talks to the server WITHOUT <see cref="AuthorizingHandler"/> (login and refresh need no token).</param>
/// <param name="random">
/// A number from 0 up to (not including) 1, used to spread the timers of several tabs (see <see cref="MaxJitterOfLast20Percent"/>).
/// Default: a real random number. Tests give a fixed number.
/// </param>
public sealed partial class AuthSession(
    HttpClient http, ITokenStore store, ICrossTabLock crossTabLock, TimeProvider time, Func<double>? random = null, string client = LoginClients.Web) : IDisposable
{
    /// <summary>
    /// The refresh timer waits a random extra part of the last 20 % of the access token's life, at most this much
    /// (a quarter: 45 s for a 15-minute token). Without navigator.locks (plain http on the home network) two
    /// tabs would otherwise refresh at the very same moment with the same one-time refresh token, and the
    /// server would log the browser out. With this spread the first tab refreshes and the other finds the new
    /// pair in the store. Two tabs that both make a request within a few milliseconds of each other in that
    /// time can still collide (then the person logs in again): a small risk we accept without a lock.
    /// </summary>
    public const double MaxJitterOfLast20Percent = 0.25;

    /// <summary>The name of the lock that all tabs share while one of them refreshes.</summary>
    public const string RefreshLockName = "photolibrary-token-refresh";

    /// <summary>The server said 429 to a login. The same words as the server's own answer; the app shows them even if the answer's text differs.</summary>
    public const string TooManyTries = "Too many tries. Wait a minute and try again.";

    public const string CannotReachServer ="Cannot reach the server. Check that it is running, then try again.";

    /// <summary>The words of the login page after the admin turned this account off (same as the server's answer to a login).</summary>
    public const string AccountTurnedOffText = "This account is turned off. Ask the person who runs the server.";

    /// <summary>The admin's right password on the phone (task 4.6g). The admin account is for the server only.</summary>
    public const string AdminNotOnPhoneText =
        "This is the admin account. It is only for running the server on a computer. Log in with your own family account, or ask for an invite.";

    /// <summary>
    /// Why the person was logged out without asking for it (task 4.6e): the account was turned off while a page was open.
    /// Null otherwise. The login page shows it; the next good login clears it.
    /// </summary>
    public string? LoggedOutNotice { get; private set; }

    private readonly SemaphoreSlim _refreshInThisTab = new(1, 1);
    private Task _runningRefresh = Task.CompletedTask;
    private ITimer? _timer;
    private volatile bool _timerPaused;

    /// <summary>Raised after login, logout, and when a refused refresh logs the person out.</summary>
    public event Action? LoginStateChanged;

    /// <summary>How many times this session asked the server for a new pair (for tests and the visual check).</summary>
    public int RefreshCount { get; private set; }

    /// <summary>Call once when the app starts: plans the next refresh for tokens saved earlier.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var tokens = await store.ReadAsync(cancellationToken);
        if (tokens is not null)
        {
            ScheduleRefresh(tokens);
        }
    }

    public async Task<bool> IsLoggedInAsync(CancellationToken cancellationToken) =>
        await store.ReadAsync(cancellationToken) is not null;

    /// <summary>
    /// The name of the logged-in person, read from the saved login: no question to the server, so it is known at once, also while the server is
    /// off or was just found at a new address. Null when nobody is logged in (or the saved login holds no readable name).
    /// </summary>
    public async Task<string?> GetUserNameAsync(CancellationToken cancellationToken) =>
        await store.ReadAsync(cancellationToken) is { } tokens ? AccessTokenFacts.UserName(tokens.AccessToken) : null;

    /// <summary>Logs in. On success the tokens are saved; on failure nothing is saved and the message says why.</summary>
    public async Task<LoginResult> LoginAsync(string userName, string password, string deviceName, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync(
                "api/v1/auth/login",
                new LoginRequest { UserName = userName, Password = password, DeviceName = deviceName, Client = client },
                cancellationToken);
        }
        catch (Connect.DifferentServerException different)
        {
            return LoginResult.Failed(different.Message); // another server answers there: the password was not sent
        }
        catch (HttpRequestException)
        {
            return LoginResult.Failed(CannotReachServer);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // Always our own calm words: this is not "wrong password" (the password was not even looked at).
                return LoginResult.Failed(TooManyTries);
            }

            if (!response.IsSuccessStatusCode)
            {
                // The right password, but not allowed in (task 4.6g): the app says it in its own clear words, whatever the server's title is.
                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    switch (await ReadReasonAsync(response, cancellationToken))
                    {
                        case AuthReasons.AdminNotOnPhone:
                            return LoginResult.Failed(AdminNotOnPhoneText);
                        case AuthReasons.AccountDisabled:
                            return LoginResult.Failed(AccountTurnedOffText);
                    }
                }

                return LoginResult.Failed(await ReadProblemTitleAsync(response, cancellationToken)
                    ?? $"Login did not work (the server answered {(int)response.StatusCode}).");
            }

            var answer = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
                ?? throw new InvalidOperationException("The server sent an empty token answer.");
            if (RefusesAdminToken(answer))
            {
                return LoginResult.Failed(AdminNotOnPhoneText); // an old or changed server: nothing is saved
            }

            await SaveAsync(answer, response, cancellationToken);
        }

        LoggedOutNotice = null;
        LoginStateChanged?.Invoke();
        return LoginResult.Success;
    }

    /// <summary>
    /// Logs in with a pairing code from a QR code (no password). The request goes through the app's guarded chain, which asks
    /// the server who it is BEFORE anything is sent: another server gets nothing, not even the code. On success the tokens
    /// are saved exactly like after <see cref="LoginAsync"/>; on failure nothing is saved. The code is only ever in the body of
    /// this one request: it is never put in a message, an exception or a log.
    /// </summary>
    public Task<PairResult> PairAsync(string code, string deviceName, CancellationToken cancellationToken) =>
        PairAsync(code, deviceName, endOldLogin: false, cancellationToken);

    /// <param name="endOldLogin">
    /// This phone is logged in already and the person agreed to log in with the code instead. The old login stays untouched
    /// until the pairing worked: a refused code, a busy server or a network problem keeps the old tokens exactly as they were.
    /// Only after the new tokens are saved is the old device logged out on the server (with the OLD access token, best effort:
    /// if that cannot be sent, the old refresh token simply ends by itself later).
    /// </param>
    public async Task<PairResult> PairAsync(string code, string deviceName, bool endOldLogin, CancellationToken cancellationToken)
    {
        var name = DeviceNames.FromPhone(deviceName, null);
        var oldTokens = endOldLogin ? await store.ReadAsync(cancellationToken) : null;
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync(
                "api/v1/devices/pair", new PairRequest { Code = code, DeviceName = name }, cancellationToken);
        }
        catch (Connect.DifferentServerException different)
        {
            return new PairResult(PairProblem.DifferentServer, different.Message, null);
        }
        catch (HttpRequestException)
        {
            return new PairResult(PairProblem.CannotReach, CannotReachServer, null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // Always our own calm words: this is not a bad code, and the answer's text is not shown as it comes.
                return new PairResult(PairProblem.TooManyTries, Connect.PairingTexts.TooManyTries, null);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new PairResult(
                    PairProblem.CodeRefused,
                    await ReadProblemTitleAsync(response, cancellationToken) ?? Connect.PairingTexts.CodeNotValid,
                    null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new PairResult(
                    PairProblem.Other, $"Pairing did not work (the server answered {(int)response.StatusCode}).", null);
            }

            PairResponse? answer;
            try
            {
                answer = await response.Content.ReadFromJsonAsync<PairResponse>(cancellationToken);
            }
            catch (JsonException)
            {
                answer = null;
            }

            if (answer?.Tokens is null)
            {
                return new PairResult(PairProblem.Other, "The server sent an answer the app does not understand.", null);
            }

            if (RefusesAdminToken(answer.Tokens))
            {
                return new PairResult(PairProblem.Other, AdminNotOnPhoneText, null);
            }

            await SaveAsync(answer.Tokens, response, cancellationToken);
            if (oldTokens is not null)
            {
                await LogOutOldDeviceAsync(oldTokens, cancellationToken);
            }

            LoginStateChanged?.Invoke();
            return new PairResult(PairProblem.None, null, answer.UserName);
        }
    }

    /// <summary>Tells the server that the old device of this phone is gone. The new login is already saved, so a failure here changes nothing for the person.</summary>
    private async Task LogOutOldDeviceAsync(StoredTokens old, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/logout");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", old.AccessToken);
            using var _ = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            // The old refresh token ends by itself later.
        }
    }

    /// <summary>
    /// The access token to send, refreshed first if needed. Null when nobody is logged in
    /// (or the server refused the refresh: then the person is logged out now).
    /// </summary>
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        var tokens = await store.ReadAsync(cancellationToken);
        if (tokens is null)
        {
            return null;
        }

        return tokens.NeedsRefresh(time.GetUtcNow())
            ? await RefreshAsync(tokens.AccessToken, cancellationToken)
            : tokens.AccessToken;
    }

    /// <summary>
    /// Gets a new pair, unless another tab (or another request in this tab) already did: then that pair is used.
    /// </summary>
    /// <param name="oldAccessToken">The access token that is too old or that the server refused.</param>
    /// <returns>The new access token, or null if the person is logged out now.</returns>
    /// <exception cref="HttpRequestException">The server cannot be reached. The tokens are kept.</exception>
    /// <remarks>
    /// A refresh that has begun is always finished, also when the caller is cancelled (task 5.3c, risk R3): the server gives a new refresh token
    /// for the old one only once. Cut between the server's answer and the saving, the phone would keep the old one, and the login would be lost.
    /// </remarks>
    public async Task<string?> RefreshAsync(string oldAccessToken, CancellationToken cancellationToken)
    {
        await _refreshInThisTab.WaitAsync(cancellationToken);
        var refresh = RefreshToTheEndAsync(oldAccessToken); // lets go of _refreshInThisTab itself
        _runningRefresh = refresh;
        _ = refresh.ContinueWith(
            static ended => _ = ended.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return await refresh.WaitAsync(cancellationToken);
    }

    /// <summary>Ends when no refresh is on its way any more, however it ended. For a background job, which must not let the phone sleep before.</summary>
    public async Task WaitForRefreshAsync()
    {
        try
        {
            await _runningRefresh;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The one who asked for it hears about it.
        }
    }

    /// <summary>
    /// No refresh by the clock until <see cref="ResumeTimerAsync"/>. For the phone app while it is not on the screen: Android can freeze or end it at
    /// any moment, also between the server's answer and the saving, and then the login is lost (seen in check 5.3). Nothing else changes: every
    /// request refreshes first when it is time.
    /// </summary>
    public void PauseTimer()
    {
        _timerPaused = true;
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>The app is on the screen again: refresh by the clock, at once when it is overdue.</summary>
    public async Task ResumeTimerAsync()
    {
        _timerPaused = false;
        if (await store.ReadAsync(CancellationToken.None) is { } tokens)
        {
            ScheduleRefresh(tokens);
        }
    }

    private async Task<string?> RefreshToTheEndAsync(string oldAccessToken)
    {
        var cancellationToken = CancellationToken.None;
        try
        {
            await using var otherTabsWait = await crossTabLock.AcquireAsync(RefreshLockName, cancellationToken);

            // Read again inside the lock: someone else may have refreshed while we waited.
            var tokens = await store.ReadAsync(cancellationToken);
            if (tokens is null)
            {
                return null;
            }

            if (tokens.AccessToken != oldAccessToken && !tokens.NeedsRefresh(time.GetUtcNow()))
            {
                return tokens.AccessToken;
            }

            RefreshCount++;
            using var response = await http.PostAsJsonAsync(
                "api/v1/auth/refresh", new RefreshRequest { RefreshToken = tokens.RefreshToken }, cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // The refresh token is too old, revoked, or was used twice: log in again. When the admin turned the account off, the
                // login page says so (a calm notice, not "wrong password").
                LoggedOutNotice = await ReadReasonAsync(response, cancellationToken) == AuthReasons.AccountDisabled ? AccountTurnedOffText : null;
                await ForgetTokensAsync(cancellationToken);
                LoginStateChanged?.Invoke();
                return null;
            }

            response.EnsureSuccessStatusCode(); // other errors: keep the tokens and try again later
            return (await SaveAsync(response, cancellationToken)).AccessToken;
        }
        finally
        {
            _refreshInThisTab.Release();
        }
    }

    /// <summary>
    /// Logs out: tells the server (so the refresh token stops working there too), then deletes the tokens.
    /// The tokens are deleted even if the server cannot be reached.
    /// </summary>
    public async Task LogoutAsync(CancellationToken cancellationToken)
    {
        var tokens = await store.ReadAsync(cancellationToken);
        if (tokens is not null)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/logout");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
                using var _ = await http.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException)
            {
                // The server is down: still log out here. The refresh token ends by itself later.
            }
        }

        await ForgetTokensAsync(cancellationToken);
        LoginStateChanged?.Invoke();
    }

    /// <summary>
    /// Deletes the tokens on this device only, without telling the server. For when the person leaves a server that cannot
    /// be told (it is off, or another server answers at its address, and it must not get the old server's token).
    /// </summary>
    public async Task ForgetLocallyAsync(CancellationToken cancellationToken)
    {
        await ForgetTokensAsync(cancellationToken);
        LoginStateChanged?.Invoke();
    }

    private async Task<StoredTokens> SaveAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var answer = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
            ?? throw new InvalidOperationException("The server sent an empty token answer.");
        return await SaveAsync(answer, response, cancellationToken);
    }

    /// <param name="response">The answer that carried the tokens (its Date header tells the server's clock).</param>
    private async Task<StoredTokens> SaveAsync(TokenResponse answer, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var tokens = StoredTokens.From(answer, response.Headers.Date, time.GetUtcNow());
        await store.SaveAsync(tokens, cancellationToken);
        ScheduleRefresh(tokens);
        return tokens;
    }

    private async Task ForgetTokensAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        _timer = null;
        await store.DeleteAsync(cancellationToken);
    }

    /// <summary>Plans the timer for the moment the pair should be refreshed.</summary>
    private void ScheduleRefresh(StoredTokens tokens)
    {
        if (_timerPaused)
        {
            return;
        }

        var wait = tokens.RefreshAtUtc - time.GetUtcNow();
        if (wait < TimeSpan.Zero)
        {
            wait = TimeSpan.Zero; // overdue: refresh now, no extra waiting
        }
        else
        {
            // A random part of the last 20 % (never past the end of the access token).
            var last20Percent = tokens.ExpiresAtUtc - tokens.RefreshAtUtc;
            var fraction = Math.Clamp((random ?? Random.Shared.NextDouble)(), 0, 1) * MaxJitterOfLast20Percent;
            wait += last20Percent * fraction;
        }

        _timer?.Dispose();
        _timer = time.CreateTimer(_ => _ = OnTimerAsync(), null, wait, Timeout.InfiniteTimeSpan);
    }

    private async Task OnTimerAsync()
    {
        try
        {
            await GetAccessTokenAsync(CancellationToken.None); // refreshes if it is time

            // Another tab may have refreshed: then plan the timer for that pair.
            if (await store.ReadAsync(CancellationToken.None) is { } tokens)
            {
                ScheduleRefresh(tokens);
            }
        }
        catch (HttpRequestException)
        {
            // Server not reachable now: the next request (or the next timer) tries again.
            _timer?.Dispose();
            _timer = _timerPaused ? null : time.CreateTimer(_ => _ = OnTimerAsync(), null, RetryAfterError, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>After a failed refresh (server not reachable), the timer tries again this much later.</summary>
    public static readonly TimeSpan RetryAfterError = TimeSpan.FromSeconds(30);

    /// <summary>The "title" of the server's problem answer, for example "Wrong user name or password, ...".</summary>
    private static async Task<string?> ReadProblemTitleAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return json.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The "reason" of a refused answer (see <see cref="AuthReasons"/>), or null.</summary>
    private static async Task<string?> ReadReasonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty(AuthReasons.FieldName, out var reason) && reason.ValueKind == JsonValueKind.String
                    ? reason.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _refreshInThisTab.Dispose();
    }
}
