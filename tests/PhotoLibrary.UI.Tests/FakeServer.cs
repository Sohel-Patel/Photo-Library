using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Contracts.Setup;

namespace PhotoLibrary.UI.Tests;

/// <summary>
/// A pretend server in memory. It answers login, refresh, logout, me and one test endpoint like the
/// real server does: a refresh token works once, access tokens end after <see cref="AccessTokenLifetime"/>,
/// and every token answer has a Date header with the server's clock.
/// It also plays the setup wizard's part of the server (server/info and the setup endpoints, see "Setup wizard" below).
/// </summary>
internal sealed class FakeServer(FakeTimeProvider deviceClock) : HttpMessageHandler
{
    public const string UserName = "admin";
    public const string Password = "right password";

    /// <summary>The admin's first recovery code in the answer of <c>POST setup</c> (task 4.10).</summary>
    public const string FirstRecoveryCode = "7K2M-QX9D-HT4R-8BNE-3WZC";

    /// <summary>The password the server accepts now. Starts as <see cref="Password"/>; <c>auth/password</c> changes it.</summary>
    public string CurrentPassword { get; private set; } = Password;
    public const string WrongPasswordMessage = "Wrong user name or password, or the account is locked for a while.";

    private readonly Dictionary<string, DateTimeOffset> _accessTokens = [];
    private readonly Dictionary<string, string> _refreshOfAccess = [];

    /// <summary>The access token of every logout request, in order (which device was logged out).</summary>
    public List<string> LoggedOutAccessTokens { get; } = [];
    private string? _validRefreshToken;
    private int _issued;

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How far the server's clock is ahead of the device's clock (negative: behind).</summary>
    public TimeSpan ServerClockAhead { get; set; } = TimeSpan.Zero;

    /// <summary>True: every request fails as if the server was switched off.</summary>
    public bool IsDown { get; set; }

    /// <summary>The test endpoint answers 401 this many more times, even with a valid token.</summary>
    public int RejectNextTestRequests { get; set; }

    /// <summary>When set, a refresh waits until the test completes it (to test two requests at the same time).</summary>
    public TaskCompletionSource? RefreshGate { get; set; }

    public int RefreshCalls { get; private set; }

    /// <summary>When set, a refresh is refused with this "reason" (for example AccountDisabled), like a server whose admin turned the account off.</summary>
    public string? RefreshRefusalReason { get; set; }

    public int LogoutCalls { get; private set; }

    public int TestCalls { get; private set; }

    /// <summary>How many requests carried an access token (the app must not send one to a server it did not log in to).</summary>
    public int RequestsWithToken { get; private set; }

    /// <summary>Every request that reached the server, in order, for example "POST /api/v1/auth/login" or "GET /api/v1/test +token".</summary>
    public List<string> Log { get; } = [];

    /// <summary>The address of every request that reached the server, in order (to see WHERE a request went).</summary>
    public List<Uri> Uris { get; } = [];

    /// <summary>Addresses (<c>host:port</c>) that nobody answers at: a request to them fails as if that computer was off.</summary>
    public HashSet<string> UnreachableHosts { get; } = [];

    /// <summary>The encrypted port that <c>server/info</c> names (task 5.4), or null.</summary>
    public int? HttpsPort { get; set; }

    /// <summary>The server says that it accepts only encrypted connections (from version 0.6).</summary>
    public bool HttpsOnly { get; set; }

    /// <summary>Addresses (<c>host:port</c>) with an encrypted connection, and the key that the computer there shows (see <c>PretendTls</c>).</summary>
    public Dictionary<string, byte[]> EncryptedAt { get; } = [];

    /// <summary>Every look at a key of <see cref="EncryptedAt"/>, also the ones that ended there.</summary>
    public List<string> Handshakes { get; } = [];

    /// <summary>Addresses (<c>host:port</c>) where <c>server/info</c> gives another server id (another computer behind that address).</summary>
    public Dictionary<string, Guid> ServerIdByHost { get; } = [];

