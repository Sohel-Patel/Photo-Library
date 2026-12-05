namespace PhotoLibrary.Core.Storage;

/// <summary>
/// Makes sure the storage root is ready: all folders exist and the app can write to them.
/// Safe to run on every start: folders that already exist are left alone.
/// </summary>
public static class StorageInitializer
{
    public static async Task EnsureCreatedAsync(StorageLayout layout, CancellationToken cancellationToken)
    {
        foreach (var folder in layout.RequiredFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new StorageInitializationException(
                    $"Cannot create the folder '{folder}' in the storage root '{layout.Root}'. {ex.Message}", ex);
            }
        }

        await CheckWritableAsync(layout, cancellationToken);
    }

    // Writes and deletes a small file. A folder can exist but still be read-only
    // (wrong permissions, full disk, read-only mount); this finds that at start-up.
    private static async Task CheckWritableAsync(StorageLayout layout, CancellationToken cancellationToken)
    {
        var probeFile = Path.Combine(layout.Data, $".write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(probeFile, "write test", cancellationToken);
            File.Delete(probeFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageInitializationException(
                $"The storage root '{layout.Root}' is not writable. {ex.Message}", ex);
        }
    }
}
