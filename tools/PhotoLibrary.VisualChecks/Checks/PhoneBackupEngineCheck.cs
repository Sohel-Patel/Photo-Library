using System.Diagnostics;
using System.Net.Http.Json;
using ImageMagick;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.7d: the real backup engine (task 3.7) on a real phone, through the Debug-only engine page of the app. The engine reads a folder of
/// test files in the app's private folder (the real Android photo list and the Backup screens are task 3.8) and talks to the server the app
/// is logged in to, through the app's own guarded HTTP chain.
/// <para>
/// Setup: its own small NEW library (<c>.devdata</c> is never opened, the dev server does not need to run): <see cref="CopyServer"/> on a
/// temp folder (prefix <c>3.7-</c>), admin = the dev user, a few made-up pictures so the photo grid can be scrolled. The phone reaches the
/// server over the USB cable (<c>adb reverse</c>) through a <see cref="LinkProxy"/> on this computer: it can break every open connection
/// (a real cut link; <c>adb reverse --remove</c> alone does not break a connection that is open) and it follows the server when the server
/// is started again on a new port. Taps are real finger taps; the page is read through the WebView's debug link.
/// </para>
/// <para>
/// Steps (the Oppo runs all of them, the emulator runs 1, 4, 5 and 6, and 9 when <c>PL_CHECK_37_STEPS</c> names it; timings are printed, not judged): 1 SQLite loads, the page opens with no
/// console error; 2 the fingerprint speed of a 1 GB video (and, with <c>PL_CHECK_37_4GB=1</c>, of one just under the 4,096 MB limit, only
/// if the phone has room), CPU, memory and battery temperature printed; 3 the photo grid is scrolled with real flings while fingerprints are
/// made; 4 about 10 photos and 2 videos are backed up, a second run uploads 0 and reads no file; 5 the server is stopped in the middle of an
/// upload and started again; 6 the app is killed in the middle of an upload; 7 the link is cut in the middle of an upload; 8 pause and
/// resume; 9 the limits: too big, a type the server does not take, deleted forever on the server, a file still being written, and a server
/// that is full. 10 clean end. The big files are made inside the app (a seeded generator), so nothing big crosses the cable.
/// Steps 4 and 9 also check the backup choice (task 5.2c, <c>PhoneBackupEngineCheck.Choice.cs</c>): a pretend camera folder and WhatsApp folder.
/// </para>
/// </summary>
public sealed partial class PhoneBackupEngineCheck : IVisualCheck
{
    private const string ServerName = "Backup PC";
    private const string MediaPath = "files/engine-test/media";
    private const int FillerCount = 60;

    public string Name => "3.7";

    public string Description =>
        "The backup engine on the phone (Debug engine page): SQLite, fingerprint speed, grid scrolling, backup + second run, server stopped / app killed / link cut / pause mid-upload, limits";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private PhoneDriver _d = null!;
    private PhoneApp _app = null!;
    private Adb _adb = null!;
    private DevCredentials _credentials = null!;
    private CancellationToken _token;
    private string _repoRoot = "";
    private bool _isEmulator;
    private StorageCopy? _copy;
    private CopyServer? _server;
    private readonly List<CopyServer> _stoppedServers = [];
    private LinkProxy? _proxy;
    private IReadOnlyList<string> _serverArguments = [];
    private string _tempFolder = "";
    private readonly List<string> _localFiles = [];

    // The size of the file used for "in the middle of an upload" (steps 5 to 8): the Oppo 512 MB (PL_CHECK_37_UPLOAD_MB changes it), the emulator
    // has a 4 GB data disk, so 128 MB.
    private long UploadMegabytes =>
        long.TryParse(Environment.GetEnvironmentVariable("PL_CHECK_37_UPLOAD_MB"), out var chosen) && chosen > 0 ? chosen : (_isEmulator ? 128 : 512);

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        _run = run;
        _credentials = credentials!;
        _token = cancellationToken;
        _repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        _adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        _app = new PhoneApp(_adb);
        _isEmulator = Emulator.IsEmulator(_adb.Serial);
        run.Check(true, $"One phone is connected ({_adb.Serial}{(_isEmulator ? ", the emulator: timings are printed, not judged" : "")})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);
        _d = new PhoneDriver(run, _adb, _app, _credentials, cancellationToken);
        _tempFolder = Directory.CreateTempSubdirectory("pl37-pictures-").FullName;

        string? oldStayAwake = null;
        string? oldDnd = null;
        try
        {
            await PrepareServerAsync();

            var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, cancellationToken);
            run.Check(installed, "The Debug app builds and installs on the phone (dotnet build -t:Install)");
            if (!installed)
            {
                run.Note(tail);
                return;
            }

            oldStayAwake = await _app.StayAwakeSettingAsync(cancellationToken);
            await _app.KeepScreenOnWhilePluggedInAsync(cancellationToken);
            oldDnd = await _app.DoNotDisturbModeAsync(cancellationToken);
            await _app.BlockNotificationsAsync(cancellationToken);
            run.Note("the screen is kept on and Do Not Disturb is on (the old settings are put back at the end)");
            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);

