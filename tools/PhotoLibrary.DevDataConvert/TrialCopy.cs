using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;

namespace PhotoLibrary.DevDataConvert;

/// <summary>
/// A trial run needs a copy of the dev library that is safe to change. This makes one inside the repo's git-ignored <c>.local</c>:
/// <c>.local\devdata-trial\.devdata</c> (the folder name is the same as the real one, so the tool's "only the .devdata of this
/// repository" rule works on it with <c>.local\devdata-trial</c> as the repository). The REAL <c>.devdata</c> is only read: the database
/// through SQLite's backup API, and a small sample of the original and thumbnail files (the tool never opens them for writing, so
/// copying the whole 4 GB would prove nothing more).
/// The copy is then migrated, like the dev server does at its next start. The real conversion never migrates.
/// </summary>
public static class TrialCopy
{
    public const int SampleFiles = 30;

    /// <summary>The repository that the trial pretends to be: <c>&lt;repo&gt;\.local\devdata-trial</c>.</summary>
    public static string TrialRootOf(string repoRoot) => Path.Combine(Path.GetFullPath(repoRoot), ".local", "devdata-trial");

    public static async Task MakeAsync(string repoRoot, TextWriter output, CancellationToken cancellationToken)
    {
        var real = new StorageLayout(Path.Combine(Path.GetFullPath(repoRoot), ".devdata"));
        if (!File.Exists(real.DatabaseFile))
        {
            throw new ConvertRefusedException($"There is no database at {real.DatabaseFile}.");
        }

        var trialRoot = TrialRootOf(repoRoot);
        var localRoot = Path.Combine(Path.GetFullPath(repoRoot), ".local") + Path.DirectorySeparatorChar;
        if (!trialRoot.StartsWith(localRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConvertRefusedException("The trial folder must be inside .local of this repository.");
        }

        if (Directory.Exists(trialRoot))
        {
            Directory.Delete(trialRoot, recursive: true); // our own folder from an earlier trial
        }

        var trial = new StorageLayout(Path.Combine(trialRoot, ".devdata"));
        Directory.CreateDirectory(trial.Data);

        await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = real.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        await using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = trial.DatabaseFile, Pooling = false }.ToString()))
        {
            await source.OpenAsync(cancellationToken);
            await destination.OpenAsync(cancellationToken);
            source.BackupDatabase(destination);
        }

        var copied = 0;
        foreach (var (from, to) in new[] { (real.Library, trial.Library), (real.Thumbs, trial.Thumbs) })
        {
            if (!Directory.Exists(from))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Take(SampleFiles * 2))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
                copied++;
            }
        }

        // The migration, as the dev server would do it at its next start (this is only the copy).
        var options = new DbContextOptionsBuilder<PhotoLibraryDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = trial.DatabaseFile, Pooling = false }.ToString()).Options;
        await using (var db = new PhotoLibraryDbContext(options))
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        SqliteConnection.ClearAllPools();
        output.WriteLine($"Trial copy made (database + {copied} sample files, migrated): {trial.Root}");
    }
}
