using System.Net.Http.Json;
using System.Text.Json.Nodes;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part B, task 5.4h: encrypted connections of the INSTALLED service. B10d the certificate has the server's key, under the service's own account;
/// B15 an update from 0.5.0 opens the second port and changes nothing in the config; B16 a library copied like the README says keeps its key.
/// </summary>
public sealed partial class InstalledServiceCheck
{
    /// <summary>The port for encrypted connections of the test installation.</summary>
    public const int HttpsPort = 5093;

    /// <summary>The port of a config file that names none: the server's default. Used only by B15 and B16.</summary>
    public const int DefaultHttpsPort = 5443;

    /// <summary>The last released version without encrypted connections.</summary>
    public const string VersionBeforeHttps = "0.5.0";

    /// <summary>The end of the README's command for the key file (part 9): the file, and how it is copied.</summary>
    public static readonly IReadOnlyList<string> KeyCopyArguments = ["server-identity.key", "/B", "/COPY:DATSO"];

    /// <summary>The key files Windows keeps for the service account, in its own profile.</summary>
    public static IReadOnlyList<string> KeyCopies(string profileFolder)
    {
        var folder = Path.Combine(profileFolder, "AppData", "Roaming", "Microsoft", "Crypto", "Keys");
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private sealed partial class PartB
    {
        private byte[] _key = [];
        private IReadOnlyList<string> _keyFilesBefore = [];

        /// <summary>How many key files are there now that were not there before the first install of this run.</summary>
        private int NewKeyCopies() => KeyCopies(InstalledNames.ProfileFolder).Except(_keyFilesBefore, StringComparer.OrdinalIgnoreCase).Count();

        private void CheckKeyCopies(string step, int expected, string when)
        {
            var found = NewKeyCopies();
            run.Check(found == expected, $"{step} Windows keeps {expected} copy of the server key for the service account {when} (found {found})");
        }

        /// <summary>B10d: HTTPS works under NT SERVICE\PhotoLibrary, and the key is the one a phone gets from the server.</summary>
        private async Task HttpsStepAsync()
        {
            using var member = await MemberAsync();
            _key = await ServerKeyAsync(member.Http);
            await CheckHttpsAsync("B10d", HttpsPort, _key);
            CheckKeyCopies("B10d", 1, "while it runs");
            await PlainFromTheNetworkAsync();

            await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancellationToken);
            await WaitForStateAsync(ServiceStatus.Stopped, TimeSpan.FromSeconds(30));
            CheckKeyCopies("B10d", 0, "after a clean stop");
            await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], cancellationToken);
            run.Check(await WaitForInfoAsync(TimeSpan.FromSeconds(60)) is not null, "B10d the service answers again");
            CheckKeyCopies("B10d", 1, "after it started again");
            run.Check(!LibraryLog().Any(line => line.Contains(" ERR]", StringComparison.Ordinal)), "B10d the service's log has no error line");
        }

        /// <summary>The installed (Release) server itself refuses a login over plain HTTP that comes from the network address of this PC.</summary>
        private async Task PlainFromTheNetworkAsync()
        {
            var address = MdnsListener.OwnIPv4Addresses().FirstOrDefault();
            if (address is null)
            {
                run.Check(false, "B10d this PC has an address on the home network");
                return;
            }

            using var http = new HttpClient { BaseAddress = new Uri($"http://{address}:{Port}/"), Timeout = TimeSpan.FromSeconds(15) };
            using var login = await http.PostAsJsonAsync("api/v1/auth/login",
                new LoginRequest { UserName = AdminUser, Password = AdminPassword, DeviceName = "Check 4.1" }, cancellationToken);
            run.Check(login.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable,
                $"B10d a login over plain HTTP from the network address {address} is refused with 503 (got {(int)login.StatusCode})");
        }

        private async Task<byte[]> ServerKeyAsync(HttpClient memberHttp) =>
            (await memberHttp.GetFromJsonAsync<ServerKeyResponse>("api/v1/server/key", cancellationToken))?.PublicKey
            ?? throw new VisualCheckException("the server did not give its public key");

        private async Task CheckHttpsAsync(string step, int port, byte[] key)
        {
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(60));
            run.Check(info?.HttpsPort == port, $"{step} server/info names the port for encrypted connections {port} (got {info?.HttpsPort?.ToString() ?? "none"})");
            byte[] shown = [];
            using var client = new HttpClient(new HttpClientHandler
            {
                // Only this check: the certificate is self-signed, and what counts is its key, which is compared below.
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                {
                    shown = certificate!.PublicKey.ExportSubjectPublicKeyInfo();
                    return true;
                },
            })
            { Timeout = TimeSpan.FromSeconds(15) };
            var answers = false;
            try
            {
                using var answer = await client.GetAsync($"https://127.0.0.1:{port}/api/v1/server/info", cancellationToken);
                answers = answer.IsSuccessStatusCode;
            }
            catch (HttpRequestException ex)
            {
                run.Note(ex.Message);
            }

            run.Check(answers && key.Length > 0 && shown.SequenceEqual(key), $"{step} HTTPS on port {port} answers, and its certificate has the server's key");
        }

        /// <summary>B15: a real 0.5.0 with its own library and one photo, then the new installer over it.</summary>
        private async Task UpdateFromBeforeHttpsAsync()
        {
            var old = InstalledServerKeeper.FindInstaller(LocalFolders.Root, VersionBeforeHttps);
            if (old is null)
            {
                run.Check(false, $"B15 the published installer of {VersionBeforeHttps} is in .local\\release-{VersionBeforeHttps} with its SHA256SUMS.txt (download both from GitHub)");
                return;
            }

            // The config that 0.5.0 itself writes: a port and a library folder, and not a word about HTTPS.
            var oldLibrary = Path.Combine(Path.GetDirectoryName(library)!, "library-" + VersionBeforeHttps);
            Directory.CreateDirectory(oldLibrary);
            await File.WriteAllTextAsync(InstalledNames.ConfigFile, new JsonObject { ["Port"] = Port, ["StorageRoot"] = oldLibrary }.ToJsonString(), cancellationToken);
            var code = await InstalledProgram.InstallAsync(old, Path.Combine(tempFolder, "install-old.log"), [], cancellationToken);
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(90));
            run.Check(code == 0 && info is { StorageReady: true } && info.Version == VersionBeforeHttps && info.HttpsPort is null,
                $"B15 the real {VersionBeforeHttps} is installed and answers, without encrypted connections (exit code {code}, version {info?.Version ?? "none"})");
            var rules = WindowsMachine.ReadFirewallRules();
            run.Check(rules.Count == 1 && rules[0].IsPrivateOnlyRuleFor(Port, InstalledNames.ProgramExe), $"B15 {VersionBeforeHttps} has one port in its firewall rule ({string.Join(" | ", rules)})");

            using (var http = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(60) })
            {
                await CheckAccounts.SetUpAsync(http, _member, ServerName, cancellationToken);
            }

            byte[] key;
            using (var member = await MemberAsync())
            {
                key = await ServerKeyAsync(member.Http);
                await UploadAsync(member.Http, await ClipAsync("update-photo.jpg", "mjpeg", "mjpeg", 640, 480));
                await WaitForItemsAsync(member.Api, all => all.Count == 1 && all[0].ThumbStatus == "Ready");
            }

            var config = await File.ReadAllBytesAsync(InstalledNames.ConfigFile, cancellationToken); // the server added its library id at the first start
            var originals = Fingerprints(Path.Combine(oldLibrary, "library"));
            var (newCode, log) = await RunInstallerAsync("update-from-old");
            run.Check(newCode == 0 && !log.Contains("some steps did not work", StringComparison.Ordinal), $"B15 the new installer over {VersionBeforeHttps}: exit code 0 (got {newCode})");
            var after = await WaitForInfoAsync(TimeSpan.FromSeconds(90));
            run.Check(after?.Version == version && after.ServerId == info?.ServerId, $"B15 version {version} runs with the same library (got {after?.Version ?? "none"})");
            var configNow = await File.ReadAllBytesAsync(InstalledNames.ConfigFile, cancellationToken);
            run.Check(config.SequenceEqual(configNow), "B15 the config file is exactly the same, byte for byte");
            CheckFirewall("B15", DefaultHttpsPort);
            await CheckHttpsAsync("B15", DefaultHttpsPort, key);
            run.Check(NewKeyCopies() <= 1, $"B15 after the update Windows keeps at most one copy of the server key (found {NewKeyCopies()})");
            run.Check(originals.Count == 1 && GoneOrChanged(originals, Fingerprints(Path.Combine(oldLibrary, "library"))).Count == 0, "B15 the photo is still there, byte for byte");

            await CopiedLibraryAsync(oldLibrary, after?.ServerId, key);
        }

        /// <summary>B16: README, part 9. The library in a new folder, the key file with the README's robocopy line.</summary>
        private async Task CopiedLibraryAsync(string from, Guid? serverId, byte[] key)
        {
            var to = from + "-copy";
            await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancellationToken);
            var status = await WaitForStateAsync(ServiceStatus.Stopped, TimeSpan.FromSeconds(30));
            run.Check(status.State == ServiceStatus.Stopped, $"B16 the service is stopped ({status})");

            // robocopy: an exit code below 8 means "copied".
            var (all, _) = await WindowsMachine.RunAsync("robocopy.exe", [from, to, "/E", "/XF", KeyCopyArguments[0]], cancellationToken);
            var (one, output) = await WindowsMachine.RunAsync("robocopy.exe", [Path.Combine(from, "data"), Path.Combine(to, "data"), .. KeyCopyArguments], cancellationToken);
            var copy = Path.Combine(to, "data", KeyCopyArguments[0]);
            run.Check(all < 8 && one < 8 && File.Exists(copy), $"B16 the library and its key file are copied (robocopy {all} and {one})");
            if (one >= 8)
            {
                run.Note(output.Trim());
            }

            run.Check(!CanRead(copy), "B16 the copied key file is still closed, even for this Administrator check");

            var config = JsonNode.Parse(await File.ReadAllTextAsync(InstalledNames.ConfigFile, cancellationToken))!;
            config["StorageRoot"] = to;
            await File.WriteAllTextAsync(InstalledNames.ConfigFile, config.ToJsonString(), cancellationToken);
            await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], cancellationToken);
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(90));
            run.Check(info is { StorageReady: true } && info.ServerId == serverId, "B16 the server runs on the copied library (the same server id)");
            await CheckHttpsAsync("B16", DefaultHttpsPort, key);
        }
    }
}
