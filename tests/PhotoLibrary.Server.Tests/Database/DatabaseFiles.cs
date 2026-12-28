using System.Text;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>Reads the raw bytes of a database, for tests that prove that a secret is not in there.</summary>
internal static class DatabaseFiles
{
    /// <summary>
    /// The text of <c>library.db</c> and the files SQLite keeps next to it (<c>-wal</c>, <c>-shm</c>), by file name.
    /// </summary>
    /// <remarks>
    /// The two extra files can disappear at any moment, also between listing and reading them: SQLite deletes them when the last
    /// connection closes. In the tests that happens at random, because <c>SqliteConnection.ClearAllPools()</c> closes the idle
    /// connections of ALL test servers in the process, and other tests call it when they end. Then everything is read again from the
    /// start, not only the missing file: what was in <c>-wal</c> has just been moved into <c>library.db</c>.
    /// </remarks>
    /// <param name="afterListing">For the test of this helper: runs after the files are listed and before they are read.</param>
    public static async Task<IReadOnlyDictionary<string, string>> ReadAllAsync(string dataFolder, Action? afterListing = null)
    {
        const int maxTries = 40;
        for (var attempt = 1; ; attempt++)
        {
            var paths = Directory.GetFiles(dataFolder, "library.db*"); // the whole list first, so a file that disappears is noticed
            afterListing?.Invoke();
            try
            {
                var texts = new Dictionary<string, string>();
                foreach (var path in paths)
                {
                    await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var memory = new MemoryStream();
                    await stream.CopyToAsync(memory);
                    texts[Path.GetFileName(path)] = Encoding.UTF8.GetString(memory.ToArray());
                }

                return texts;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < maxTries)
            {
                await Task.Delay(50); // gone, or being deleted right now
            }
        }
    }
}