            try
            {
                await FlowAsync();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                // One step that cannot go on must not hide the clean-up and the closing checks.
                run.Check(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
                if (_d.HasPage)
                {
                    await _d.ShotAsync("stopped");
                }
            }
        }
        finally
        {
            await CleanUpAsync(oldStayAwake, oldDnd);
        }

        ReportConsole();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    // =====================================================================================================================
    // the server, the link and the library
    // =====================================================================================================================

    private async Task PrepareServerAsync()
    {
        var run = _run;
        _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck37);
        _server = await CopyServer.StartAsync(_repoRoot, _copy, _serverArguments, _token);

        // The phone's address stays "127.0.0.1:<proxy port>" for the whole run, whatever port the server has after a restart.
        _proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = _server.Address.Port };
        _proxy.Start();

        using (var setupHttp = new HttpClient { BaseAddress = _server.Address })
        {
            await CheckAccounts.SetUpAsync(setupHttp, _credentials, ServerName, _token);
            run.Check(true, "The check's own server is set up: an admin and the dev user as a member, made by an invite (a small new library, nothing from .devdata)");
        }

        if (!_isEmulator)
        {
            // Pictures in the library, so the photo grid has something to scroll (step 3). The phone's own test files are NOT these.
            var (http, api) = await PcApiAsync();
            using (http)
            {
                for (var i = 0; i < FillerCount; i++)
                {
                    var file = MakePicture(Path.Combine(_tempFolder, $"Library-{i:D3}.jpg"), 10_000 + i, 96, 96, noise: false);
                    await TusUpload.UploadAsync(http, file, new DateTime(2025, 1 + i / 20, 1 + i % 28, 10, i % 60, 0, DateTimeKind.Utc), _token);
                }

                var ready = await WaitThumbnailsAsync(api, FillerCount);
                run.Check(ready == FillerCount, $"The library has {ready} of {FillerCount} pictures with thumbnails (so the grid can be scrolled)");
            }
        }

        await _d.LinkAsync(_proxy.Port, _proxy.Port);
        run.Check(true, $"The phone reaches the server over the USB cable (adb reverse): phone 127.0.0.1:{_proxy.Port} to a go-between on this computer, which passes it on to the server (port {_server.Address.Port})");
    }

    /// <summary>A logged-in client for the server as it is NOW (a restarted server has a new port).</summary>
    private async Task<(HttpClient Http, DevApi Api)> PcApiAsync()
    {
        var http = new HttpClient { BaseAddress = _server!.Address, Timeout = TimeSpan.FromMinutes(5) };
        return (http, await DevApi.LoginAsync(http, _credentials, _token));
    }

    private async Task<int> WaitThumbnailsAsync(DevApi api, int expected)
    {
        var stopAt = DateTime.UtcNow.AddSeconds(120);
        var ready = 0;
        while (DateTime.UtcNow < stopAt)
        {
            ready = 0;
            foreach (var month in await api.GetMonthsAsync(_token))
            {
                ready += (await api.GetMonthAsync(month, _token)).Count(item => item.ThumbStatus == "Ready");
            }

            if (ready >= expected)
            {
                break;
            }

            await Task.Delay(1000, _token);
        }

        return ready;
    }

    /// <summary>Stops the server (the process is killed, like a power cut) and starts a new one on the SAME library; the go-between follows it.</summary>
    private async Task RestartServerAsync(IReadOnlyList<string> arguments, bool startAgain = true)
    {
        await _server!.StopKeepingCopyAsync();
        _stoppedServers.Add(_server);
        _serverArguments = arguments;
        if (startAgain)
        {
            _server = await CopyServer.StartAsync(_repoRoot, _copy!, arguments, _token);
            _proxy!.Target = _server.Address.Port;
        }
    }

    private async Task StartServerAgainAsync()
    {
        _server = await CopyServer.StartAsync(_repoRoot, _copy!, _serverArguments, _token);
        _proxy!.Target = _server.Address.Port;
    }

    /// <summary>Every request of the server's log, over all the server processes of this run, in order.</summary>
    private IReadOnlyList<LoggedRequest> AllRequests() =>
        BackupCheckRules.Requests(_stoppedServers.SelectMany(s => s.ReadLog()).Concat(_server?.ReadLog() ?? []));

    /// <summary>The server writes its log a moment after a request ends.</summary>
    private async Task<IReadOnlyList<LoggedRequest>> SettledRequestsAsync()
    {
        await Task.Delay(2000, _token);
        return AllRequests();
    }

    // =====================================================================================================================
    // test files
    // =====================================================================================================================

    private static string MakePicture(string file, int seed, int width, int height, bool noise = true)
    {
        var (r, g, b) = OnlineStatusRules.PictureColor(seed);
        using var image = new MagickImage(new MagickColor(r, g, b), (uint)width, (uint)height);
        if (noise)
        {
            image.AddNoise(NoiseType.Gaussian);
        }

        image.Quality = 85;
        image.Write(file, MagickFormat.Jpeg);
        return file;
    }

    /// <summary>Makes <paramref name="count"/> different pictures on this computer (names IMG_xxxx.jpg), a few hundred KB each.</summary>
    private IReadOnlyList<string> MakePictures(string prefix, int count, int seedStart)
    {
        var files = new List<string>();
        for (var i = 0; i < count; i++)
        {
            files.Add(MakePicture(Path.Combine(_tempFolder, $"{prefix}{i + 1:D2}.jpg"), seedStart + i, 1200 + (i * 40), 900));
        }

        _localFiles.AddRange(files);
        return files;
    }

    /// <summary>
    /// Puts real files into the app's test folder: <c>adb push</c> to a shared place, then the app's own user copies them in with
    /// <c>run-as</c> (works for the Debug app only). The copies are read back by size.
    /// </summary>
    private async Task PushToMediaAsync(IReadOnlyList<string> files)
    {
        const string share = "/data/local/tmp";
        var script = new System.Text.StringBuilder($"mkdir -p {MediaPath}; ");
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            await _adb.RunAsync(["push", file, $"{share}/pl37-{name}"], _token);
            await _adb.RunAsync(["shell", $"chmod 644 {share}/pl37-{name}"], _token);
            script.Append($"cp {share}/pl37-{name} {MediaPath}/{name}; ");
        }

        await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c '{script}true'"], _token);
        await _adb.RunAsync(["shell", $"rm -f {share}/pl37-*"], _token);

        var listing = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} ls {MediaPath}"], _token);
        var missing = files.Select(Path.GetFileName).Where(name => !listing.Contains(name!, StringComparison.Ordinal)).ToList();
        _run.Check(missing.Count == 0, $"{files.Count} real file(s) were copied into the app's test folder{(missing.Count == 0 ? "" : " (missing: " + string.Join(", ", missing) + ")")}");
    }

    // =====================================================================================================================
    // phone measurements
    // =====================================================================================================================

    private async Task<long?> FreeMegabytesAsync() =>
        BackupCheckRules.FreeKilobytes(await _adb.RunAsync(["shell", "df", "/data"], _token)) / 1024;

    private async Task<double?> BatteryTemperatureAsync() =>
        BackupCheckRules.BatteryTemperature(await _adb.RunAsync(["shell", "dumpsys", "battery"], _token));

    private async Task<double?> CpuSecondsAsync()
    {
        var pid = await _app.ProcessIdAsync(_token);
        if (pid is null)
        {
            return null;
        }

        return BackupCheckRules.CpuSeconds(await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} cat /proc/{pid}/stat"], _token));
    }

    // =====================================================================================================================
    // closing
    // =====================================================================================================================

    private async Task CleanUpAsync(string? oldStayAwake, string? oldDnd)
    {
        var run = _run;
        try
        {
            if (_d.HasPage)
            {
                await _d.CloseViewAsync();
            }

            await _app.StopAsync(CancellationToken.None);

            // The big test files on the phone: the whole test folder of the app goes (media, list), then the app's saved settings.
            await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -rf files/engine-test; true'"], CancellationToken.None);
            await _adb.RunAsync(["shell", "rm -f /data/local/tmp/pl37-*"], CancellationToken.None);
            var left = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'ls files 2>/dev/null; true'"], CancellationToken.None);
            run.Check(!left.Contains("engine-test", StringComparison.Ordinal), "The phone is clean: the engine test folder (the big test files and the list) is deleted");
            await _app.ClearSavedSettingsAsync(CancellationToken.None);

            foreach (var port in _d.Links.ToList())
            {
                await _d.UnlinkAsync(port);
            }

            var reverse = await _adb.RunAsync(["reverse", "--list"], CancellationToken.None);
            run.Check(!reverse.Contains("tcp:", StringComparison.Ordinal), "No adb reverse link is left on the phone");

            if (oldStayAwake is not null)
            {
                await _app.RestoreStayAwakeAsync(oldStayAwake, CancellationToken.None);
            }

            if (oldDnd is not null)
            {
                await _app.RestoreDoNotDisturbAsync(oldDnd, CancellationToken.None);
            }

            var free = await FreeMegabytesAsync();
            run.Note($"the phone has {free} MB free at the end");
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or OperationCanceledException)
        {
            run.Check(false, $"The phone could not be put back: {ex.Message}");
        }

        if (_proxy is not null)
        {
            await _proxy.DisposeAsync();
        }

        if (_server is not null)
        {
            await _server.DisposeAsync();
            run.Check(_server.ProcessGone && _server.PortFree && _server.FolderDeleted, "The server is stopped, its port is free and its temp folder is deleted");
        }

        foreach (var stopped in _stoppedServers)
        {
            run.Check(stopped.ProcessGone, "An earlier server process of this run is gone");
        }

        try
        {
            Directory.Delete(_tempFolder, recursive: true);
        }
        catch (IOException)
        {
            run.Note($"could not delete {_tempFolder}");
        }
    }

    private void ReportConsole()
    {
        var problems = _d.ConsoleProblems;
        _run.Check(problems.Count == 0, $"The app's page wrote no console error or warning ({problems.Count}){(problems.Count > 0 ? ": " + string.Join(" | ", problems.Take(5)) : "")}");
    }
}
