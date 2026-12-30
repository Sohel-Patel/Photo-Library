using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Mobile.Connect;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>One request that reached a pretend computer: what was asked, what was in it, and whether a login was in it.</summary>
internal sealed record SeenRequest(string Line, string Headers, byte[] Body, bool HasLogin);

/// <summary>
/// A pretend computer on the home network, at ONE address. Without changes it is a real PhotoLibrary server: it proves its id with its key, its own
/// address and its start number. A test turns it into a fake by changing <see cref="Prove"/>. It writes down every request.
/// </summary>
internal sealed class PretendComputer(IPEndPoint endPoint, ECDsa key, Guid serverId) : HttpMessageHandler
{
    private readonly Guid _id = serverId;

    public List<SeenRequest> Seen { get; } = [];

    public byte[] StartNumber { get; init; } = RandomNumberGenerator.GetBytes(ServerProof.StartNumberBytes);

    public Guid InfoServerId { get; set; } = serverId;

    /// <summary>How this computer answers the proof question (it gets the phone's random number).</summary>
    public Func<byte[], CancellationToken, Task<HttpResponseMessage>>? Prove { get; set; }

    /// <summary>The random number of every proof question that came.</summary>
    public List<byte[]> Randoms { get; } = [];

    /// <summary>A signed answer. Without arguments: the honest one of this computer.</summary>
    public HttpResponseMessage Signed(byte[] random, IPAddress? address = null, int? port = null, ECDsa? with = null) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new ServerProofResponse(
                (with ?? key).SignData(
                    ServerProof.BuildMessage(random, _id, address ?? endPoint.Address, port ?? endPoint.Port, StartNumber), HashAlgorithmName.SHA256),
                StartNumber)),
        };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var path = request.RequestUri!.PathAndQuery;
        lock (Seen)
        {
            Seen.Add(new SeenRequest($"{request.Method} {path}", request.Headers.ToString(), body, request.Headers.Authorization is not null));
        }

        if (path == "/api/v1/server/prove")
        {
            var random = System.Text.Json.JsonSerializer.Deserialize<ServerProofRequest>(body, System.Text.Json.JsonSerializerOptions.Web)!.Random;
            Randoms.Add(random);
            return Prove is null ? Signed(random) : await Prove(random, cancellationToken);
        }

        return path == "/api/v1/server/info"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new ServerInfoResponse("PhotoLibrary", "1.0.0", true, true, "Found PC", InfoServerId)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

/// <summary>A made-up announcement. The default is a good one for the pretend server's id.</summary>
internal sealed class PretendAnnouncement : IFoundAnnouncement
{
    public static readonly string GoodId = FakeServer.DefaultServerId.ToString("N");

    public string? Name { get; init; } = "PhotoLibrary-11111111";

    public AnnouncementDetails? Details { get; init; }

    /// <summary>True: reading it never ends.</summary>
    public bool Hangs { get; init; }

    public static PretendAnnouncement At(string address, int port = 5080, string? id = null, string name = "PhotoLibrary-11111111") =>
        new() { Name = name, Details = new AnnouncementDetails([IPAddress.Parse(address)], port, [Text("id", id ?? GoodId)]) };

    public static KeyValuePair<string, byte[]?> Text(string key, string value) => new(key, Encoding.UTF8.GetBytes(value));

    public async Task<AnnouncementDetails?> ReadAsync(CancellationToken cancellationToken)
    {
        if (Hangs)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None); // does not even listen to "stop"
        }

        return Details;
    }
}

/// <summary>Gives the test's announcements at once, then listens until it is stopped, like the real one.</summary>
internal sealed class PretendDiscovery : IServerDiscovery
{
    public List<IFoundAnnouncement> Announcements { get; } = [];

    private volatile int _searches;
    private volatile bool _listening;

    // Read by the test thread while the search runs on another one (SettleAsync): volatile, so it always sees the newest value.
    public int Searches => _searches;

    public int Given { get; private set; }

    public bool IsListening => _listening;

    private volatile bool _parked;
    private CancellationToken _parkedToken;

