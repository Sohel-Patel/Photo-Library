using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoLibrary.Server.Maintenance;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Maintenance;

/// <summary>A console that "types" the given lines and keeps everything that was written (task 4.10d).</summary>
internal sealed class FakeResetConsole(params string[] typed) : IResetConsole
{
    private readonly Queue<string> _typed = new(typed);
    private readonly System.Text.StringBuilder _output = new();

    public bool IsInteractive { get; set; } = true;

    public string Output => _output.ToString();

    /// <summary>How many hidden reads (passwords) were asked for.</summary>
    public int HiddenReads { get; private set; }

    public void WriteLine(string text = "") => _output.AppendLine(text);

    public void Write(string text) => _output.Append(text);

    public string? ReadLine() => _typed.TryDequeue(out var line) ? line : null;

    public string? ReadHidden()
    {
        HiddenReads++;
        return _typed.TryDequeue(out var line) ? line : null;
    }
}

/// <summary>A pretend PC: Administrator or not, the service's state, and the Event Log lines.</summary>
internal sealed class FakeResetMachine : IResetMachine
{
    public bool IsAdministrator { get; set; } = true;

    /// <summary>What the UAC prompt answers.</summary>
    public bool AdministratorWindowStarts { get; set; }

    public List<IReadOnlyList<string>> AdministratorStarts { get; } = [];

    public string UserName => @"PC\Owner";

    public string? State { get; set; } = "running";

    public List<string> EventLog { get; } = [];

    public bool TryStartAsAdministrator(IReadOnlyList<string> arguments)
    {
        AdministratorStarts.Add(arguments);
        return AdministratorWindowStarts;
    }

    public string? ServiceState() => State;

    public void WriteEventLog(string message) => EventLog.Add(message);
}

/// <summary>A real library made by a real test server, and its own config file, for the reset (task 4.10d).</summary>
internal sealed class ResetLibrary : IAsyncDisposable
{
    public const string NewPassword = "the new admin password";

    private ResetLibrary(string folder) => Folder = folder;

    public string Folder { get; }

    public string StorageRoot => Path.Combine(Folder, "library");

    public string ConfigFile => Path.Combine(Folder, "config.json");

    public string DatabaseFile => Path.Combine(StorageRoot, "data", "library.db");

    /// <summary>The server, while it runs (null after <see cref="StopServerAsync"/>).</summary>
    public ApiTestServer? Server { get; private set; }

    public Guid MemberId { get; private set; }

    /// <summary>Setup done (admin + one member with one photo row), the server still running.</summary>
    public static async Task<ResetLibrary> CreateAsync()
    {
        var library = new ResetLibrary(Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "reset-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(library.Folder);
        library.Server = new ApiTestServer(storageRoot: library.StorageRoot);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await library.Server.SetupAsync()).StatusCode);
        library.MemberId = await library.Server.EnsureMemberAsync();
        await library.Server.AddAssetAsync(library.MemberId, new string('b', 64));
        await library.WriteConfigAsync(library.StorageRoot);
        return library;
    }

    /// <summary>Writes the config file like an installed server has it: the folder, the port and the id of the library (from its marker).</summary>
    public async Task WriteConfigAsync(string? storageRoot)
    {
        var settings = new Dictionary<string, object>();
        if (storageRoot is not null)
        {
            using var marker = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(StorageRoot, "photolibrary-library.json")));
            settings["StorageRoot"] = storageRoot;
            settings["Port"] = 5555;
            settings["LibraryId"] = marker.RootElement.GetProperty("libraryId").GetString()!;
        }

        await File.WriteAllTextAsync(ConfigFile, JsonSerializer.Serialize(settings));
    }

    public async Task StopServerAsync()
    {
        if (Server is not null)
        {
            await Server.DisposeAsync();
            Server = null;
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>The arguments of the reset: ALWAYS with <c>--ConfigFile</c>, never the machine's config file.</summary>
    public string[] Arguments(params string[] extra) =>
        [AdminPasswordReset.Command, "--ConfigFile", ConfigFile, AdminPasswordReset.BusyTimeoutSetting.Insert(0, "--"), "2", .. extra];

    public Task<int> RunAsync(FakeResetConsole console, FakeResetMachine? machine = null, params string[] extra) =>
        AdminPasswordReset.RunAsync(Arguments(extra), console, machine ?? new FakeResetMachine(), Server?.Clock ?? TimeProvider.System, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await StopServerAsync();
        PhotoLibrary.Core.Tests.TempFolder.DeleteWithRetries(Folder);
    }
}
