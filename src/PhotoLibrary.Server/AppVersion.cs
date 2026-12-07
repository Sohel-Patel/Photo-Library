using System.Reflection;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.Server;

/// <summary>The app's name and version, in one place for the log and for <c>/api/v1/server/info</c>.</summary>
public static class AppVersion
{
    /// <summary>A placeholder: the app name is not decided yet. It lives in Contracts, so the apps read the same name.</summary>
    public const string ProductName = ProductInfo.Name;

    /// <summary>The full version with the git commit, for example "1.0.0+81784e7...". For the log.</summary>
    public static string Full { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The version without the git commit, for example "1.0.0". For the apps.</summary>
    public static string Short { get; } = Full.Split('+')[0];
}
