using System.ServiceProcess;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Tests.WindowsService;

public sealed class WindowsServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "svc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // SQLite keeps closed connections in a pool, which keeps the database file open (Windows then cannot delete it).
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void NotStartedByTheServiceManager_IsNotAService()
    {
        Assert.False(WindowsServiceSetup.IsRunningAsService);
    }

    [Fact]
    public void PublishedBuild_UsesItsProgramFolder_EvenWhenStartedFromAnotherFolder()
    {
        Assert.Equal(@"C:\Program Files\PhotoLibrary\", WindowsServiceSetup.ChooseContentRoot(isService: false, isPublishedBuild: true, @"C:\Program Files\PhotoLibrary\"));
    }

    [Fact]
    public void Service_UsesItsProgramFolder()
    {
        Assert.Equal(@"C:\app\", WindowsServiceSetup.ChooseContentRoot(isService: true, isPublishedBuild: false, @"C:\app\"));
    }

    [Fact]
    public void DotnetRunAndTests_KeepTheNormalContentRoot()
    {
        Assert.Null(WindowsServiceSetup.ChooseContentRoot(isService: false, isPublishedBuild: false, @"C:\app\"));
        Assert.False(WindowsServiceSetup.IsPublishedBuild); // the tests use a normal build, not a published one
    }

    [Fact]
    public void OnlyDotnetPublish_MarksTheBuildAsPublished()
    {
        var project = RepoFiles.Read("src", "PhotoLibrary.Server", "PhotoLibrary.Server.csproj");

        Assert.Contains("<ItemGroup Condition=\"'$(_IsPublishing)' == 'true'\">", project);
        Assert.Contains($"<AssemblyMetadata Include=\"{WindowsServiceSetup.PublishedBuildMetadata}\" Value=\"true\" />", project);
    }

    [Fact]
    public void NotAService_ContentRootIsLeftAlone()
    {
        var options = WindowsServiceSetup.CreateOptions(["--Port", "5081"]);

        Assert.Null(options.ContentRootPath);
        Assert.NotNull(options.Args);
        Assert.Equal(new[] { "--Port", "5081" }, options.Args.ToArray());
    }

    [Fact]
    public async Task TheTestServer_RunsAsAConsoleApp_NotAsAWindowsService()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?> { ["StorageRoot"] = _folder });
        using var client = factory.CreateClient(); // starts the server

        var lifetime = factory.Services.GetRequiredService<IHostLifetime>();

        Assert.False(OperatingSystem.IsWindows() && lifetime is ServiceBase);
    }

    [Fact]
    public async Task ShutdownTimeout_ComesFromTheConfig()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _folder,
            ["ShutdownTimeoutSeconds"] = "7",
        });
        using var client = factory.CreateClient();

        var host = factory.Services.GetRequiredService<IOptions<HostOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(7), host.ShutdownTimeout);
    }

    [Fact]
    public async Task ShutdownTimeout_DefaultIs15Seconds_BelowWhatTheServiceManagerAllows()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?> { ["StorageRoot"] = _folder });
        using var client = factory.CreateClient();

        var host = factory.Services.GetRequiredService<IOptions<HostOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(15), host.ShutdownTimeout);
    }

    [Fact]
    public void Development_NeverReadsTheRealProgramDataConfigFile()
    {
        var path = ConfigurationSetup.ResolveConfigFile(
            Environment("Development", @"C:\repo\src\PhotoLibrary.Server"),
            configFileSetting: null, overrideVariable: null, isWindows: true, commonAppDataFolder: @"C:\ProgramData");

        Assert.Equal(Path.Combine(@"C:\repo\src\PhotoLibrary.Server", "config.development.json"), path);
        Assert.DoesNotContain("ProgramData", path);
    }

    [Fact]
    public void Production_ReadsTheMachineConfigFile()
    {
        var path = ConfigurationSetup.ResolveConfigFile(
            Environment("Production", @"C:\Program Files\PhotoLibrary"),
            configFileSetting: null, overrideVariable: null, isWindows: true, commonAppDataFolder: @"C:\ProgramData");

        Assert.Equal(Path.Combine(@"C:\ProgramData", "PhotoLibrary", "config.json"), path);
    }

    [Fact]
    public void Development_StillObeysTheConfigFileSetting()
    {
        var path = ConfigurationSetup.ResolveConfigFile(
            Environment("Development", @"C:\repo\src\PhotoLibrary.Server"),
            configFileSetting: @"D:\check\config.json", overrideVariable: null, isWindows: true, commonAppDataFolder: @"C:\ProgramData");

        Assert.Equal(@"D:\check\config.json", path);
    }

    [Fact]
    public void StartupLogger_WritesAFileInTheGivenFolder()
    {
        var logsFolder = Path.Combine(_folder, "logs");

        var logger = (IDisposable)LoggingSetup.CreateStartupLogger(logsFolder);
        ((Serilog.ILogger)logger).Error(new InvalidOperationException("the disk is missing"), "PhotoLibrary server stopped because of an error");
        logger.Dispose(); // flushes the file

        var file = Assert.Single(Directory.GetFiles(logsFolder, "startup-*.log"));
        var text = File.ReadAllText(file);
        Assert.Contains("PhotoLibrary server stopped because of an error", text);
        Assert.Contains("the disk is missing", text);
    }

    [Fact]
    public void StartupLogger_WithoutAFolder_WritesNoFile()
    {
        var logger = (IDisposable)LoggingSetup.CreateStartupLogger();
        ((Serilog.ILogger)logger).Information("console only");
        logger.Dispose();

        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void StartupLogger_ThatCannotWrite_DoesNotFailTheServer()
    {
        // A file where the folder should be: the log cannot be made, and the start goes on.
        Directory.CreateDirectory(_folder);
        var blocker = Path.Combine(_folder, "not-a-folder");
        File.WriteAllText(blocker, "x");

        var logger = (IDisposable)LoggingSetup.CreateStartupLogger(Path.Combine(blocker, "logs"));
        ((Serilog.ILogger)logger).Information("still fine");
        logger.Dispose();
    }

    [Fact]
    public void EventLogWriter_NeverThrows_EvenWithoutTheEventSource()
    {
        // A fake Event Log that fails like a PC without the "PhotoLibrary" source (or without the right to write). The real Event Log is
        // never touched: run by an Administrator, the real one would CREATE the source (gate 4.5a).
        var tries = 0;
        void MissingSource(string source, string message, bool isError, int eventId)
        {
            tries++;
            throw new ArgumentException("The source 'PhotoLibrary' is not registered.");
        }

        WindowsEventLogWriter.TryWriteFatalStop(new InvalidOperationException("test: no real error"), MissingSource);
        WindowsEventLogWriter.TryWriteLibraryProblem("test: no real problem", MissingSource);

        Assert.Equal(OperatingSystem.IsWindows() ? 2 : 0, tries);
    }

    [Fact]
    public void EventLogWriter_WritesOneShortEntry_WithTheInstallersSourceAndTheRightId()
    {
        var written = new List<(string Source, string Message, bool IsError, int Id)>();
        void Fake(string source, string message, bool isError, int eventId) => written.Add((source, message, isError, eventId));

        WindowsEventLogWriter.TryWriteFatalStop(new InvalidOperationException(new string('x', 20_000)), Fake);
        WindowsEventLogWriter.TryWriteLibraryProblem("the disk may not be connected", Fake);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Empty(written);
            return;
        }

        Assert.Equal(2, written.Count);
        Assert.Equal(("PhotoLibrary", true, 1), (written[0].Source, written[0].IsError, written[0].Id));
        Assert.Equal(WindowsEventLogWriter.MaxMessageLength, written[0].Message.Length);
        Assert.Equal(("PhotoLibrary", false, 2), (written[1].Source, written[1].IsError, written[1].Id));
        Assert.Contains("the disk may not be connected", written[1].Message);
    }

    [Fact]
    public void NoTest_WritesToTheRealEventLog()
    {
        // Every test call of the writer must give a fake (a second argument). A call with one argument, or EventLog itself, would write to
        // the real Windows Event Log of the PC that runs the tests and, as an Administrator, create the "PhotoLibrary" source there.
        var testsFolder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var realCalls = Directory.EnumerateFiles(testsFolder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(file => File.ReadLines(file).Select(line => (file, line)))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.line, @"TryWrite(FatalStop|LibraryProblem)\([^,;]*\);")
                || x.line.Contains("EventLog" + ".WriteEntry", StringComparison.Ordinal)
                || x.line.Contains("EventLog" + ".CreateEventSource", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.file)}: {x.line.Trim()}")
            .ToList();

        Assert.True(Directory.Exists(Path.Combine(testsFolder, "PhotoLibrary.Server.Tests")), $"tests folder not found: {testsFolder}");
        Assert.Empty(realCalls);
    }

    private static IHostEnvironment Environment(string name, string contentRoot) =>
        new FakeEnvironment(name, contentRoot);

    private sealed class FakeEnvironment(string name, string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "PhotoLibrary.Server";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
