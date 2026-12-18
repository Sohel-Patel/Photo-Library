namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>Reads files of the repository (scripts, the installer, settings) as text, for the tests that check them.</summary>
internal static class RepoFiles
{
    public static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("PhotoLibrary.slnx not found");
    }

    public static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Root(), .. parts]));
}
