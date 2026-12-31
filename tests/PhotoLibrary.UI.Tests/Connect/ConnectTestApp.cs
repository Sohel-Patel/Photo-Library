using System.Net;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Keeps the chosen server in memory, like the phone's Preferences do.</summary>
internal sealed class MemoryServerStore : IServerStore
{
    public SavedServer? Saved { get; set; }

    public Dictionary<Guid, string> Marks { get; } = [];

    public Task<string?> ReadMarkAsync(Guid serverId, CancellationToken cancellationToken) => Task.FromResult(Marks.GetValueOrDefault(serverId));

    public Task<SavedServer?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);

    public Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
    {
        Saved = server;
        if (server.Pin is { } key)
        {
            Marks[server.ServerId] = key;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        Saved = null;
        return Task.CompletedTask;
    }
}

/// <summary>A made-up name lookup: the names a test teaches it, nothing else. Counts the questions.</summary>
internal sealed class FakeResolver : IHostResolver
{
    public Dictionary<string, IPAddress[]> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int Questions { get; private set; }

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        Questions++;
        return Task.FromResult<IReadOnlyList<IPAddress>>(Names.TryGetValue(host, out var found) ? found : []);
    }
}

/// <summary>Writes down the address of every request that gets through to the "network".</summary>
internal sealed class RecordingHandler : DelegatingHandler
{
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A "network" that answers with whatever the test says, and counts how often it was asked.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(answer(request));
    }
}

/// <summary>
/// The phone app's connect parts around the pretend server: the chosen server (in memory), the handlers that put its
/// address in front of requests, the login session, the connector, the switcher and the start decision.
/// </summary>
internal sealed class ConnectTestApp : IDisposable
{
    public const string HomeAddress = "http://192.168.1.20:5080/";

    public static readonly Guid OtherServerId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public ConnectTestApp()
    {
        Server = new FakeServer(Clock) { ServerName = "Home PC" };
        Network = new ServerKeyRouter(Server, isMyServer => new PretendTls(Server, isMyServer));
        Recorder = new RecordingHandler { InnerHandler = Network };
        Home = new HomeNetwork(Resolver);
        Connection = new ServerConnection(ServerStore);
        Connector = new ServerConnector(Network, Home, Clock, Connection, mayStayPlain: _ => AllowPlain);
        Trust = new ServerTrust(Connection, Connector);
        Session = new AuthSession(NewClient(), TokenStore, new NoCrossTabLock(), Clock, () => 0, PhotoLibrary.Contracts.Auth.LoginClients.Phone); // the phone app's session
        Switcher = new ServerSwitcher(Connection, Connector, Session);
        Start = new AppStart(Connection, Trust, Session);
        Pairing = new PhonePairing(Connection, Connector, Home, Switcher, Session);
        Invite = new PhoneInvite(Connection, Connector, Home, Switcher, Session);
    }

    /// <summary>
    /// May the app talk without encryption? True for most tests: their pretend server has no encrypted port, like the check servers that the
    /// Debug app reaches at 127.0.0.1. False is the release app.
    /// </summary>
    public bool AllowPlain { get; set; } = true;

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));

    public FakeServer Server { get; }

    /// <summary>The app's last handler: plain requests go straight to the pretend server, encrypted ones through its "handshake".</summary>
    public ServerKeyRouter Network { get; }

    public RecordingHandler Recorder { get; }

    public FakeResolver Resolver { get; } = new();

    public HomeNetwork Home { get; }

    public MemoryServerStore ServerStore { get; } = new();

    public MemoryTokenStore TokenStore { get; } = new();

    public ServerConnection Connection { get; }

    public AuthSession Session { get; }

    public ServerConnector Connector { get; }

    public ServerTrust Trust { get; }

    public ServerSwitcher Switcher { get; }

    public AppStart Start { get; }

    public PhonePairing Pairing { get; }

    public PhoneInvite Invite { get; }

    public const string Code = "AbCdEfGhIjKlMnOpQrStUv"; // 22 characters, like a real code

    /// <summary>The text of a QR code for the pretend server (or another id / more addresses).</summary>
    public static string QrText(string address = "http://192.168.1.20:5080", Guid? id = null, string code = Code, params string[] also) =>
        $"{address}/pair#v=1&id={(id ?? FakeServer.DefaultServerId):N}&code={code}"
        + string.Concat(also.Select(other => "&also=" + Uri.EscapeDataString(other)));

    public const string InviteCode = "InViTeCoDeInViTeCoDe12"; // 22 characters

    /// <summary>The text of an invite QR code for the pretend server (path /invite).</summary>
    public static string InviteText(string address = "http://192.168.1.20:5080", Guid? id = null, string code = InviteCode, params string[] also) =>
        $"{address}/invite#v=1&id={(id ?? FakeServer.DefaultServerId):N}&code={code}"
        + string.Concat(also.Select(other => "&also=" + Uri.EscapeDataString(other)));

    /// <summary>The pretend server takes <see cref="InviteCode"/> as a good invite.</summary>
    public void ExpectInvite() => Server.ValidInviteCode = InviteCode;

    /// <summary>The pretend server takes <see cref="Code"/> as the code of a pairing.</summary>
    public void ExpectPairingCode() => Server.ValidPairingCode = Code;

    /// <summary>An HttpClient like the app's: short paths in; the chosen server's address, the home-network rule and the "who are you?" check on the way.</summary>
    public HttpClient NewClient(HttpMessageHandler? network = null) =>
        new(ServerHandlers.Create(Connection, Home, Trust, network ?? Recorder), disposeHandler: false) { BaseAddress = ServerAddressHandler.PlaceholderBase };

    /// <summary>The HttpClient that pages use: <see cref="AuthorizingHandler"/> (adds the access token) in front of the chain.</summary>
    public HttpClient NewPageClient() =>
        new(new AuthorizingHandler(Session) { InnerHandler = ServerHandlers.Create(Connection, Home, Trust, Recorder) }, disposeHandler: false)
        {
            BaseAddress = ServerAddressHandler.PlaceholderBase,
        };

    /// <summary>The app already knows a server (the one the pretend server pretends to be).</summary>
    public async Task SaveServerAsync(string address = HomeAddress, Guid? id = null) =>
        await Connection.SaveAsync(new SavedServer(new Uri(address), id ?? FakeServer.DefaultServerId, "Home PC"), CancellationToken.None);

    public async Task LoginAsync()
    {
        var result = await Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Galaxy S21 FE", CancellationToken.None);
        Assert.True(result.Succeeded, result.ErrorMessage);
    }

    /// <summary>What <see cref="ServerConnector"/> would give for a good server with this id at this address.</summary>
    public static ConnectResult FoundServer(string address, Guid id, string name = "Other PC") =>
        new(ConnectProblem.None, null, new Uri(address), new ServerInfoResponse(ProductInfo.Name, "1.0.0", true, true, name, id));

    public void Dispose()
    {
        Session.Dispose();
        Server.Dispose();
    }
}
