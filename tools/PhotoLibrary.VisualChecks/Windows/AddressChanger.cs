using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace PhotoLibrary.VisualChecks.Windows;

/// <summary>How this PC is on the home network, as <c>change-address.ps1</c> writes it.</summary>
/// <param name="Dhcp">"Enabled": the address comes from the router by itself.</param>
public sealed record AddressState(string Address, int Prefix, string Dhcp, string Gateway, string Dns);

/// <summary>The last note of the helper: before, after, how many of its firewall rules are left, and what went wrong.</summary>
public sealed record AddressReport(AddressState? Before, AddressState? After, int Rules, string Problems)
{
    /// <summary>What is not as it was before, in plain words. Empty: the PC is clean.</summary>
    public IReadOnlyList<string> NotPutBack()
    {
        var problems = new List<string>();
        if (Before is null || After is null)
        {
            problems.Add("the address could not be read");
        }
        else if (Before != After)
        {
            problems.Add($"before: {Before}; after: {After}");
        }

        if (Rules != 0)
        {
            problems.Add("the test's firewall rule is still there");
        }

        if (!string.IsNullOrEmpty(Problems))
        {
            problems.Add(Problems);
        }

        return problems;
    }
}

/// <summary>
/// Check 4.9 Part B: gives this PC another address on the home network and puts it back (hand test 1 of task 4.9, done by a program). The work is done by
/// <c>change-address.ps1</c>, started ONCE as Administrator (the owner clicks Yes). This class only tells it when. The script puts everything back by itself
/// when this program ends in any way.
/// </summary>
public sealed class AddressChanger : IAsyncDisposable
{
    public const string RuleName = "PhotoLibrary check 4.9 discovery";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly CheckRun _run;
    private readonly string _folder;
    private readonly Process _process;
    private readonly InstalledServer? _installed;

    private AddressChanger(CheckRun run, string folder, Process process, string testAddress, InstalledServer? installed)
    {
        _installed = installed;
        _run = run;
        _folder = folder;
        _process = process;
        TestAddress = testAddress;
    }

    /// <summary>The other address (free at the start of the check).</summary>
    public string TestAddress { get; }

    /// <summary>The arguments for <c>powershell.exe</c>. Every value is made by the check itself.</summary>
    public static string BuildArguments(string script, int interfaceIndex, string testAddress, string serverProgram, string folder, int processId, bool nextToInstalledServer = false) =>
        string.Create(CultureInfo.InvariantCulture,
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -InterfaceIndex {interfaceIndex} -TestAddress {testAddress} -ServerProgram \"{serverProgram}\" -Folder \"{folder}\" -CheckProcessId {processId}{(nextToInstalledServer ? " -NextToInstalledServer" : "")}");

    /// <summary>The addresses worth trying, from the top of the /24 network down: routers usually give out the low ones first.</summary>
    public static IEnumerable<string> Candidates(string ownAddress)
    {
        var network = ownAddress[..(ownAddress.LastIndexOf('.') + 1)];
        return Enumerable.Range(0, 40).Select(i => network + (245 - i).ToString(CultureInfo.InvariantCulture)).Where(address => address != ownAddress);
    }

    /// <summary>True when "arp -a" knows a device at the address (also one that does not answer a ping).</summary>
    public static bool IsKnownNeighbour(string arpOutput, string address) =>
        arpOutput.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Any(words => words.Length >= 2 && words[0] == address);

    /// <summary>Starts the helper: Windows asks for Administrator once. It makes the firewall rule; the address is not changed yet.</summary>
    /// <exception cref="VisualCheckException">The answer was No, or this PC's network does not fit.</exception>
    public static async Task<AddressChanger> StartAsync(CheckRun run, string repoRoot, string ownAddress, CancellationToken cancellationToken)
    {
        // Next to an installed server only with the owner's one-run switch. That server keeps running; it is compared at the end.
        InstalledServer? installed = null;
        if (OperatingSystem.IsWindows() && WindowsMachine.ServiceExists() && InstalledServerKeeper.IsAllowedNow())
        {
            installed = await InstalledServer.ReadAsync(withLibraryFiles: false, TimeSpan.FromSeconds(15), cancellationToken);
            run.Note($"{InstalledServerKeeper.SwitchVariable} is today's date: the check runs next to the installed server (version {installed.Version}, port {installed.Port}), which keeps running");
        }

        var index = InterfaceOf(ownAddress);
        var testAddress = await FindFreeAddressAsync(ownAddress, cancellationToken);
        var folder = Path.Combine(LocalFolders.Temp, "4.9-address-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var script = Path.Combine(LocalFolders.RepoRoot, "tools", "PhotoLibrary.VisualChecks", "Windows", "change-address.ps1");
        var server = Path.Combine(repoRoot, "src", "PhotoLibrary.Server", "bin", "Debug", "net10.0", "PhotoLibrary.Server.exe");
        run.Note($"Administrator is needed ONCE now: a firewall rule for the check's server, and later this PC's address {ownAddress} becomes {testAddress} for a few minutes. Click Yes.");
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo("powershell.exe", BuildArguments(script, index, testAddress, server, folder, Environment.ProcessId, installed is not null))
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            }) ?? throw new VisualCheckException("The address helper did not start.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Directory.Delete(folder, recursive: true);
            throw new VisualCheckException("The Administrator question was answered No (or closed): nothing was changed.");
        }