    /// <summary>
    /// The search has taken every announcement and now waits for more, and its listening time is not over: nothing will happen until the fake clock
    /// moves. The token is read too: when the clock ends the listening, the token says so AT ONCE (on the thread that moved the clock), while the
    /// rest of the search ends a moment later on another thread.
    /// </summary>
    public bool IsWaitingForTheClock => _parked && !_parkedToken.IsCancellationRequested;

    /// <summary>Called when the listening starts (the test can change the world in the middle of a search).</summary>
    public Action? OnListen { get; set; }

    /// <summary>Real time before the listening starts: plays a busy phone, where the search's thread starts late.</summary>
    public TimeSpan SlowStart { get; set; }

    public async IAsyncEnumerable<IFoundAnnouncement> ListenAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (SlowStart > TimeSpan.Zero)
        {
            await Task.Delay(SlowStart, CancellationToken.None);
        }

        _searches++;
        _listening = true;
        OnListen?.Invoke();
        try
        {
            foreach (var announcement in Announcements)
            {
                Given++;
                yield return announcement;
            }

            _parkedToken = cancellationToken;
            _parked = true; // after the token: a reader that sees "parked" also sees its token
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        finally
        {
            _parked = false;
            _listening = false;
        }
    }
}

internal sealed class PretendWifi : ICurrentWifi
{
    public WifiNetwork? Now { get; set; } = new(IPAddress.Parse("192.168.1.50"), 24, 100);

    public WifiNetwork? Read() => Now;
}

internal sealed class PretendWaitingBackup : IWaitingBackup
{
    public bool IsWaitingForServer { get; set; }
}

/// <summary>
/// The phone app's parts of task 4.9d around the pretend network: a member who is logged in at <see cref="ConnectTestApp.HomeAddress"/>, the key keeper and
/// the finder with the REAL signature check. The clock is a fake one; <see cref="FinishSearchAsync"/> moves it until the search is over.
/// </summary>
internal sealed class FinderTestApp : IDisposable
{
    public const string HomeHost = "192.168.1.20:5080";
    public const string NewHost = "192.168.1.33:5080";

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    private FinderTestApp()
    {
        Server.PublicKey = ServerKey.ExportSubjectPublicKeyInfo();
        Watch = new ServerStatusWatch(App.Connection, App.Trust, App.Session, LastSeen, App.Clock, CultureInfo.InvariantCulture);
        var checker = new EcdsaProofChecker();
        Keeper = new ServerKeyKeeper(App.Connection, App.Trust, App.Session, Watch, App.NewPageClient(), checker);
        Finder = new ServerFinder(
            App.Connection, App.Trust, App.Connector, App.Session, Watch, Discovery, Wifi, Backup,
            new ServerProofQuestion(App.Network, checker, App.Clock), App.Clock, line => Log.Add(line)); // like the app: the handler that checks the key
        App.Trust.DifferentServerFound += DifferentServerMessages.Add;
    }

    public ConnectTestApp App { get; } = new();

    public FakeServer Server => App.Server;

    public ECDsa ServerKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public MemoryLastSeenStore LastSeen { get; } = new();

    public ServerStatusWatch Watch { get; }

    public ServerKeyKeeper Keeper { get; }

    public ServerFinder Finder { get; }

    public PretendDiscovery Discovery { get; } = new();

    public PretendWifi Wifi { get; } = new();

    public PretendWaitingBackup Backup { get; } = new();

    public List<string> Log { get; } = [];

    public List<string> DifferentServerMessages { get; } = [];

    public SavedServer Saved => App.ServerStore.Saved!;

    /// <summary>Logged in, the server is on, its key is saved, the app is on the screen.</summary>
    public static async Task<FinderTestApp> StartAsync(string address = ConnectTestApp.HomeAddress, bool withKey = true)
    {
        var app = new FinderTestApp();
        if (!withKey)
        {
            app.Server.PublicKey = null;
        }

        await app.App.SaveServerAsync(address);
        await app.App.LoginAsync();
        await app.Watch.Resume();
        await app.Keeper.LastQuestion;
        Assert.Equal(ServerStatus.On, app.Watch.Status);
        Assert.Equal(withKey, app.Saved.PublicKey is not null);
        return app;
    }

