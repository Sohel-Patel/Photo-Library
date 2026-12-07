using System.Xml.Linq;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>Finds and reads the files of <c>src/PhotoLibrary.Mobile</c>.</summary>
internal static class MobileProjectFiles
{
    public static string Folder { get; } = Path.Combine(FindRepoRoot(), "src", "PhotoLibrary.Mobile");

    public static string Read(params string[] relativePath) => File.ReadAllText(PathTo(relativePath));

    public static string PathTo(params string[] relativePath) => Path.Combine([Folder, .. relativePath]);

    /// <summary>The project file as XML.</summary>
    public static XDocument Project() => XDocument.Load(PathTo("PhotoLibrary.Mobile.csproj"));

    /// <summary>The text of a setting such as ApplicationId, or null if the project file does not have it.</summary>
    public static string? Setting(string name) =>
        Project().Descendants(name).Select(e => e.Value.Trim()).FirstOrDefault();

    // Walks up from the test's folder until it finds the solution file.
    private static string FindRepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
            {
                return folder.FullName;
            }

            folder = folder.Parent;
        }

        throw new InvalidOperationException("PhotoLibrary.slnx was not found above " + AppContext.BaseDirectory);
    }
}
