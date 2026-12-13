namespace PhotoLibrary.Core.Tests;

/// <summary>A unique folder path under the system temp folder, deleted when the test ends.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public void Dispose() => DeleteWithRetries(Path);

    /// <summary>
    /// Deletes a test folder (or file). On Windows a file can stay "in use" for a moment after a test server stopped (a database file,
    /// a log file, the virus scanner), so a failed delete is tried again a few times. If it still fails the leftover is harmless
    /// (it is in the temp folder), so it must never fail a test that already passed.
    /// </summary>
    public static void DeleteWithRetries(string path, int tries = 20, int waitMilliseconds = 250)
    {
        for (var attempt = 1; attempt <= tries; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == tries)
                {
                    return;
                }

                Thread.Sleep(waitMilliseconds);
            }
        }
    }
}