    /// <summary>
    /// Other computers on the pretend network (<c>host:port</c>): each one answers by itself (task 4.9d). Their requests are also in
    /// <see cref="Uris"/> and <see cref="Log"/>.
    /// </summary>
    public Dictionary<string, HttpMessageInvoker> Computers { get; } = [];

    /// <summary>What a signed link to an original (<c>/api/v1/files/...</c>) answers; null: 404. It needs no login.</summary>
    public Func<HttpResponseMessage>? FileAnswer { get; set; }

    /// <summary>What <c>server/key</c> answers (needs a login); null: 404, like a server from before task 4.9b.</summary>
    public byte[]? PublicKey { get; set; }

    // ----- Pairing with a QR code (POST devices/pair) -----

    /// <summary>The code that logs a phone in. Single use, like the real server's.</summary>
    public string? ValidPairingCode { get; set; }

    public HashSet<string> UsedPairingCodes { get; } = [];

    public HashSet<string> ExpiredPairingCodes { get; } = [];

    /// <summary>True: <c>devices/pair</c> answers 429, like the real server's rate limit.</summary>
    public bool TooManyPairTries { get; set; }

    /// <summary>True: <c>auth/login</c> answers 429 (with words of its own, so a test can see that the app shows its own calm words).</summary>
    public bool TooManyLoginTries { get; set; }

    /// <summary>The device name of every pairing that logged a phone in.</summary>
    public List<string> PairedDeviceNames { get; } = [];

    // ----- Invites and the phone's login rules (task 4.6g) -----

    /// <summary>The invite code that makes an account. Single use, like the real server's.</summary>
    public string? ValidInviteCode { get; set; }

    public HashSet<string> UsedInviteCodes { get; } = [];

    public HashSet<string> ExpiredInviteCodes { get; } = [];

    public HashSet<string> CancelledInviteCodes { get; } = [];

    /// <summary>True: <c>invites/peek</c> and <c>invites/accept</c> answer 429, like the real server's rate limit.</summary>
    public bool TooManyInviteTries { get; set; }

    /// <summary>User names that <c>invites/accept</c> refuses with the server's words under "userName".</summary>
    public HashSet<string> TakenNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int MinPasswordLength { get; set; } = 8;

    /// <summary>The name, password and device name of every account that was made (never the code).</summary>
    public List<(string UserName, string Password, string DeviceName)> AcceptedAccounts { get; } = [];

    /// <summary>How many <c>invites/peek</c> requests came.</summary>
    public int PeekCalls => Log.Count(entry => entry.StartsWith("POST /api/v1/invites/peek", StringComparison.Ordinal));

    /// <summary>The <c>client</c> of every login request ("web" or "phone").</summary>
    public List<string> LoginClients { get; } = [];

    /// <summary>True: the user of <c>auth/login</c> is the admin: a phone login with the right password is refused (403, AdminNotOnPhone).</summary>
    public bool LoginUserIsAdmin { get; set; }

    /// <summary>True: the account is turned off: a right password gets 403, AccountDisabled.</summary>
    public bool AccountIsOff { get; set; }

    /// <summary>True: the access tokens are made like real JWTs (header.payload.signature) with the role Admin, so the app's own role check can be tried.</summary>
    public bool IssueAdminJwt { get; set; }

    /// <summary>The password of the user; <c>auth/password</c> changes it. (Login uses <see cref="Password"/> until a test changes it here.)</summary>
    public int PasswordChanges { get; private set; }

    /// <summary>How many times someone asked "who are you?" (<c>server/info</c>).</summary>
    public int InfoCalls => Log.Count(entry => entry == "GET /api/v1/server/info");

    public DateTimeOffset ServerNow => deviceClock.GetUtcNow() + ServerClockAhead;

    /// <summary>The pretend library behind <c>timeline/buckets</c> and <c>assets</c> (empty to begin with). Both need a login.</summary>
    public FakeTimeline Timeline { get; } = new();

