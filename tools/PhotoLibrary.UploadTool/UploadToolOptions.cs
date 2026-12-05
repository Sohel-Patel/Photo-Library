using System.Globalization;

namespace PhotoLibrary.UploadTool;

/// <summary>What the user asked for on the command line.</summary>
/// <param name="Server">The server address, for example http://192.168.1.20:5080/.</param>
/// <param name="UserName">Who to log in as.</param>
/// <param name="Folder">The folder with the photos and videos.</param>
/// <param name="Recursive">Also look in subfolders.</param>
/// <param name="DeviceName">How the tool shows up in the user's device list.</param>
/// <param name="ChunkSizeBytes">The size of one upload piece. After a network error only the current piece is sent again.</param>
/// <param name="CheckBatchSize">Hashes per assets/check request. Must not be more than the server's MaxHashesPerCheck.</param>
public sealed record UploadToolOptions(
    Uri Server,
    string UserName,
    string Folder,
    bool Recursive,
    string DeviceName,
    int ChunkSizeBytes,
    int CheckBatchSize)
{
    public const int DefaultChunkSizeMb = 8;
    public const int DefaultCheckBatchSize = 500;

    /// <summary>The longest device name the server accepts.</summary>
    private const int MaxDeviceNameLength = 100;

    public const string Usage = """
        Backs up the photos and videos in a folder to a PhotoLibrary server.
        Files the server already has are skipped, so you can run it again at any time.

        Usage:
          PhotoLibrary.UploadTool --server <url> --user <name> --folder <path> [options]

        Options:
          --server <url>        Server address, for example http://192.168.1.20:5080
          --user <name>         User name to log in with
          --folder <path>       Folder with the photos and videos
          --recursive           Also upload from subfolders
          --device <name>       Name in your device list (default: "Upload tool on <computer name>")
          --chunk-mb <number>   Size of one upload piece in MB (default: 8)
          --check-batch <n>     Hashes per check request (default: 500, at most the server's MaxHashesPerCheck)

        The password is asked for when the tool starts. For scripts, set the
        UPLOADTOOL_PASSWORD environment variable instead.

        Exit codes: 0 = everything is on the server, 1 = some files were not saved,
                    2 = wrong arguments, login failed or server not reachable, 3 = stopped with Ctrl+C.
        """;

    /// <summary>Reads the arguments. If something is wrong, <paramref name="error"/> says what.</summary>
    public static bool TryParse(string[] args, out UploadToolOptions? options, out string error)
    {
        options = null;
        string? server = null, user = null, folder = null, device = null;
        string? chunkMb = null, checkBatch = null;
        var recursive = false;

        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (name == "--recursive")
            {
                recursive = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"'{name}' needs a value.";
                return false;
            }

            var value = args[++i];
            switch (name)
            {
                case "--server": server = value; break;
                case "--user": user = value; break;
                case "--folder": folder = value; break;
                case "--device": device = value; break;
                case "--chunk-mb": chunkMb = value; break;
                case "--check-batch": checkBatch = value; break;
                default:
                    error = $"Unknown argument '{name}'.";
                    return false;
            }
        }

        if (server is null || user is null || folder is null)
        {
            error = "--server, --user and --folder are required.";
            return false;
        }

        if (!Uri.TryCreate(server, UriKind.Absolute, out var serverUri)
            || (serverUri.Scheme != Uri.UriSchemeHttp && serverUri.Scheme != Uri.UriSchemeHttps))
        {
            error = $"--server must be an address that starts with http:// or https://, but it is '{server}'.";
            return false;
        }

        if (!Directory.Exists(folder))
        {
            error = $"The folder '{folder}' does not exist.";
            return false;
        }

        if (!TryReadPositive(chunkMb, DefaultChunkSizeMb, max: 1024, out var chunkSizeMb))
        {
            error = $"--chunk-mb must be a whole number from 1 to 1024, but it is '{chunkMb}'.";
            return false;
        }

        if (!TryReadPositive(checkBatch, DefaultCheckBatchSize, max: 100_000, out var checkBatchSize))
        {
            error = $"--check-batch must be a whole number of 1 or more, but it is '{checkBatch}'.";
            return false;
        }

        device ??= $"Upload tool on {Environment.MachineName}";

        options = new UploadToolOptions(
            Server: WithEndingSlash(serverUri),
            UserName: user,
            Folder: Path.GetFullPath(folder),
            Recursive: recursive,
            DeviceName: device.Length > MaxDeviceNameLength ? device[..MaxDeviceNameLength] : device,
            ChunkSizeBytes: chunkSizeMb * 1024 * 1024,
            CheckBatchSize: checkBatchSize);
        error = "";
        return true;
    }

    private static bool TryReadPositive(string? text, int defaultValue, int max, out int value)
    {
        if (text is null)
        {
            value = defaultValue;
            return true;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= max;
    }

    /// <summary>"http://host:5080/photos" + "api/v1/..." only works when the address ends with "/".</summary>
    private static Uri WithEndingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
}
