using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>Collects the progress reports as they arrive (not through <see cref="Progress{T}"/>, which posts them later).</summary>
internal sealed class ProgressLog : IProgress<BackupProgress>
{
    private readonly Lock _lock = new();
    private readonly List<BackupProgress> _reports = [];

    public IReadOnlyList<BackupProgress> Reports
    {
        get
        {
            lock (_lock)
            {
                return [.. _reports];
            }
        }
    }

    public void Report(BackupProgress value)
    {
        lock (_lock)
        {
            _reports.Add(value);
        }
    }

    public bool Has(BackupStage stage) => Reports.Any(r => r.Stage == stage);
}

/// <summary>What a test may change about the engine and its server. The defaults never make a test wait for real time or for a clock nobody moves.</summary>
internal sealed class HarnessSettings
{
    public IDictionary<string, string?>? ServerSettings { get; init; }

    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>Small pieces, so a 100 KB photo is sent in several PATCH requests.</summary>
    public int PieceSizeBytes { get; init; } = 20_000;

    public TimeSpan ServerWaitLimit { get; init; } = TimeSpan.FromMinutes(30);

    public TimeSpan PauseWaitLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Zero: after the last byte the engine does not wait for a server that "may be saving" (the fake clock would never end the wait).</summary>
    public TimeSpan ConfirmWindow { get; init; } = TimeSpan.Zero;

    public TimeSpan ProgressInterval { get; init; } = TimeSpan.Zero;

    public int StatusReadEveryFiles { get; init; } = 50;

    public int MaxServerFailuresInARow { get; init; } = 5;
}

/// <summary>
/// Everything a test of the engine needs: the REAL server (in memory), a pretend phone (a folder of files, wrapped so reads are
/// counted), a phone list file, a fake clock and the engine. <c>await using var h = await EngineHarness.StartAsync();</c>
/// </summary>
internal sealed class EngineHarness : IAsyncDisposable
{
    private EngineHarness(BackupTestKit kit, RealServer server, BackupTarget target, HarnessSettings settings)
    {
        Kit = kit;
        Server = server;
        Target = target;
        Settings = settings;
        Phone = new CountingPhoneMedia(kit.Media);
        Pause = new BackupPause();
        Engine = NewEngine(kit.Store);
    }

    public BackupTestKit Kit { get; }

    public RealServer Server { get; }

    public BackupTarget Target { get; set; }

    /// <summary>What <see cref="RunAsync"/> backs up (task 5.2). Everything, like the app.</summary>
    public BackupChoice Choice { get; set; } = BackupChoice.Everything;

    public HarnessSettings Settings { get; }

    public CountingPhoneMedia Phone { get; }

    public BackupPause Pause { get; }

    public BackupEngine Engine { get; private set; }

    public ProgressLog Progress { get; } = new();

    public FaultState Faults => Server.Faults;

    public FolderPhoneMedia Folder => Kit.Media;

    public static async Task<EngineHarness> StartAsync(HarnessSettings? settings = null)
    {
        settings ??= new HarnessSettings();
        var kit = await BackupTestKit.CreateAsync();
        var server = await RealServer.StartAsync(settings.ServerSettings, settings.ConfigureServices);
        var info = await server.StableHttp.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info");
        var target = new BackupTarget(info!.ServerId!.Value.ToString(), "admin");
        return new EngineHarness(kit, server, target, settings);
    }

    public BackupEngine NewEngine(BackupStore store, HttpClient? http = null, BackupPause? pause = null) =>
        new(Phone, store, http ?? Server.StableHttp, new BackupEngineOptions
        {
            Remote = new RemoteOptions { PieceSizeBytes = Settings.PieceSizeBytes, Time = Kit.Time },
            ServerWaitLimit = Settings.ServerWaitLimit,
            PauseWaitLimit = Settings.PauseWaitLimit,
            ConfirmWindow = Settings.ConfirmWindow,
            ProgressInterval = Settings.ProgressInterval,
            StatusReadEveryFiles = Settings.StatusReadEveryFiles,
            MaxServerFailuresInARow = Settings.MaxServerFailuresInARow,
        }, pause ?? Pause);

    /// <summary>An app restart: the list file is closed and opened again, and a new engine is made on it.</summary>
    public async Task RestartAppAsync()
    {
        await Kit.ReopenStoreAsync();
        Engine = NewEngine(Kit.Store);
    }

    public Task<BackupRunResult> RunAsync(CancellationToken cancellationToken = default) =>
        Engine.RunAsync(Target, Choice, Progress, cancellationToken);

    /// <summary>Makes a made-up photo (a small valid JPEG) on the pretend phone. Returns its id (the path).</summary>
    public string AddPhoto(string path, int seed, int size = 3_000, DateTimeOffset? modified = null)
    {
        var full = Path.Combine(Kit.PhoneFolder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Photos.Make(seed, size));
        File.SetLastWriteTimeUtc(full, (modified ?? NextDate()).UtcDateTime);
        return path;
    }

