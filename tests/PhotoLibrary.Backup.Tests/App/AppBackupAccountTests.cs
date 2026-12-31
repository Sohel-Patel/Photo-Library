using System.Net.Http.Json;
using System.Text;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Mobile.PhoneBackup;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>
/// "Who backs up to which server?" (the bug found in the gate of 4.9g): the app had to ask the server for the user name, so "Backup now" was
/// refused with "Checking…" just after the server was found at its new address. The name is in the saved login, so no answer is needed.
/// </summary>
public sealed class AppBackupAccountTests
{
    private static readonly Guid Home = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Uri OldAddress = new("http://192.168.1.20:5080/");
    private static readonly Uri NewAddress = new("http://192.168.1.33:5080/");
    private static readonly PermissionSnapshot AllAllowed = new(PhotoAccess.All, PhotoLocation: true, Notifications: true);

    [Fact]
    public async Task BackupNow_WorksRightAfterTheNewAddress_WhileTheServerHasNotAnsweredYet()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        await phone.Connection.MoveAsync(phone.Connection.Current!, NewAddress, CancellationToken.None);

        using var account = phone.OpenTheBackupTab(); // the server's answers are still on their way
        await phone.SettleAsync();

        Assert.Equal(new BackupTarget(Home.ToString("N"), "anna"), account.Current);
        Assert.Null(StartRules.Check(running: false, account.Current is not null, AllAllowed, serverOn: true, account.IsChecking));
        Assert.Equal(0, phone.QuestionsToTheServer);
    }

    [Fact]
    public async Task NewAddressOfTheSameServer_DoesNotMakeTheBackupForgetWhoIsLoggedIn()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();
        var before = account.Current;

        await phone.Connection.MoveAsync(phone.Connection.Current!, NewAddress, CancellationToken.None);

        Assert.NotNull(before);
        Assert.Equal(before, account.Current); // at once, without a moment of "Checking…"
        Assert.False(account.IsChecking);
    }

    [Fact]
    public async Task TheServerComesBack_AndTheKnownPersonIsNotForgotten()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();
        var before = account.Current;
        var states = new List<BackupTarget?>();
        account.Changed += () => states.Add(account.Current);

        await phone.ServerGoesOffAndComesBackAsync();
        await phone.SettleAsync();

        Assert.NotNull(before);
        Assert.Equal(before, account.Current);
        Assert.DoesNotContain(null, states);
    }

    [Fact]
    public async Task AfterPairingAgain_TheBackupListIsKept()
    {
        // The server lost its key file; the person scans a QR code with the new key and logs in again (task 5.4e). The backup list belongs to the
        // server id and the user name, so both must be the same as before (see BackupListTargetTests for the list itself).
        using var phone = await Phone.LoggedInAsync("anna");
        var https = new Uri("https://192.168.1.20:5443/");
        await phone.Connection.SaveAsync(new SavedServer(https, Home, "Home PC", Convert.ToBase64String([1, 2, 3]), Encrypted: true), CancellationToken.None);
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();
        var before = account.Current;

        await phone.Session.ForgetLocallyAsync(CancellationToken.None);
        await phone.Connection.SaveAsync(
            new SavedServer(https, Home, "Home PC", Convert.ToBase64String([4, 5, 6]), Encrypted: true), CancellationToken.None, keyWasChecked: true);
        await phone.LogInAsync("anna");
        await phone.SettleAsync();

        Assert.NotNull(before);
        Assert.Equal(before, account.Current);
    }

    [Fact]
    public async Task AnotherPersonLogsIn_AndTheOldNameIsGoneAtOnce()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();

        await phone.LogInAsync("ben");
        await phone.SettleAsync();

        Assert.Equal("ben", account.Current?.UserName);
    }

    [Fact]
    public async Task ALoginDuringASlowLookup_IsNotLost()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        phone.Tokens.HoldNextRead(); // the first lookup hangs while it reads anna's login
        using var account = phone.OpenTheBackupTab();

        await phone.LogInAsync("ben");
        phone.Tokens.LetGo(); // the old lookup ends last, with the old name
        await phone.SettleAsync();

        Assert.Equal("ben", account.Current?.UserName);
    }

    [Fact]
    public async Task AfterLogout_NobodyIsLoggedIn_AndItDoesNotSayChecking()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();

        await phone.Session.ForgetLocallyAsync(CancellationToken.None);
        await phone.SettleAsync();

        Assert.Null(account.Current);
        Assert.False(account.IsChecking);
    }

    [Fact]
    public async Task AnotherServer_NeverKeepsTheOldTarget()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();

        await phone.Session.ForgetLocallyAsync(CancellationToken.None);
        await phone.Connection.SaveAsync(new SavedServer(NewAddress, Other, "Other PC"), CancellationToken.None);
        await phone.SettleAsync();
        Assert.Null(account.Current);

        await phone.LogInAsync("anna");
        await phone.SettleAsync();
        Assert.Equal(new BackupTarget(Other.ToString("N"), "anna"), account.Current);
    }

    [Fact]
    public async Task TheSavedServerIsReadLate_AndThePersonIsFoundAtOnce()
    {
        using var phone = await Phone.LoggedInAsync("anna", loadServer: false);
        using var account = phone.OpenTheBackupTab(); // made before the app has read the saved server
        await phone.SettleAsync();
        Assert.Null(account.Current);

        await phone.Connection.LoadAsync(CancellationToken.None);
        _ = account.Current; // the first look after it starts the lookup, without a wait of 5 seconds
        await phone.SettleAsync();

        Assert.Equal("anna", account.Current?.UserName);
    }

    [Fact]
    public async Task ALoginWithoutAReadableName_IsAskedFromTheServer()
    {
        using var phone = await Phone.LoggedInAsync("anna");
        phone.Tokens.Saved = phone.Tokens.Saved! with { AccessToken = "not-a-readable-token" };
        phone.AnswerQuestions = true;
        using var account = phone.OpenTheBackupTab();
        await phone.SettleAsync();

        Assert.Equal("anna", account.Current?.UserName);
        Assert.Equal(1, phone.QuestionsToTheServer);
    }

    [Fact]
    public async Task TheNameInTheLogin_IsExactlyTheNameTheServerGives()
    {
        // The phone's list belongs to server + name. Another spelling would make the app forget what is backed up.
        await using var server = new ApiTestServer();
        await server.SetupAndLoginAsync();
        var store = new TokenStore();
        using var session = new AuthSession(server.Client, store, new NoCrossTabLock(), TimeProvider.System);
        Assert.True((await session.LoginAsync(ApiTestServer.MemberName.ToUpperInvariant(), ApiTestServer.MemberPassword, "Phone", CancellationToken.None)).Succeeded);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Authorization = new("Bearer", store.Saved!.AccessToken);
        using var answer = await server.Client.SendAsync(request);
        var me = await answer.Content.ReadFromJsonAsync<CurrentUserResponse>();

        Assert.NotNull(me);
        Assert.Equal(me.UserName, await session.GetUserNameAsync(CancellationToken.None));
    }

    /// <summary>The app's login and connection. The server never answers "who am I?" unless <see cref="AnswerQuestions"/> is set.</summary>
    private sealed class Phone : HttpMessageHandler
    {
        private readonly HttpClient _http;
        private readonly ServerTrust _trust;
        private readonly ServerStatusWatch _watch;
        private string _userName = "";
        private bool _serverIsOff;

        private Phone()
        {
            _http = new HttpClient(this) { BaseAddress = ServerAddressHandler.PlaceholderBase };
            Session = new AuthSession(_http, Tokens, new NoCrossTabLock(), TimeProvider.System, client: LoginClients.Phone);
            _trust = new ServerTrust(Connection, new ServerConnector(this, new HomeNetwork(new NoNames()), TimeProvider.System, mayStayPlain: _ => true));
            _watch = new ServerStatusWatch(Connection, _trust, Session, new NoLastSeen(), TimeProvider.System);
        }

        public ServerConnection Connection { get; } = new(new ServerStore(new SavedServer(OldAddress, Home, "Home PC")));

        public TokenStore Tokens { get; } = new();

        public AuthSession Session { get; }

        public bool AnswerQuestions { get; set; }

        public int QuestionsToTheServer { get; private set; }

        public static async Task<Phone> LoggedInAsync(string userName, bool loadServer = true)
        {
            var phone = new Phone();
            if (loadServer)
            {
                await phone.Connection.LoadAsync(CancellationToken.None);
            }

            await phone.LogInAsync(userName);
            return phone;
        }

        public async Task LogInAsync(string userName)
        {
            _userName = userName;
            Assert.True((await Session.LoginAsync(userName, "a password", "Phone", CancellationToken.None)).Succeeded);
        }

        public AppBackupAccount OpenTheBackupTab() => new(Connection, Session, new ApiClient(_http), _watch);

        public async Task ServerGoesOffAndComesBackAsync()
        {
            await _watch.CheckNowAsync(CancellationToken.None);
            Assert.True(_watch.IsOnline);
            _serverIsOff = true;
            _trust.Reset();
            await _watch.CheckNowAsync(CancellationToken.None);
            Assert.False(_watch.IsOnline);
            _serverIsOff = false;
            _trust.Reset();
            await _watch.CheckNowAsync(CancellationToken.None);
            Assert.True(_watch.IsOnline);
        }

        /// <summary>Lets work that needs no answer end.</summary>
        public Task SettleAsync() => Task.Delay(150);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_serverIsOff)
            {
                throw new HttpRequestException("The server is off.");
            }

            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/v1/auth/login":
                    return Json(new TokenResponse(TokenFor(_userName), DateTimeOffset.UtcNow.AddMinutes(15), "refresh-" + _userName, DateTimeOffset.UtcNow.AddDays(30)));
                case "/api/v1/auth/me":
                    QuestionsToTheServer++;
                    if (!AnswerQuestions)
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }

                    return Json(new CurrentUserResponse(Guid.NewGuid(), _userName, "User", Guid.NewGuid()));
                default:
                    return Json(new ServerInfoResponse("PhotoLibrary", "0.3.0", SetupDone: true, ServerName: "Home PC", ServerId: Home));
            }
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        // Like the server's token: three parts, the middle one holds the name.
        private static string TokenFor(string userName) =>
            $"head.{Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"name":"{{userName}}","role":"User"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.sign";

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _watch.Dispose();
                Session.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class TokenStore : ITokenStore
    {
        private TaskCompletionSource? _held;
        private bool _holdNext;

        public StoredTokens? Saved { get; set; }

        public void HoldNextRead()
        {
            _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _holdNext = true;
        }

        public void LetGo() => _held!.SetResult();

        public async Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken)
        {
            var saved = Saved;
            if (_holdNext)
            {
                _holdNext = false;
                await _held!.Task;
            }

            return saved;
        }

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken)
        {
            Saved = tokens;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken)
        {
            Saved = null;
            return Task.CompletedTask;
        }
    }

    private sealed class ServerStore(SavedServer? saved) : IServerStore
    {
        private SavedServer? _saved = saved;

        public Task<string?> ReadMarkAsync(Guid serverId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<SavedServer?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(_saved);

        public Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
        {
            _saved = server;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken cancellationToken)
        {
            _saved = null;
            return Task.CompletedTask;
        }
    }

    private sealed class NoLastSeen : ILastSeenStore
    {
        public DateTimeOffset? Read() => null;

        public void Save(DateTimeOffset lastSeen)
        {
        }

        public void Delete()
        {
        }
    }

    private sealed class NoNames : IHostResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<IPAddress>>([]);
    }
}
