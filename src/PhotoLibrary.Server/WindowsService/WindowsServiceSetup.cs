using System.ServiceProcess;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace PhotoLibrary.Server.WindowsService;

/// <summary>
/// Lets the server run as a Windows service (task 4.1a). It changes nothing when the server is not started by the
/// Windows service manager: <c>dotnet run</c>, the tests, Linux and Docker all run as before.
/// </summary>
public static class WindowsServiceSetup
{
    /// <summary>The service name. The installer (task 4.1c) must use the same name.</summary>
    public const string ServiceName = "PhotoLibrary";

    /// <summary>True when the Windows service manager started this process.</summary>
    public static bool IsRunningAsService => WindowsServiceHelpers.IsWindowsService();

    /// <summary>
    /// The builder options. A service starts with System32 as its current folder, and a published server may be started
    /// from any folder (a shortcut, a command prompt), so for both the content root must be the program folder; it has to
    /// be given here, because the host builder refuses to change it later.
    /// </summary>
    public static WebApplicationOptions CreateOptions(string[] args) =>
        new()
        {
            Args = args,
            ContentRootPath = ChooseContentRoot(IsRunningAsService, IsPublishedBuild, AppContext.BaseDirectory),
        };

    /// <summary>
    /// The program folder for a service or a published build; null (the current folder, the normal rule) for
    /// <c>dotnet run</c> and the tests, which find their settings and web app files in the project folder.
    /// </summary>
    public static string? ChooseContentRoot(bool isService, bool isPublishedBuild, string programFolder) =>
        isService || isPublishedBuild ? programFolder : null;

    /// <summary>The metadata that <c>dotnet publish</c> puts into the server (see PhotoLibrary.Server.csproj).</summary>
    public const string PublishedBuildMetadata = "PhotoLibrary.PublishedBuild";

    /// <summary>True for a build made by <c>dotnet publish</c> (the installer's build); false for <c>dotnet build</c> / <c>dotnet run</c>.</summary>
    public static bool IsPublishedBuild { get; } =
        typeof(WindowsServiceSetup).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .Any(attribute => attribute.Key == PublishedBuildMetadata && attribute.Value == "true");

    /// <summary>Registers the Windows service host. It does nothing unless the service manager started the process.</summary>
    public static WebApplicationBuilder UsePhotoLibraryWindowsService(this WebApplicationBuilder builder)
    {
        builder.Host.UseWindowsService(options => options.ServiceName = ServiceName);
        return builder;
    }

    /// <summary>
    /// A Windows service cannot start a second host in the same process: the service manager sees the first one
    /// stop and the service is "stopped". So after the setup wizard chose the storage folder, the service stops with
    /// an error code. The installer's recovery settings (task 4.1c) then start it again, and it reads the new config.
    /// Does nothing when the server is not a Windows service.
    /// </summary>
    public static void ReportRestartToServiceManager(IHostLifetime hostLifetime)
    {
        if (OperatingSystem.IsWindows() && hostLifetime is ServiceBase service)
        {
            service.ExitCode = RestartExitCode;
        }
    }

    /// <summary>The exit code the service reports when it stops only to be started again.</summary>
    public const int RestartExitCode = 3;
}