    /// <summary>A computer on the pretend network. Without another key and id it is the member's own server at a new address.</summary>
    public PretendComputer AddComputer(string host = NewHost, ECDsa? key = null, Guid? id = null)
    {
        var computer = new PretendComputer(IPEndPoint.Parse(host), key ?? ServerKey, id ?? FakeServer.DefaultServerId);
        Server.Computers[host] = new HttpMessageInvoker(computer);
        return computer;
    }

    public void HomeServerIsOff() => Server.UnreachableHosts.Add(HomeHost);

    /// <summary>The person taps "Check now"; then the clock runs until the search is over.</summary>
    public async Task SearchAsync()
    {
        await Watch.CheckNowAsync(CancellationToken.None);
        await FinishSearchAsync();
    }

    /// <summary>Moves the clock on, half a second at a time, until no search runs.</summary>
    public async Task<TimeSpan> FinishSearchAsync()
    {
        var started = App.Clock.GetUtcNow();
        for (var i = 0; i < 200; i++)
        {
            await Task.Delay(5); // lets everything that is on its way end before the clock moves
            if (Finder.LastSearch.IsCompleted)
            {
                return App.Clock.GetUtcNow() - started;
            }

            App.Clock.Advance(Step);
        }

        throw new TimeoutException("The search did not end.");
    }

    /// <summary>
    /// Moves the clock on, half a second at a time. After every step it waits until the app has finished what that step started (see
    /// <see cref="SettleAsync"/>), so the result never depends on how fast or busy the PC is. (Before 2026-12-29 it waited a fixed 2 ms of real time,
    /// and under load a search could start after the assert: <c>SearchesAtMostOncePerMinute</c> failed once in a full test run.)
    /// </summary>
    public async Task PassAsync(TimeSpan time)
    {
        for (var passed = TimeSpan.Zero; passed < time; passed += Step)
        {
            App.Clock.Advance(Step);
            await SettleAsync();
        }
    }

    /// <summary>
    /// Waits until nothing the fake clock started is still running on other threads: the status watch's question is answered (and with it the
    /// finder's decision to start a search, which happens while that answer is handled), and a search that started is either waiting for more
    /// announcements with listening time left (only the fake clock can move it on now) or over. It waits for these CONDITIONS, never for a fixed time;
    /// the limit only turns a mistake into a clear failure.
    /// </summary>
    public async Task SettleAsync()
    {
        await UntilAsync(() => !Watch.IsChecking, "the status watch's question is answered");
        await UntilAsync(() => Finder.LastSearch.IsCompleted || Discovery.IsWaitingForTheClock, "the search waits for the clock or is over");
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new TimeoutException($"Waited 60 s for: {what}.");
            }

            await Task.Yield();
            await Task.Delay(1);
        }
    }

    /// <summary>
    /// What every attack test asks: the saved server is exactly as before, the person is still logged in, and each fake got nothing except proof
    /// questions, with no login in them.
    /// </summary>
    public async Task AssertNothingChangedAsync(params PretendComputer[] fakes)
    {
        Assert.Equal(ConnectTestApp.HomeAddress, Saved.Address.AbsoluteUri);
        Assert.Equal(ConnectTestApp.HomeAddress, App.Connection.Address!.AbsoluteUri);
        Assert.Equal(FakeServer.DefaultServerId, Saved.ServerId);
        Assert.Equal(Convert.ToBase64String(ServerKey.ExportSubjectPublicKeyInfo()), Saved.PublicKey);
        Assert.True(await App.Session.IsLoggedInAsync(CancellationToken.None));
        foreach (var fake in fakes)
        {
            AssertOnlyProofQuestions(fake);
        }
    }

    public static void AssertOnlyProofQuestions(PretendComputer computer) =>
        Assert.All(computer.Seen, request =>
        {
            Assert.Equal("POST /api/v1/server/prove", request.Line);
            Assert.False(request.HasLogin);
            Assert.Equal("", request.Headers); // no header of ours at all: no login, no cookie, no name
            Assert.Matches("""^\{"random":"[A-Za-z0-9+/=\\u]{44,}"\}$""", Encoding.UTF8.GetString(request.Body));
        });

    public void Dispose()
    {
        Finder.Dispose();
        Keeper.Dispose();
        Watch.Dispose();
        App.Dispose();
        ServerKey.Dispose();
    }
}
