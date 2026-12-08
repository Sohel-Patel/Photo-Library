namespace PhotoLibrary.VisualChecks;

/// <summary>What the user asked for on the command line.</summary>
/// <param name="Server">The running server, for example http://localhost:5080/.</param>
/// <param name="CheckName">Which check to run, for example "2.1d".</param>
/// <param name="OutputFolder">Where the screenshots go.</param>
/// <param name="Device">The serial of the phone or emulator for the phone checks (--device, else PL_DEVICE); null = exactly one device must be connected.</param>
public sealed record VisualCheckOptions(Uri Server, string CheckName, string OutputFolder, string? Device = null)
{
    public const string Usage = """
        Opens the running server's pages in headless Chrome, checks what it sees, and saves screenshots.
        Start the server first (dotnet run --project src/PhotoLibrary.Server).

        Usage:
          PhotoLibrary.VisualChecks --server <url> --check <name> [--out <folder>] [--device <serial>]

        Options:
          --server <url>    Server address, for example http://localhost:5080
          --check <name>    The check to run (see the list below)
          --out <folder>    Screenshot folder (default: <Pictures>\PhotoLibrary-visual-checks\<check name>)
          --device <serial> The phone or emulator for the phone checks (see "adb devices"; also the variable PL_DEVICE).
                            Without it exactly one device must be connected: the check never guesses.

        The login comes from the environment variables PL_DEV_USER and PL_DEV_PASSWORD
        (on Windows also from your user variables). They are never printed. A check that runs
        against an empty server (marked "no login needed" below) does not need them.

        Exit codes: 0 = every step passed, 1 = a step failed,
                    2 = wrong arguments, login failed, or server or Chrome not reachable.
        """;

    /// <summary>Reads the arguments. If something is wrong, <paramref name="error"/> says what.</summary>
    /// <param name="knownChecks">The names of the checks that exist.</param>
    /// <param name="picturesFolder">The user's Pictures folder, for the default screenshot folder.</param>
    public static bool TryParse(
        string[] args,
        IReadOnlyCollection<string> knownChecks,
        string picturesFolder,
        out VisualCheckOptions? options,
        out string error,
        string? deviceFromEnvironment = null)
    {
        options = null;
        string? server = null, check = null, output = null, device = null;

        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (i + 1 >= args.Length)
            {
                error = $"'{name}' needs a value.";
                return false;
            }

            var value = args[++i];
            switch (name)
            {
                case "--server": server = value; break;
                case "--check": check = value; break;
                case "--out": output = value; break;
                case "--device": device = value; break;
                default:
                    error = $"Unknown argument '{name}'.";
                    return false;
            }
        }

        if (server is null || check is null)
        {
            error = "--server and --check are required.";
            return false;
        }

        if (!Uri.TryCreate(server, UriKind.Absolute, out var serverUri)
            || (serverUri.Scheme != Uri.UriSchemeHttp && serverUri.Scheme != Uri.UriSchemeHttps))
        {
            error = $"--server must be an address that starts with http:// or https://, but it is '{server}'.";
            return false;
        }

        if (!knownChecks.Contains(check, StringComparer.OrdinalIgnoreCase))
        {
            error = $"There is no check called '{check}'. Known checks: {string.Join(", ", knownChecks)}.";
            return false;
        }

        var checkName = knownChecks.First(known => string.Equals(known, check, StringComparison.OrdinalIgnoreCase));
        output ??= Path.Combine(picturesFolder, "PhotoLibrary-visual-checks", checkName);

        var serverText = serverUri.AbsoluteUri;
        options = new VisualCheckOptions(
            Server: serverText.EndsWith('/') ? serverUri : new Uri(serverText + "/"),
            CheckName: checkName,
            OutputFolder: Path.GetFullPath(output),
            Device: string.IsNullOrWhiteSpace(device) ? (string.IsNullOrWhiteSpace(deviceFromEnvironment) ? null : deviceFromEnvironment.Trim()) : device.Trim());
        error = "";
        return true;
    }
}
