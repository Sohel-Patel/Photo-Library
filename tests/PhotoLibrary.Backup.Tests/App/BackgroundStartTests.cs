using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Tests.Engine;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Mobile.PhoneBackup;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

using Setup = PhotoLibrary.Backup.Tests.App.BackupControllerTests.Setup;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 5.3c: what Android's job does when no screen is open. The engine, the list and the server behind it are real.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class BackgroundStartTests
{
    private static readonly Guid Home = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly SavedServer Encrypted = new(new Uri("https://192.168.1.20:5443/"), Home, "Home PC", PublicKey: "a2V5", Encrypted: true);

    [Fact]
    public async Task JobWithoutAScreen_LoadsTheSavedServer_AndBacksUp()
    {
        await using var job = await Job.ReadyAsync();
        var photo = job.S.H.AddPhoto("new.jpg", seed: 5);
        Assert.Null(job.Connection.Current); // nothing was read yet

        var outcome = await job.RunAsync();

        Assert.Equal(Home, job.Connection.Current?.ServerId);
        Assert.Null(outcome.Block);
        Assert.Equal(BackupRunKind.Complete, outcome.Result?.Kind);
        Assert.Equal(1, outcome.Work?.Count);
        Assert.True(await job.S.H.ServerHasAsync(job.S.H.BytesOf(photo)));
    }

    [Fact]
    public async Task JobWithoutASavedServer_EndsQuietly()
    {
        await using var job = await Job.ReadyAsync(server: null);
        job.S.H.AddPhoto("new.jpg", seed: 5);
        job.S.Account.Current = null;

        Assert.Equal(AutoBackupBlock.NotLoggedIn, (await job.RunAsync()).Block);
        Assert.Empty(job.Asked);
    }

    [Fact]
    public async Task NothingNew_AsksTheServerNothing()
    {
        await using var job = await Job.ReadyAsync();

        Assert.Equal(AutoBackupBlock.NothingWaiting, (await job.RunAsync()).Block);
        Assert.Empty(job.Asked);
    }

    [Fact]
    public async Task ServerOff_IsOneQuestion_AndNoRun()
    {
        await using var job = await Job.ReadyAsync();
        job.S.H.AddPhoto("new.jpg", seed: 5);
        job.IsOff = true;

        Assert.Equal(AutoBackupBlock.ServerOff, (await job.RunAsync()).Block);
        Assert.Single(job.Asked);
        Assert.Equal(1, job.S.Locks.Acquires); // only the backup by hand of the setup
    }

    [Fact]
    public async Task StrangerAtTheAddress_GetsNoLogin()
    {
        await using var job = await Job.ReadyAsync();
        job.S.H.AddPhoto("new.jpg", seed: 5);
        job.Answers = Guid.NewGuid();
        var uploads = job.S.H.UploadStarts;

        Assert.Equal(AutoBackupBlock.ServerNotProven, (await job.RunAsync()).Block);

        Assert.Equal(["/api/v1/server/info"], job.Asked); // no login, no refresh
        Assert.Equal(uploads, job.S.H.UploadStarts);
    }

    [Theory]
    [InlineData(false, false)] // still plain HTTP
    [InlineData(true, true)]   // the key changed
    public async Task WithoutAProvenEncryptedConnection_NothingIsAsked(bool encrypted, bool keyChanged)
    {
        var server = Encrypted with { Encrypted = encrypted, KeyChanged = keyChanged };
        await using var job = await Job.ReadyAsync(encrypted ? server : server with { Address = new Uri("http://192.168.1.20:5080/") });
        job.S.H.AddPhoto("new.jpg", seed: 5);

        Assert.Equal(AutoBackupBlock.ServerNotProven, (await job.RunAsync()).Block);
        Assert.Empty(job.Asked);
    }

    [Fact]
    public async Task SwitchedOff_OrBeforeTheFirstBackupByHand_NothingIsRead()
    {
        await using var job = await Job.ReadyAsync(firstBackup: false);
        job.S.H.AddPhoto("new.jpg", seed: 5);
        Assert.Equal(AutoBackupBlock.NoFirstBackup, (await job.RunAsync()).Block);

        job.S.Settings.AutoBackup = false;
        Assert.Equal(AutoBackupBlock.SwitchedOff, (await job.RunAsync()).Block);
        Assert.Empty(job.Asked);
    }

    [Fact]
    public async Task ServerOffForFiveDays_TellsThePersonOnce_AndASuccessEndsIt()
    {
        await using var job = await Job.ReadyAsync();
        job.S.H.AddPhoto("new.jpg", seed: 5);
        job.IsOff = true;
        await job.RunAsync();
        Assert.Empty(job.Told); // it waits since today

        job.S.H.Kit.Time.Advance(TimeSpan.FromDays(5));
        await job.RunAsync();
        await job.RunAsync();
        Assert.Equal(["Your photos were not backed up for 5 days"], job.Told);

        job.IsOff = false;
        Assert.Equal(BackupRunKind.Complete, (await job.RunAsync()).Result?.Kind);
        Assert.Empty(job.Told);
    }

    [Fact]
    public async Task TwoJobsAtOnce_AreOneRun()
    {
        await using var job = await Job.ReadyAsync();
        job.S.H.AddPhoto("new.jpg", seed: 5);
        var starts = job.S.H.UploadStarts;

        var both = await Task.WhenAll(job.RunAsync(), job.RunAsync());

        Assert.Single(both, o => o.Result?.Kind == BackupRunKind.Complete);
        Assert.Single(both, o => o.Block == AutoBackupBlock.AlreadyRunning);
        Assert.Equal(starts + 1, job.S.H.UploadStarts);
    }

    [Fact]
    public async Task JobEndedByAndroid_StopsTheRun_AndTheNextJobGoesOn()
    {
        await using var job = await Job.ReadyAsync();
        var video = job.S.H.AddPhoto("big.jpg", seed: 5, size: 200_000);
        var starts = job.S.H.UploadStarts;
        using var android = new CancellationTokenSource();
        var pieces = 0;
        job.S.H.Faults.OnRequest = (method, _) =>
        {
            if (method == "PATCH" && ++pieces == 3)
            {
                android.Cancel();
            }
        };

        Assert.Equal(BackupRunKind.TimeIsUp, (await job.RunAsync(android.Token)).Result?.Kind);
        Assert.Equal(BackupRunKind.Complete, (await job.RunAsync()).Result?.Kind);

        Assert.Equal(starts + 1, job.S.H.UploadStarts); // the same upload went on
        Assert.True(await job.S.H.ServerHasAsync(job.S.H.BytesOf(video)));
    }

    [Fact]
    public async Task StoppedJob_WaitsForTheTokenRefresh()
    {
        await using var job = await Job.ReadyAsync();
        job.S.H.AddPhoto("new.jpg", seed: 5);
        await job.Session.LoginAsync("anna", "a password", "Phone", CancellationToken.None);
        using var android = new CancellationTokenSource();
        job.RefreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string?>? refresh = null;
        job.OnInfo = () =>
        {
            refresh = job.Session.RefreshAsync("access-1", android.Token);
            android.Cancel(); // while the new login is on its way
        };

        var running = job.RunAsync(android.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await EngineHarnessWait(() => refresh, running));
        Assert.False(running.IsCompleted);
        job.RefreshGate.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("refresh-2", job.Tokens.Saved?.RefreshToken); // saved, so the login is not lost
    }

    private static async Task EngineHarnessWait(Func<Task<string?>?> refresh, Task running)
    {
        while (refresh() is null && !running.IsCompleted)
        {
            await Task.Delay(10);
        }

        await refresh()!;
    }

    [Fact]
    public void TheSwitch_PlansAndRemovesTheJobs()
    {
        var settings = new FakeSettings { AutoBackup = true };
        var plan = new Plan();
        var stopped = 0;
        var auto = new AutoBackupSwitch(settings, plan, () => stopped++);

        auto.Apply(); // an app start: nobody knows yet who is logged in
        Assert.Equal("wifi", plan.Now);
        settings.WifiOnly = false;
        auto.Apply();
        Assert.Equal("any", plan.Now);
        auto.LoginChanged(loggedIn: false);
        Assert.Null(plan.Now);
        auto.LoginChanged(loggedIn: true);
        Assert.Equal("any", plan.Now);
        Assert.Equal(0, stopped);

        auto.Set(false);
        Assert.Null(plan.Now);
        Assert.Equal(1, stopped);
        Assert.False(settings.AutoBackup);
        auto.LoginChanged(loggedIn: true);
        Assert.Null(plan.Now); // a login never switches it on
    }

    private sealed class Plan : IAutoBackupPlan
    {
        public string? Now { get; private set; }

        void IAutoBackupPlan.Plan(bool wifiOnly) => Now = wifiOnly ? "wifi" : "any";

        public void Remove() => Now = null;
    }

    /// <summary>A phone whose app was started only for the job. "Asked" is every request that the app's own login and trust parts made.</summary>
    private sealed class Job : HttpMessageHandler, IReminderNotifier, IAsyncDisposable
    {
        private readonly BackgroundStart _start;
        private int _logins;

        private Job(Setup setup, SavedServer? server)
        {
            S = setup;
            Connection = new ServerConnection(new ServerStore(server));
            var trust = new ServerTrust(Connection, new ServerConnector(this, new HomeNetwork(new NoNames()), TimeProvider.System, mayStayPlain: _ => true));
            Session = new AuthSession(new HttpClient(this) { BaseAddress = new Uri("https://192.168.1.20:5443/") }, Tokens, new NoCrossTabLock(), TimeProvider.System);
            _start = new BackgroundStart(
                Connection, trust, Session, S.Account, S.Controller, S.Permissions, S.Device, S.Settings,
                new BackupReminder(S.Settings, this, S.H.Kit.Time), isOnTheScreen: () => false);
        }

        public List<string> Told { get; } = [];

        void IReminderNotifier.Show(BackupNotice notice) => Told.Add(notice.Title);

        void IReminderNotifier.Remove() => Told.Clear();

        public Setup S { get; }

        public ServerConnection Connection { get; }

        public AuthSession Session { get; }

        public TokenStore Tokens { get; } = new();

        public List<string> Asked { get; } = [];

        public bool IsOff { get; set; }

        public Guid Answers { get; set; } = Home;

        public Action? OnInfo { get; set; }

        public TaskCompletionSource? RefreshGate { get; set; }

        public static Task<Job> ReadyAsync(bool firstBackup = true) => ReadyAsync(Encrypted, firstBackup);

        public static async Task<Job> ReadyAsync(SavedServer? server, bool firstBackup = true)
        {
            var job = new Job(await Setup.StartAsync(), server);
            job.S.Settings.AutoBackup = true;
            if (firstBackup)
            {
                job.S.H.AddPhoto("first.jpg", seed: 1);
                Assert.Equal(BackupRunKind.Complete, (await job.S.StartAndWaitAsync()).Kind);
            }

            return job;
        }

        public Task<BackgroundOutcome> RunAsync(CancellationToken android = default) => _start.RunAsync(android);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Asked.Add(path);
            if (IsOff)
            {
                throw new HttpRequestException("The server is off.");
            }

            switch (path)
            {
                case "/api/v1/auth/login":
                    return NewLogin();
                case "/api/v1/auth/refresh":
                    await RefreshGate!.Task.WaitAsync(cancellationToken);
                    return NewLogin();
                default:
                    OnInfo?.Invoke();
                    return Json(new ServerInfoResponse("PhotoLibrary", "0.6.0", SetupDone: true, ServerName: "Home PC", ServerId: Answers));
            }
        }

        private HttpResponseMessage NewLogin()
        {
            var n = ++_logins;
            return Json(new TokenResponse($"access-{n}", DateTimeOffset.UtcNow.AddMinutes(15), $"refresh-{n}", DateTimeOffset.UtcNow.AddDays(30)));
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        public async ValueTask DisposeAsync()
        {
            Session.Dispose();
            await S.DisposeAsync();
            Dispose();
        }
    }

    private sealed class TokenStore : ITokenStore
    {
        public StoredTokens? Saved { get; private set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);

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
        public Task<string?> ReadMarkAsync(Guid serverId, CancellationToken cancellationToken) => Task.FromResult(saved?.Pin);

        public Task<SavedServer?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(saved);

        public Task SaveAsync(SavedServer server, CancellationToken cancellationToken) => throw new NotSupportedException("A job never saves a server.");

        public Task DeleteAsync(CancellationToken cancellationToken) => throw new NotSupportedException("A job never forgets a server.");
    }

    private sealed class NoNames : IHostResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<IPAddress>>([]);
    }
}
