namespace PhotoLibrary.Server.Tests.Logging;

/// <summary>Reads what a test server wrote to its log.</summary>
internal static class ServerLogFiles
{
    /// <summary>
    /// The text of all log files in the folder, oldest first. The server starts a new file at midnight, so a test that runs across
    /// midnight finds two files: what it looks for can be in either of them. Fails the test when there is no log file at all.
    /// </summary>
    public static async Task<string> ReadAllAsync(string logsFolder)
    {
        // The date is in the name (photolibrary-20261227.log), so the name order is the time order.
        var files = Directory.GetFiles(logsFolder, "photolibrary-*.log").Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(files);

        var text = "";
        foreach (var file in files)
        {
            // FileShare.ReadWrite: the server may still have the file open.
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            text += await reader.ReadToEndAsync();
        }

        return text;
    }
}