    // ----- Setup wizard -----
    // Starts as a server in normal mode with setup done (all the older tests use it like that).
    // A wizard test calls StartInSetupMode() or StartBeforeSetup().

    /// <summary>True once an account exists (the same rule as the real server).</summary>
    public bool SetupDone { get; set; } = true;

    /// <summary>The storage folder; null while the server runs in setup mode.</summary>
    public string? StorageFolder { get; set; } = @"D:\PhotoLibrary";

    public string? ServerName { get; set; }

    /// <summary>The id that <c>server/info</c> gives (the real server makes a random one once).</summary>
    public Guid? ServerId { get; set; } = DefaultServerId;

    public static readonly Guid DefaultServerId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>
    /// When set, <c>server/info</c> answers with this instead of the normal answer: another website's HTML page, a
    /// server that waits, or an exception (a certificate problem). The token is the caller's cancellation.
    /// </summary>
    public Func<CancellationToken, Task<HttpResponseMessage>>? InfoAnswer { get; set; }

    /// <summary>What <c>server/status</c> answers (needs a login). Default: 120 GB of room, uploads accepted.</summary>
    public ServerStatusResponse Status { get; set; } = new(
        RoomBytes: 120L * 1024 * 1024 * 1024,
        LimitedBy: "Disk",
        UploadsAccepted: true,
        Reason: null,
        UserUsedBytes: 5L * 1024 * 1024 * 1024,
        UserQuotaBytes: null,
        MaxUploadSizeBytes: 4096L * 1024 * 1024,
        MaxHashesPerCheck: 1000,
        AcceptedMimeTypes: ["image/jpeg", "video/mp4"]);

    public int? FixedMaxStorageGb { get; set; }

    /// <summary>What <c>check-folder</c> answers. Default: a good folder on a big disk (1000 GB, 800 GB free).</summary>
    public Func<string, FolderCheckResponse> CheckFolderAnswer { get; set; } = path => GoodFolder(path);

