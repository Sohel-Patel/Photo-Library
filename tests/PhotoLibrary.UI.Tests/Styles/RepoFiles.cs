namespace PhotoLibrary.UI.Tests.Styles;

/// <summary>Reads files of the repository as text (the style sheets and the start pages of the two apps).</summary>
internal static class RepoFiles
{
    private static readonly string Root = FindRoot();

    public static string PathOf(params string[] relativePath) => Path.Combine([Root, .. relativePath]);

    public static string Read(params string[] relativePath) => File.ReadAllText(Path.Combine([Root, .. relativePath]));

    // Walks up from the test's folder until it finds the solution file.
    private static string FindRoot()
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
