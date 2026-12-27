using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Windows;

/// <summary>Where the Windows build of task 4.1 puts its files (deploy/windows/publish.ps1 and build-installer.ps1).</summary>
public static class ReleaseFiles
{
    /// <summary>The ONE version number: &lt;Version&gt; in Directory.Build.props.</summary>
    public static string ReadVersion(string repoRoot)
    {
        var props = File.ReadAllText(Path.Combine(repoRoot, "Directory.Build.props"));
        var match = Regex.Match(props, @"<Version>(\d+\.\d+\.\d+)</Version>");
        return match.Success
            ? match.Groups[1].Value
            : throw new VisualCheckException("Directory.Build.props has no <Version>x.y.z</Version>.");
    }

    /// <summary>The version the phone app shows: &lt;ApplicationDisplayVersion&gt; in the Mobile project (one place; the checks never hard-code it).</summary>
    public static string ReadAppDisplayVersion(string repoRoot)
    {
        var project = File.ReadAllText(Path.Combine(repoRoot, "src", "PhotoLibrary.Mobile", "PhotoLibrary.Mobile.csproj"));
        var match = Regex.Match(project, @"<ApplicationDisplayVersion>(\d+\.\d+)</ApplicationDisplayVersion>");
        return match.Success
            ? match.Groups[1].Value
            : throw new VisualCheckException("PhotoLibrary.Mobile.csproj has no <ApplicationDisplayVersion>x.y</ApplicationDisplayVersion>.");
    }

    /// <summary>The phone app's version code: &lt;ApplicationVersion&gt; in the Mobile project.</summary>
    public static string ReadAppVersionCode(string repoRoot)
    {
        var project = File.ReadAllText(Path.Combine(repoRoot, "src", "PhotoLibrary.Mobile", "PhotoLibrary.Mobile.csproj"));
        var match = Regex.Match(project, @"<ApplicationVersion>(\d+)</ApplicationVersion>");
        return match.Success
            ? match.Groups[1].Value
            : throw new VisualCheckException("PhotoLibrary.Mobile.csproj has no <ApplicationVersion>n</ApplicationVersion>.");
    }

    /// <summary>The self-contained server of publish.ps1.</summary>
    public static string PublishedExe(string repoRoot) => Path.Combine(repoRoot, "artifacts", "windows", "server", "PhotoLibrary.Server.exe");

    /// <summary>The installer of build-installer.ps1 for this version.</summary>
    public static string Installer(string repoRoot, string version) => Path.Combine(repoRoot, "artifacts", "windows", $"PhotoLibrary-Setup-{version}.exe");

    /// <summary>True when a file's version (product or file version) starts with <paramref name="version"/>.</summary>
    public static bool HasVersion(string file, string version)
    {
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(file);
        return (info.ProductVersion ?? "").StartsWith(version, StringComparison.Ordinal)
            || (info.FileVersion ?? "").StartsWith(version, StringComparison.Ordinal);
    }
}