    public List<DriveResponse> Drives { get; } =
    [
        new(@"C:\", "Fixed", 500L * Gb, 100L * Gb, IsSystemDrive: true, @"C:\PhotoLibrary", IsRecommended: false),
        new(@"D:\", "Fixed", 1000L * Gb, 800L * Gb, IsSystemDrive: false, @"D:\PhotoLibrary", IsRecommended: true),
    ];

    /// <summary>When set, <c>setup/storage</c> answers 400 with this message under "path".</summary>
    public string? RefuseStorageWith { get; set; }

    /// <summary>The folder that already holds a library: choosing it ends the setup (accounts exist).</summary>
    public bool ChosenFolderHasLibrary { get; set; }

    /// <summary>After a folder was chosen, this many <c>server/info</c> calls fail (the restart) before the server is back.</summary>
    public int RestartInfoFailures { get; set; } = 2;

    /// <summary>The server never comes back after the restart.</summary>
    public bool NeverComesBack { get; set; }

    /// <summary>When set, <c>POST setup</c> answers 400 with these errors (field name to messages).</summary>
    public Dictionary<string, string[]>? SetupErrors { get; set; }

    /// <summary>When true, <c>POST setup</c> answers 409: someone else finished the setup first.</summary>
    public bool SetupAlreadyDoneByOther { get; set; }

    public List<string> PhoneAddresses { get; } = ["http://192.168.1.20:5080"];

    public List<(string Path, bool ConfirmWarnings)> ChosenFolders { get; } = [];

    public List<SetupRequest> SetupRequests { get; } = [];

    private bool _restarting;
    private int _restartFailuresLeft;
    private string? _chosenFolder;

    private const long Gb = 1024L * 1024 * 1024;

    /// <summary>No storage folder yet: the server runs in setup mode and the wizard chooses one.</summary>
    public void StartInSetupMode()
    {
        StorageFolder = null;
        SetupDone = false;
    }

    /// <summary>The storage folder is known (config file), but there is no account yet.</summary>
    public void StartBeforeSetup() => SetupDone = false;

    public static FolderCheckResponse GoodFolder(string path) =>
        new(path, CanUse: true, NeedsConfirmation: false, IsExistingLibrary: false, 800L * Gb, 1000L * Gb,
            "Fixed", IsSystemDrive: false, SuggestedPath: null, []);

    public static FolderCheckResponse WithIssue(FolderCheckResponse report, string code, string severity, string message) =>
        report with
        {
            CanUse = report.CanUse && severity != "Error",
            NeedsConfirmation = report.NeedsConfirmation || severity == "Warning",
            Issues = [.. report.Issues, new FolderIssueResponse(code, severity, message)],
        };

    /// <summary>An HttpClient that talks to this server (as the app's own HttpClient does).</summary>
    public HttpClient CreateClient(HttpMessageHandler? handlerInFront = null) =>
        new(handlerInFront ?? this, disposeHandler: false) { BaseAddress = new Uri("http://server/") };

    /// <summary>The server forgets all refresh tokens, as after "log out all devices".</summary>
    public void RevokeRefreshToken() => _validRefreshToken = null;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("The fake server is down.");
        }

        if (UnreachableHosts.Contains(request.RequestUri!.Authority))
        {
            throw new HttpRequestException("Nobody answers at " + request.RequestUri.Authority);
        }

        if (request.RequestUri.Scheme == Uri.UriSchemeHttps
            && EncryptedAt.ContainsKey(request.RequestUri.Authority)
            && PhotoLibrary.UI.Connect.ServerKeyRouter.PinOf(request) is null)
        {
            // The system's own check: nobody signed this certificate.
            throw new HttpRequestException(
                "The SSL connection could not be established.", new System.Security.Authentication.AuthenticationException("The remote certificate is invalid."));
        }

        Uris.Add(request.RequestUri);
        if (request.Headers.Authorization is not null)
        {
            RequestsWithToken++;
        }

        Log.Add($"{request.Method} {request.RequestUri!.AbsolutePath}" + (request.Headers.Authorization is null ? "" : " +token"));

        if (Computers.TryGetValue(request.RequestUri.Authority, out var computer))
        {
            return await computer.SendAsync(request, cancellationToken);
        }

        // The trash routes need the HTTP method too (DELETE assets/{id}, POST assets/{id}/restore, trash...), so they are
        // handled before the switch below, which looks at the path only.
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/api/v1/assets/", StringComparison.Ordinal) || path.StartsWith("/api/v1/trash", StringComparison.Ordinal))
        {
            return IsAuthorized(request) ? await Timeline.TrashRequestAsync(request, cancellationToken) : Problem("Not logged in.");
        }

        if (path.StartsWith("/api/v1/files/", StringComparison.Ordinal) && FileAnswer is not null)
        {
            return FileAnswer();
        }

        switch (path)
        {
            case "/api/v1/server/info":
                if (_restarting && (NeverComesBack || _restartFailuresLeft-- > 0))
                {
                    throw new HttpRequestException("The fake server is restarting.");
                }

                FinishRestart();
                if (InfoAnswer is not null)
                {
                    return await InfoAnswer(cancellationToken);
                }

                return Json(new ServerInfoResponse(
                    "PhotoLibrary", "1.0.0", SetupDone, StorageReady: StorageFolder is not null, ServerName,
                    ServerId: StorageFolder is null
                        ? null // like the real server: no id in setup mode
                        : ServerIdByHost.TryGetValue(request.RequestUri.Authority, out var hostId) ? hostId : ServerId,
                    HttpsPort: HttpsPort, HttpsOnly: HttpsOnly));

            case "/api/v1/devices/pair":
                var pair = await request.Content!.ReadFromJsonAsync<PairRequest>(cancellationToken);
                if (TooManyPairTries)
                {
                    var tooMany = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent(
                            """{"title":"Too many tries. Wait a minute and try again.","status":429}""",
                            new MediaTypeHeaderValue("application/problem+json")),
                    };
                    tooMany.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
                    return tooMany;
                }

                if (UsedPairingCodes.Contains(pair!.Code))
                {
                    return Problem("This code was already used.");
                }

                if (ExpiredPairingCodes.Contains(pair.Code))
                {
                    return Problem("This code has expired.");
                }

                if (pair.Code != ValidPairingCode)
                {
                    return Problem("This code is not valid.");
                }

                UsedPairingCodes.Add(pair.Code);
                PairedDeviceNames.Add(pair.DeviceName);
                var paired = Json(new PairResponse(NewTokenPair(), UserName));
                paired.Headers.Date = ServerNow;
                return paired;

            case "/api/v1/invites/peek":
            case "/api/v1/invites/accept":
                return await InviteAsync(request, path.EndsWith("accept", StringComparison.Ordinal), cancellationToken);

            case "/api/v1/auth/password":
                if (!IsAuthorized(request))
                {
                    return Problem("Not logged in.");
                }

                var change = await request.Content!.ReadFromJsonAsync<ChangePasswordRequest>(cancellationToken);
                if (change!.CurrentPassword != CurrentPassword)
                {
                    return ValidationProblem(new() { ["currentPassword"] = ["The current password is not right."] });
                }

                if (change.NewPassword.Length < MinPasswordLength)
                {
                    return ValidationProblem(new() { ["newPassword"] = [$"The password must be at least {MinPasswordLength} characters."] });
                }

                CurrentPassword = change.NewPassword;
                PasswordChanges++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            case "/api/v1/server/key" when PublicKey is not null:
                return IsAuthorized(request) ? Json(new ServerKeyResponse(PublicKey)) : Problem("Not logged in.");

            case "/api/v1/server/status":
                return IsAuthorized(request) ? Json(Status) : Problem("Not logged in.");

            case "/api/v1/setup/state":
                return SetupDone ? Conflict("Setup is already done.") : Json(new SetupStateResponse(
                    StorageFolder,
                    StorageFolder is null ? null : CheckFolderAnswer(StorageFolder),
                    FixedMaxStorageGb,
                    MinPasswordLength: 8,
                    SuggestedServerName: "MY-PC"));

            case "/api/v1/setup/drives":
                return Json(new DrivesResponse(Drives));

            case "/api/v1/setup/check-folder":
                var checkRequest = await request.Content!.ReadFromJsonAsync<FolderCheckRequest>(cancellationToken);
                return Json(CheckFolderAnswer(checkRequest!.Path));

            case "/api/v1/setup/storage":
                var choose = await request.Content!.ReadFromJsonAsync<ChooseStorageRequest>(cancellationToken);
                if (RefuseStorageWith is not null)
                {
                    return ValidationProblem(new() { ["path"] = [RefuseStorageWith] });
                }

                ChosenFolders.Add((choose!.Path, choose.ConfirmWarnings));
                _chosenFolder = choose.Path;
                _restarting = true;
                _restartFailuresLeft = RestartInfoFailures;
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = JsonContent.Create(CheckFolderAnswer(choose.Path)) };

