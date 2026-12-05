using System.Reflection;

namespace PhotoLibrary.Server;

/// <summary>The app's name and version, in one place for the log and for <c>/api/v1/server/info</c>.</summary>
public static class AppVersion
{
    /// <summary>A placeholder: the app name is not decided yet.</summary>
    public const string ProductName = "PhotoLibrary";

    /// <summary>The full version with the git commit, for example "1.0.0+81784e7...". For the log.</summary>
    public static string Full { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The version without the git commit, for example "1.0.0". For the apps.</summary>
    public static string Short { get; } = Full.Split('+')[0];
}