    /// <summary>A file that says it is a photo but is not one (random bytes): the server refuses it every time. Returns its id.</summary>
    public string AddNotAPhoto(string path, int size = 3_000)
    {
        var full = Path.Combine(Kit.PhoneFolder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var bytes = new byte[size];
        new Random(99).NextBytes(bytes);
        File.WriteAllBytes(full, bytes);
        File.SetLastWriteTimeUtc(full, NextDate().UtcDateTime);
        return path;
    }

    public byte[] BytesOf(string path) => File.ReadAllBytes(Path.Combine(Kit.PhoneFolder, path));

    private int _counter;

    private DateTimeOffset NextDate() => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(++_counter);

    // ---------------------------------------------------------------- what the server knows

    public async Task<bool> ServerHasAsync(byte[] bytes)
    {
        var check = await new BackupServerClient(Server.StableHttp).CheckAsync([Photos.Hash(bytes)], CancellationToken.None);
        Assert.True(check.Ok);
        return !check.Value!.Missing.Contains(Photos.Hash(bytes));
    }

    public Task<int> ServerAssetCountAsync() =>
        Server.Server.WithDatabaseAsync(async (db, _) => await db.Assets.CountAsync());

    /// <summary>Uploads a file straight to the server (as another phone or the web page would), without the engine.</summary>
    public async Task UploadToServerAsync(byte[] bytes, string name = "other.jpg")
    {
        var tus = new TusClient(Server.StableHttp, new RemoteOptions { PieceSizeBytes = 1_000_000 });
        var created = await tus.CreateAsync(new TusNewUpload(bytes.Length, name, Photos.Hash(bytes), null), CancellationToken.None);
        Assert.True(created.Ok, created.Message);
        var sent = await tus.SendAsync(created.Value!, 0, bytes.Length, Photos.OpenFrom(bytes), null, CancellationToken.None);
        Assert.True(sent.AllSent);
    }

    public async Task MoveToTrashOnServerAsync()
    {
        var id = await Server.Server.WithDatabaseAsync(async (db, _) => (await db.Assets.SingleAsync()).Id);
        var response = await Server.StableHttp.DeleteAsync($"api/v1/assets/{id}");
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The server forgets the photo as if its row were gone (a lost database, a restored backup).</summary>
    public Task RemoveAssetRowsFromServerAsync() =>
        Server.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.Assets.RemoveRange(db.Assets);
            return await db.SaveChangesAsync();
        });

    /// <summary>The owner "deleted forever" this fingerprint on the server.</summary>
    public async Task AddDeletedForeverOnServerAsync(string sha256)
    {
        var owner = await Server.Server.GetUserIdAsync(PhotoLibrary.Server.Tests.Auth.ApiTestServer.MemberName);
        await Server.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.DeletedFingerprints.Add(new DeletedFingerprint { OwnerId = owner, Sha256 = sha256, DeletedAtUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
    }


    public int UploadStarts => Faults.Seen.Count(r => r.Method == "POST" && r.Path.TrimEnd('/').EndsWith("/uploads", StringComparison.Ordinal));

    public int PatchCount => Faults.Count("PATCH");

    public int StatusReads => Faults.Seen.Count(r => r.Path.EndsWith("/server/status", StringComparison.Ordinal));

    public int Checks => Faults.Seen.Count(r => r.Method == "POST" && r.Path.EndsWith("/assets/check", StringComparison.Ordinal));

    // ---------------------------------------------------------------- time and waiting

    /// <summary>
    /// Moves the fake clock forward (30 seconds at a time, every 10 ms of real time) while the engine is WAITING (server off, paused,
    /// asking whether a file was kept), until the run ends. The clock never moves while a file is on its way: that would fire the
    /// 60 second watchdog of the piece.
    /// </summary>
    public async Task<T> MoveClockWhileWaitingAsync<T>(Task<T> run, TimeSpan? step = null, int giveUpAfterSeconds = 60)
    {
        var started = DateTimeOffset.UtcNow;
        while (!run.IsCompleted)
        {
            var stage = Progress.Reports.LastOrDefault()?.Stage;
            if (stage is BackupStage.WaitingForServer or BackupStage.Paused or BackupStage.Confirming)
            {
                Kit.Time.Advance(step ?? TimeSpan.FromSeconds(30));
            }

            await Task.Delay(10);
            if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(giveUpAfterSeconds))
            {
                throw new TimeoutException("The run did not end.");
            }
        }

        return await run;
    }

    /// <summary>Waits (real time, short) until a condition is true.</summary>
    public static async Task WaitForAsync(Func<bool> condition, string what, int seconds = 30)
    {
        var started = DateTimeOffset.UtcNow;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(seconds))
            {
                throw new TimeoutException($"Waited {seconds} s for: {what}");
            }

            await Task.Delay(5);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        await Kit.DisposeAsync();
    }
}