        var changer = new AddressChanger(run, folder, process, testAddress, installed);
        try
        {
            await changer.WaitAsync("ready", TimeSpan.FromSeconds(60), cancellationToken);
            return changer;
        }
        catch
        {
            await changer.DisposeAsync();
            throw;
        }
    }

    /// <summary>This PC gets the other address now.</summary>
    public async Task ChangeAsync(CancellationToken cancellationToken)
    {
        Say("change");
        await WaitAsync("changed", TimeSpan.FromSeconds(60), cancellationToken);
    }

    /// <summary>The address comes from the router again. Gives the address this PC has now.</summary>
    public async Task<string> PutBackAsync(CancellationToken cancellationToken)
    {
        Say("back");
        var now = JsonSerializer.Deserialize<AddressState>(await WaitAsync("restored", TimeSpan.FromSeconds(100), cancellationToken), Json);
        return now?.Address ?? throw new VisualCheckException("This PC has no address from the router yet.");
    }

    /// <summary>Everything is put back (also after a failure), and the check says so.</summary>
    public async ValueTask DisposeAsync()
    {
        Say("back");
        Say("end");
        using (_process)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await _process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                _run.Check(false, "The address helper did not end in 3 minutes: look at this PC's IP settings (they must be \"Automatic (DHCP)\")");
                return;
            }
        }

        var done = Path.Combine(_folder, "done");
        var report = File.Exists(done) ? JsonSerializer.Deserialize<AddressReport>(await File.ReadAllTextAsync(done), Json) : null;
        var problems = report?.NotPutBack() ?? ["the helper left no report"];
        _run.Check(problems.Count == 0, problems.Count == 0
            ? $"This PC is as before: address {report!.After!.Address} from the router (DHCP), the same router and DNS, the test's firewall rule is gone"
            : $"This PC is NOT as before: {string.Join("; ", problems)}");
        Directory.Delete(_folder, recursive: true);
        await CompareInstalledServerAsync();
    }

    /// <summary>The installed server was only a neighbour: version, config, service and firewall rules must be exactly as before.</summary>
    private async Task CompareInstalledServerAsync()
    {
        if (_installed is null || !OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var now = await InstalledServer.ReadAsync(withLibraryFiles: false, TimeSpan.FromSeconds(60), CancellationToken.None);
            var differences = InstalledServer.Differences(_installed, now);
            _run.Check(differences.Count == 0, $"The installed server is as before and answers (version {now.Version}, port {now.Port}){(differences.Count == 0 ? "" : ": " + string.Join("; ", differences))}");
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or UnauthorizedAccessException)
        {
            _run.Check(false, "The installed server is as before and answers: " + ex.Message);
        }
    }

    private void Say(string name) => File.WriteAllText(Path.Combine(_folder, name), "");

    private async Task<string> WaitAsync(string name, TimeSpan limit, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < limit)
        {
            if (File.Exists(Path.Combine(_folder, name)))
            {
                return await File.ReadAllTextAsync(Path.Combine(_folder, name), cancellationToken);
            }

            if (File.Exists(Path.Combine(_folder, "error")))
            {
                throw new VisualCheckException("The address helper stopped: " + await File.ReadAllTextAsync(Path.Combine(_folder, "error"), cancellationToken));
            }

            await Task.Delay(200, cancellationToken);
        }

        throw new VisualCheckException($"The address helper did not say \"{name}\" within {limit.TotalSeconds:0} s.");
    }

    private static int InterfaceOf(string ownAddress) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Select(adapter => adapter.GetIPProperties())
            .FirstOrDefault(properties => properties.UnicastAddresses.Any(unicast => unicast.Address.ToString() == ownAddress))
            ?.GetIPv4Properties().Index
        ?? throw new VisualCheckException($"No network adapter has the address {ownAddress}.");

    private static async Task<string> FindFreeAddressAsync(string ownAddress, CancellationToken cancellationToken)
    {
        foreach (var candidate in Candidates(ownAddress))
        {
            using var ping = new Ping();
            var answers = false;
            for (var i = 0; i < 2 && !answers; i++)
            {
                answers = (await ping.SendPingAsync(IPAddress.Parse(candidate), TimeSpan.FromMilliseconds(700), cancellationToken: cancellationToken)).Status == IPStatus.Success;
            }

            if (!answers && !IsKnownNeighbour(await ArpAsync(cancellationToken), candidate))
            {
                return candidate;
            }
        }

        throw new VisualCheckException("No free address was found on the home network.");
    }

    private static async Task<string> ArpAsync(CancellationToken cancellationToken)
    {
        using var arp = Process.Start(new ProcessStartInfo("arp.exe", "-a") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })
            ?? throw new VisualCheckException("Cannot start arp.exe.");
        var text = await arp.StandardOutput.ReadToEndAsync(cancellationToken);
        await arp.WaitForExitAsync(cancellationToken);
        return text;
    }
}
