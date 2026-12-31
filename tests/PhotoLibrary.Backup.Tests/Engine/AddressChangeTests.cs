using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>
/// Task 4.9d: the server gets a new address while the phone backs up. The engine talks through the app's REAL chain of handlers (which address, is it my
/// server) to the real server, which first lives at one pretend address and then at another. (How the app finds the new address: ServerFinderTests.)
/// </summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class AddressChangeTests
{
    private static readonly Uri OldAddress = new("http://192.168.1.20:5080/");
    private static readonly Uri NewAddress = new("http://192.168.1.33:5080/");

    [Fact]
    public async Task Backup_GoesOnAtTheNewAddress_AndSendsNothingTwice()
    {
        const int size = 100_000;
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: size);
        var phone = await Phone.StartAsync(h);

        // After the second piece the server is gone from its old address.
        var gone = 0;
        h.Faults.AfterWrite = _ =>
        {
            if (h.PatchCount >= 2 && Interlocked.Exchange(ref gone, 1) == 0)
            {
                phone.ServerIsAt = NewAddress;
            }
        };
        var run = h.NewEngine(h.Kit.Store, phone.Http).RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None);
        await EngineHarness.WaitForAsync(() => h.Progress.Has(BackupStage.WaitingForServer), "the backup waits for the server");

        // The finder saves the new address (only the address: same id, same login).
        Assert.True(await phone.Connection.MoveAsync(phone.Connection.Current!, NewAddress, CancellationToken.None));
        var result = await h.MoveClockWhileWaitingAsync(run);

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
        Assert.Equal(1, h.UploadStarts); // the same half upload went on
        Assert.Equal(size / h.Settings.PieceSizeBytes, h.PatchCount); // every piece once
        Assert.Contains(phone.Requests, uri => uri.Authority == NewAddress.Authority && uri.AbsolutePath.Contains("/uploads/", StringComparison.Ordinal));
        Assert.Equal(1, await h.ServerAssetCountAsync());
    }

    [Fact]
    public async Task BackupList_StaysAfterAnAddressChange()
    {
        await using var h = await EngineHarness.StartAsync();
        var ids = Enumerable.Range(1, 3).Select(seed => h.AddPhoto($"{seed}.jpg", seed)).ToList();
        var phone = await Phone.StartAsync(h);
        var engine = h.NewEngine(h.Kit.Store, phone.Http);
        Assert.Equal(BackupRunKind.Complete, (await engine.RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None)).Kind);
        var started = h.UploadStarts;

        phone.ServerIsAt = NewAddress;
        Assert.True(await phone.Connection.MoveAsync(phone.Connection.Current!, NewAddress, CancellationToken.None));
        var second = await engine.RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None);

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(3, started);
        Assert.Equal(started, h.UploadStarts); // nothing was sent again
        foreach (var id in ids)
        {
            Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(id)).State);
        }
    }

    /// <summary>The app's chain in front of the harness' server, which answers at one address only.</summary>
    private sealed class Phone : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _server;
        private readonly Lock _lock = new();
        private readonly List<Uri> _requests = [];

        private Phone(EngineHarness h)
        {
            _server = new HttpMessageInvoker(new ForwardingHandler(() => h.Server.Http));
            var home = new HomeNetwork(new NoNames());
            var trust = new ServerTrust(Connection, new ServerConnector(this, home, TimeProvider.System, mayStayPlain: _ => true));
            Http = new HttpClient(ServerHandlers.Create(Connection, home, trust, this))
            {
                BaseAddress = ServerAddressHandler.PlaceholderBase,
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        public ServerConnection Connection { get; } = new(new MemoryStore());

        public HttpClient Http { get; }

        public Uri ServerIsAt { get; set; } = OldAddress;

        public IReadOnlyList<Uri> Requests
        {
            get
            {
                lock (_lock)
                {
                    return [.. _requests];
                }
            }
        }

        public static async Task<Phone> StartAsync(EngineHarness h)
        {
            var phone = new Phone(h);
            await phone.Connection.SaveAsync(new SavedServer(OldAddress, Guid.Parse(h.Target.ServerId), "Home PC"), CancellationToken.None);
            return phone;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Authority != ServerIsAt.Authority)
            {
                throw new HttpRequestException("Nobody answers at " + request.RequestUri.Authority);
            }

            lock (_lock)
            {
                _requests.Add(request.RequestUri);
            }

            return _server.SendAsync(request, cancellationToken);
        }
    }

    private sealed class NoNames : IHostResolver
    {
        public Task<IReadOnlyList<System.Net.IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<System.Net.IPAddress>>([]);
    }

    private sealed class MemoryStore : IServerStore
    {
        private SavedServer? _saved;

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
}
