namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Everything the visual checks write lives inside the repository, in the git-ignored folder <c>.local</c> at the repository root
/// (owner's rule, 2026-12-20: nothing of this project outside <c>D:\Workspace\PhotoLibraryDev</c>):
/// <code>
/// .local\shots\&lt;check&gt;\                          screenshots and reports (the default of --out)
/// .local\check.lock                                  "only one check at a time" (see CheckLock)
/// .local\PhotoLibrary.VisualChecks\                  temp copies and new small libraries (StorageCopy), device-state (3.R)
/// .local\PhotoLibrary.VisualChecks\temp\             temp servers (TempServer), test pages, touch scripts, emulator.log
/// .local\gate3\storage                               the default storage folder of the Phase 3 gate server (PL_GATE_STORAGE)
/// </code>
/// The repository is the one this tool was BUILT in (never PL_CHECK_REPO_ROOT, which only names another checkout to build and start).
/// </summary>
public static class LocalFolders
{
    /// <summary>The name of the git-ignored data folder at the repository root.</summary>
    public const string FolderName = ".local";

    /// <summary>The name of the folder for the small temp things (temp servers, test pages, touch scripts, the emulator log).</summary>
    public const string TempFolderName = "temp";

    private static readonly Lazy<string> OwnRepoRoot = new(() => TempServer.FindRepoRoot(AppContext.BaseDirectory, otherCheckout: null));

    /// <summary>The root of the repository this tool was built in.</summary>
    /// <exception cref="VisualCheckException">The tool does not run from inside the repository.</exception>
    public static string RepoRoot => OwnRepoRoot.Value;

    /// <summary><c>&lt;repo&gt;\.local</c>.</summary>
    public static string Root => RootOf(RepoRoot);

    /// <summary><c>&lt;repo&gt;\.local\shots</c>: the screenshots and reports of every check.</summary>
    public static string Shots => ShotsOf(RepoRoot);

    /// <summary><c>&lt;repo&gt;\.local\check.lock</c>.</summary>
    public static string LockFile => Path.Combine(Root, "check.lock");

    /// <summary><c>&lt;check folder&gt;\temp</c>: temp servers, test pages, touch scripts and the emulator log.</summary>
    public static string Temp => Path.Combine(StorageCopy.DefaultParent, TempFolderName);

    /// <summary>The emulator's log (<c>--check emulator-start</c>, and 3.R's cold start).</summary>
    public static string EmulatorLog => Path.Combine(Temp, "emulator.log");

    /// <summary><c>&lt;repo&gt;\.local\gate3\storage</c>: the default storage folder of the Phase 3 gate server.</summary>
    public static string GateStorage => Path.Combine(Root, "gate3", "storage");

    /// <summary><c>&lt;repoRoot&gt;\.local</c>.</summary>
    public static string RootOf(string repoRoot) => Path.Combine(Path.GetFullPath(repoRoot), FolderName);

    /// <summary><c>&lt;repoRoot&gt;\.local\shots</c>.</summary>
    public static string ShotsOf(string repoRoot) => Path.Combine(RootOf(repoRoot), "shots");
}