            case "/api/v1/setup":
                var setup = await request.Content!.ReadFromJsonAsync<SetupRequest>(cancellationToken);
                SetupRequests.Add(setup!);
                if (SetupAlreadyDoneByOther)
                {
                    return Conflict("Setup is already done.");
                }

                if (SetupErrors is not null)
                {
                    return ValidationProblem(SetupErrors);
                }

                SetupDone = true;
                ServerName = setup!.ServerName;
                return new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(new SetupResponse(FirstRecoveryCode)) };

            case "/api/v1/admin/phone-addresses":
                return IsAuthorized(request)
                    ? Json(new PhoneAddressesResponse(PhoneAddresses, ListenOnNetwork: true, Port: 5080))
                    : Problem("Not logged in.");

            case "/api/v1/auth/login":
                var login = await request.Content!.ReadFromJsonAsync<LoginRequest>(cancellationToken);
                if (TooManyLoginTries)
                {
                    var slowDown = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent(
                            """{"title":"SERVER WORDS: slow down","status":429}""",
                            new MediaTypeHeaderValue("application/problem+json")),
                    };
                    slowDown.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
                    return slowDown;
                }

                return LoginAnswer(login!);

            case "/api/v1/auth/refresh":
                RefreshCalls++;
                if (RefreshGate is not null)
                {
                    await RefreshGate.Task;
                }

                var refresh = await request.Content!.ReadFromJsonAsync<RefreshRequest>(cancellationToken);
                if (RefreshRefusalReason is { } reason)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent($$"""{"title":"This account is turned off.","status":401,"reason":"{{reason}}"}""", new MediaTypeHeaderValue("application/problem+json")),
                    };
                }

                return refresh!.RefreshToken == _validRefreshToken ? IssueTokens() : Problem("The refresh token is not valid. Please log in again.");

            case "/api/v1/auth/logout":
                LogoutCalls++;
                if (!IsAuthorized(request))
                {
                    return Problem("Not logged in.");
                }

                // Like the real server: only the device of THIS access token is logged out (a newer login of another device lives on).
                var bearer = request.Headers.Authorization!.Parameter!;
                LoggedOutAccessTokens.Add(bearer);
                if (_refreshOfAccess.TryGetValue(bearer, out var refreshOfThatDevice) && refreshOfThatDevice == _validRefreshToken)
                {
                    _validRefreshToken = null;
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);

            case "/api/v1/auth/me":
                return IsAuthorized(request)
                    ? Json(new CurrentUserResponse(Guid.NewGuid(), UserName, Roles.Admin, Guid.NewGuid()))
                    : Problem("Not logged in.");

            case "/api/v1/timeline/buckets":
                return IsAuthorized(request) ? Timeline.Buckets() : Problem("Not logged in.");

            case "/api/v1/assets":
                return IsAuthorized(request) ? await Timeline.PageAsync(request, cancellationToken) : Problem("Not logged in.");

            case "/api/v1/test":
                TestCalls++;
                if (!IsAuthorized(request) || RejectNextTestRequests-- > 0)
                {
                    return Problem("Not logged in.");
                }

                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"ok:{body}") };

            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    // The restart is over: the chosen folder is now the storage folder (and holds accounts, if it held a library).
    private void FinishRestart()
    {
        if (!_restarting)
        {
            return;
        }

        _restarting = false;
        StorageFolder = _chosenFolder;
        SetupDone = ChosenFolderHasLibrary;
    }

    // The login rules of the real server that the phone must show in words (task 4.6g): a wrong password stays the plain 401; the right
    // password of the admin on the phone is 403 AdminNotOnPhone; the right password of an account that is off is 403 AccountDisabled.
    private HttpResponseMessage LoginAnswer(LoginRequest login)
    {
        LoginClients.Add(login.Client);
        if (login.Password != CurrentPassword)
        {
            return Problem(WrongPasswordMessage);
        }

        if (LoginUserIsAdmin && login.Client == Contracts.Auth.LoginClients.Phone)
        {
            return Forbidden("This account is for the server only.", AuthReasons.AdminNotOnPhone);
        }

        return AccountIsOff ? Forbidden("This account is turned off.", AuthReasons.AccountDisabled) : IssueTokens();
    }

    // POST invites/peek (changes nothing) and POST invites/accept (one winner, like the real server).
    private async Task<HttpResponseMessage> InviteAsync(HttpRequestMessage request, bool accept, CancellationToken cancellationToken)
    {
        string code;
        InviteAcceptRequest? body = null;
        if (accept)
        {
            body = await request.Content!.ReadFromJsonAsync<InviteAcceptRequest>(cancellationToken);
            code = body!.Code;
        }
        else
        {
            code = (await request.Content!.ReadFromJsonAsync<InvitePeekRequest>(cancellationToken))!.Code;
        }

        if (TooManyInviteTries)
        {
            var tooMany = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"title":"SERVER WORDS: slow down","status":429}""", new MediaTypeHeaderValue("application/problem+json")),
            };
            tooMany.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return tooMany;
        }

        if (UsedInviteCodes.Contains(code))
        {
            return Problem("This invite was already used.");
        }

        if (ExpiredInviteCodes.Contains(code))
        {
            return Problem("This invite has expired.");
        }

        if (CancelledInviteCodes.Contains(code))
        {
            return Problem("This invite was cancelled.");
        }

        if (code != ValidInviteCode)
        {
            return Problem("This invite is not valid.");
        }

        if (!accept)
        {
            return Json(new InvitePeekResponse(ServerName ?? "Home PC", ServerNow.AddMinutes(30), MinPasswordLength));
        }

        if (TakenNames.Contains(body!.UserName.Trim()))
        {
            return ValidationProblem(new() { ["userName"] = ["This name is already used."] });
        }

        if (body.Password.Length < MinPasswordLength)
        {
            return ValidationProblem(new() { ["password"] = [$"The password must be at least {MinPasswordLength} characters."] });
        }

        UsedInviteCodes.Add(code);
        AcceptedAccounts.Add((body.UserName.Trim(), body.Password, body.DeviceName));
        var made = Json(new PairResponse(NewTokenPair(), body.UserName.Trim()));
        made.Headers.Date = ServerNow;
        return made;
    }

    private static HttpResponseMessage Forbidden(string title, string reason) =>
        new(HttpStatusCode.Forbidden)
        {
            Content = new StringContent($$"""{"title":"{{title}}","status":403,"reason":"{{reason}}"}""", new MediaTypeHeaderValue("application/problem+json")),
        };

    // A made-up JWT (not signed): header.payload.signature, so the app can read the role from the payload like it would from a real token.
    private static string AdminJwt(int number)
    {
        static string Part(string json) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Part("""{"alg":"none"}""")}.{Part($$"""{"sub":"{{Guid.NewGuid()}}","role":"Admin","n":{{number}}}""")}.sig";
    }

    private static HttpResponseMessage Conflict(string title) =>
        new(HttpStatusCode.Conflict)
        {
            Content = new StringContent($$"""{"title":"{{title}}","status":409}""", new MediaTypeHeaderValue("application/problem+json")),
        };

    private static HttpResponseMessage ValidationProblem(Dictionary<string, string[]> errors) =>
        new(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    title = "One or more validation errors occurred.",
                    status = 400,
                    errors,
                }),
                new MediaTypeHeaderValue("application/problem+json")),
        };

    private bool IsAuthorized(HttpRequestMessage request) =>
        request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } token }
        && _accessTokens.TryGetValue(token, out var expires)
        && ServerNow < expires;

    private HttpResponseMessage IssueTokens()
    {
        var response = Json(NewTokenPair());
        response.Headers.Date = ServerNow;
        return response;
    }

    private TokenResponse NewTokenPair()
    {
        _issued++;
        var access = IssueAdminJwt ? AdminJwt(_issued) : $"access-{_issued}";
        _validRefreshToken = $"refresh-{_issued}";
        _accessTokens[access] = ServerNow + AccessTokenLifetime;
        _refreshOfAccess[access] = _validRefreshToken;

        return new TokenResponse(access, ServerNow + AccessTokenLifetime, _validRefreshToken, ServerNow.AddDays(90));
    }

    private static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static HttpResponseMessage Problem(string title) =>
        new(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent($$"""{"title":"{{title}}","status":401}""", new MediaTypeHeaderValue("application/problem+json")),
        };
}
