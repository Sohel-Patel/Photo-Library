using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PhotoLibrary.VisualChecks.Windows;

/// <summary>
/// The names the installer uses (deploy/windows/PhotoLibrary.iss). Check 4.1 Part B looks for exactly these things on the PC.
/// </summary>
public static class InstalledNames
{
    public const string ServiceName = "PhotoLibrary";
    public const string ServiceAccount = @"NT SERVICE\PhotoLibrary";
    public const string EventSource = "PhotoLibrary";
    public const string FirewallRule = "PhotoLibrary";
    public const string ExeName = "PhotoLibrary.Server.exe";

    /// <summary>The second firewall rule (task 4.9c): phones ask "where is the server?" on UDP 5353.</summary>
    public const string DiscoveryRule = "PhotoLibrary discovery";

    /// <summary>The Windows task the uninstaller leaves only when the service's profile can go no sooner than the next restart.</summary>
    public const string ProfileTask = "PhotoLibrary profile clean-up";

    /// <summary>The installer's AppId with Inno Setup's "_is1": the key of the "Installed apps" entry.</summary>
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6DD7BCDC-E4F0-4C87-89BC-47AE647EA04F}_is1";

    public const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;

    public const string EventSourceKey = @"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + EventSource;

    public static string ProgramFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PhotoLibrary");

    /// <summary>The small Windows profile of the service account. Windows makes it at the service's first start; the uninstaller removes it.</summary>
    public static string ProfileFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ServiceProfiles", ServiceName);

    public static string ProgramExe => Path.Combine(ProgramFolder, ExeName);

    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PhotoLibrary");

    public static string ConfigFile => Path.Combine(DataFolder, "config.json");

    /// <summary>
    /// The folder name of the family's real library on the family-server PC (CLAUDE.md protection rules). It is looked for at the root of
    /// every drive, so no drive letter is fixed. Only its existence is ever asked.
    /// </summary>
    public const string HomeLibraryFolderName = "PhotoLibraryHome";

    /// <summary>True when one of the drive roots holds the family's library folder.</summary>
    public static bool HomeLibraryExistsIn(IEnumerable<string> driveRoots) =>
        driveRoots.Any(root => Directory.Exists(Path.Combine(root, HomeLibraryFolderName)));

    /// <summary>The port of the family's real service on the owner's PC.</summary>
    public const int HomePort = 5090;
}

/// <summary>The recovery settings of a service ("restart after 5 s", ...), as Windows keeps them in the registry value FailureActions.</summary>
/// <param name="ResetSeconds">After this many seconds without a failure, the count starts at 0 again.</param>
/// <param name="Actions">One entry per failure (the last one is used for all later failures): type 1 = restart, and the wait.</param>
public sealed record FailureActions(int ResetSeconds, IReadOnlyList<(int Type, int DelayMs)> Actions)
{
    public const int RestartAction = 1;

    /// <summary>
    /// Reads the value: a 20-byte head (reset period, two unused text pointers, the number of actions, one pointer), then 8 bytes per
    /// action (type, delay in ms), all little-endian 32-bit numbers. Null when the bytes do not fit that shape.
    /// </summary>
    public static FailureActions? Parse(byte[]? data)
    {
        if (data is null || data.Length < 20)
        {
            return null;
        }

        var reset = BitConverter.ToInt32(data, 0);
        var count = BitConverter.ToInt32(data, 12);
        if (count < 0 || data.Length < 20 + (count * 8))
        {
            return null;
        }

        var actions = new List<(int, int)>();
        for (var i = 0; i < count; i++)
        {
            actions.Add((BitConverter.ToInt32(data, 20 + (i * 8)), BitConverter.ToInt32(data, 24 + (i * 8))));
        }

        return new FailureActions(reset, actions);
    }

    public override string ToString() =>
        $"reset after {ResetSeconds} s; " + string.Join(", ", Actions.Select(action =>
            (action.Type == RestartAction ? "restart" : $"action {action.Type}") + $" after {action.DelayMs / 1000.0:0.#} s"));
}

/// <summary>What <c>sc queryex</c> says about a service. The labels (STATE, WIN32_EXIT_CODE, PID) are the same in every Windows language.</summary>
/// <param name="Exists">False when sc answered "does not exist" (error 1060).</param>
/// <param name="State">1 stopped, 2 start pending, 3 stop pending, 4 running; -1 unknown.</param>
public sealed record ServiceStatus(bool Exists, int State, int ExitCode, int ProcessId)
{
    public const int Stopped = 1;
    public const int Running = 4;

    public static ServiceStatus Missing { get; } = new(false, -1, -1, 0);

    /// <summary>Reads the output of <c>sc queryex &lt;name&gt;</c>.</summary>
    public static ServiceStatus Parse(string output)
    {
        static int Number(string text, string label)
        {
            var match = Regex.Match(text, @"^\s*" + label + @"\s*:\s*(\d+)", RegexOptions.Multiline);
            return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        }

        return new ServiceStatus(true, Number(output, "STATE"), Number(output, "WIN32_EXIT_CODE"), Math.Max(0, Number(output, "PID")));
    }

    public override string ToString() =>
        !Exists ? "no such service" : $"state {State} ({(State == Running ? "running" : State == Stopped ? "stopped" : "changing")}), exit code {ExitCode}, process {ProcessId}";
}

/// <summary>One firewall rule as <c>Get-NetFirewallRule</c> shows it.</summary>
public sealed record FirewallRule(string Enabled, string Direction, string Action, string Profile, string Protocol, string LocalPort, string Program, string RemoteAddress = "")
{
    /// <summary>Reads the JSON that <see cref="WindowsMachine.BuildFirewallRulesScript"/> prints (an array, maybe empty).</summary>
    public static IReadOnlyList<FirewallRule> ParseList(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToList() : [document.RootElement];
        return items.Select(item => new FirewallRule(
            Text(item, "Enabled"), Text(item, "Direction"), Text(item, "Action"), Text(item, "Profile"),
            Text(item, "Protocol"), Text(item, "LocalPort"), Text(item, "Program"), Text(item, "RemoteAddress"))).ToList();
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";

    /// <summary>The rule the installer must make: on, inbound, allow, Private ONLY, TCP, exactly the port (and the port for HTTPS), the installed program.</summary>
    public bool IsPrivateOnlyRuleFor(int port, string program, int? httpsPort = null) =>
        Enabled == "True" && Direction == "Inbound" && Action == "Allow" && Profile == "Private" && Protocol == "TCP"
        && LocalPort.Split(',').Order(StringComparer.Ordinal).SequenceEqual(
            new[] { port, httpsPort }.OfType<int>().Select(number => number.ToString(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal))
        && string.Equals(Path.GetFullPath(Program), Path.GetFullPath(program), StringComparison.OrdinalIgnoreCase);

    /// <summary>The rule for finding the server: on, inbound, allow, Private ONLY, UDP 5353, the installed program, and only from the LOCAL SUBNET.</summary>
    public bool IsDiscoveryRuleFor(string program) =>
        Enabled == "True" && Direction == "Inbound" && Action == "Allow" && Profile == "Private" && Protocol == "UDP" && LocalPort == "5353"
        && RemoteAddress is "LocalSubnet" or "LocalSubnet4" // Windows' two names for it (4: IPv4 only)
        && string.Equals(Path.GetFullPath(Program), Path.GetFullPath(program), StringComparison.OrdinalIgnoreCase);

    public override string ToString() =>
        $"enabled {Enabled}, {Direction}, {Action}, profile {Profile}, {Protocol} port {LocalPort}, from {(RemoteAddress.Length == 0 ? "?" : RemoteAddress)}, program {Program}";
}

/// <summary>
/// Everything of PhotoLibrary that can be on this PC outside the repository: read before check 4.1 Part B and after it, and the two
/// must be the same (the check puts back what it changed).
/// </summary>
public sealed record MachineState(
    bool ServiceExists,
    bool ProgramFolderExists,
    int FirewallRules,
    bool EventSourceExists,
    bool DataFolderExists,
    bool ConfigFileExists,
    bool UninstallEntryExists,
    bool PortAnswers,
    bool HomeLibraryExists = false,
    bool HomePortAnswers = false,
    int DiscoveryRules = 0)
{
    /// <summary>The lines that differ between two states, in plain words. Empty when they are the same.</summary>
    public static IReadOnlyList<string> Differences(MachineState before, MachineState after)
    {
        var lines = new List<string>();
        void Compare<T>(string what, T was, T now)
        {
            if (!EqualityComparer<T>.Default.Equals(was, now))
            {
                lines.Add($"{what}: before {was}, now {now}");
            }
        }

        Compare("service PhotoLibrary exists", before.ServiceExists, after.ServiceExists);
        Compare("program folder exists", before.ProgramFolderExists, after.ProgramFolderExists);
        Compare("firewall rules named PhotoLibrary", before.FirewallRules, after.FirewallRules);
        Compare("firewall rules named PhotoLibrary discovery", before.DiscoveryRules, after.DiscoveryRules);
        Compare("Event Log source PhotoLibrary exists", before.EventSourceExists, after.EventSourceExists);
        Compare(@"%ProgramData%\PhotoLibrary exists", before.DataFolderExists, after.DataFolderExists);
        Compare("config.json exists", before.ConfigFileExists, after.ConfigFileExists);
        Compare("\"Installed apps\" entry exists", before.UninstallEntryExists, after.UninstallEntryExists);
        Compare("something answers on the check's port", before.PortAnswers, after.PortAnswers);
        return lines;
    }

    /// <summary>
    /// Why Part B must not start on this PC, or empty when it may. It never works next to a real installation: that one has the same
    /// service, rule and config file, and the check would change or remove them.
    /// </summary>
    /// <param name="installedServerIsAside">
    /// True only while <see cref="InstalledServerKeeper"/> has put the installed server aside: then its library folder may be on this PC (the check
    /// never touches it). Every other reason still counts: anything that is left of the installation stops the check.
    /// </param>
    public IReadOnlyList<string> ReasonsNotToStart(int port, bool installedServerIsAside = false)
    {
        var reasons = new List<string>();
        if (ServiceExists)
        {
            reasons.Add("a Windows service named PhotoLibrary already exists (a real installation?)");
        }

        if (ProgramFolderExists)
        {
            reasons.Add($"the folder {InstalledNames.ProgramFolder} already exists");
        }

        if (UninstallEntryExists)
        {
            reasons.Add("PhotoLibrary is already in \"Installed apps\"");
        }

        if (FirewallRules > 0 || DiscoveryRules > 0)
        {
            reasons.Add("a firewall rule named PhotoLibrary already exists");
        }

        if (ConfigFileExists)
        {
            reasons.Add($"{InstalledNames.ConfigFile} already exists (the check would change it)");
        }

        if (HomeLibraryExists && !installedServerIsAside)
        {
            reasons.Add($"a folder {InstalledNames.HomeLibraryFolderName} exists at the root of a drive: this is the family's real server");
        }

        if (HomePortAnswers)
        {
            reasons.Add($"something answers on port {InstalledNames.HomePort}, the port of the family's real service");
        }

        if (PortAnswers)
        {
            reasons.Add($"something already answers on port {port}");
        }

        return reasons;
    }
}

/// <summary>Reads (and for the clean-up, changes) the Windows side of an installed PhotoLibrary. Most of it needs Administrator.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsMachine
{
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static MachineState ReadState(int port) => new(
        ServiceExists: ServiceExists(),
        ProgramFolderExists: Directory.Exists(InstalledNames.ProgramFolder),
        FirewallRules: ReadFirewallRules().Count,
        EventSourceExists: EventSourceExists(),
        DataFolderExists: Directory.Exists(InstalledNames.DataFolder),
        ConfigFileExists: File.Exists(InstalledNames.ConfigFile),
        UninstallEntryExists: UninstallEntryExists(),
        PortAnswers: PortAnswers(port),
        HomeLibraryExists: InstalledNames.HomeLibraryExistsIn(DriveInfo.GetDrives().Select(drive => drive.Name)),
        HomePortAnswers: PortAnswers(InstalledNames.HomePort),
        DiscoveryRules: ReadFirewallRules(InstalledNames.DiscoveryRule).Count);

    /// <summary>True when Windows still has the service account's profile: its registry entry or its folder.</summary>
    public static bool ServiceProfileExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{ServiceSid(InstalledNames.ServiceName).Value}");
        return key is not null || Directory.Exists(InstalledNames.ProfileFolder);
    }

    /// <summary>True when the uninstaller left the task that removes the profile at the next restart.</summary>
    public static async Task<bool> ProfileTaskExistsAsync(CancellationToken cancellationToken) =>
        (await RunAsync("schtasks.exe", ["/Query", "/TN", InstalledNames.ProfileTask], cancellationToken)).ExitCode == 0;

    public static bool ServiceExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(InstalledNames.ServiceKey);
        return key is not null;
    }

    public static bool EventSourceExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(InstalledNames.EventSourceKey);
        return key is not null;
    }

    public static bool UninstallEntryExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(InstalledNames.UninstallKey);
        return key is not null;
    }

    public static bool PortAnswers(int port)
    {
        using var tcp = new TcpClient();
        try
        {
            return tcp.ConnectAsync("localhost", port).Wait(TimeSpan.FromSeconds(2)) && tcp.Connected;
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    /// <summary>The service settings the installer writes, straight from the registry (the same on every Windows language).</summary>
    public sealed record ServiceSettings(int StartType, bool DelayedAutoStart, string Account, string ImagePath, int SidType, bool FailureFlag, FailureActions? Recovery);

    public static ServiceSettings? ReadServiceSettings()
    {
        using var key = Registry.LocalMachine.OpenSubKey(InstalledNames.ServiceKey);
        if (key is null)
        {
            return null;
        }

        static int Int(RegistryKey key, string name) => key.GetValue(name) is int value ? value : -1;
        return new ServiceSettings(
            StartType: Int(key, "Start"),
            DelayedAutoStart: Int(key, "DelayedAutostart") == 1,
            Account: key.GetValue("ObjectName") as string ?? "",
            ImagePath: key.GetValue("ImagePath", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "",
            SidType: Int(key, "ServiceSidType"),
            FailureFlag: Int(key, "FailureActionsOnNonCrashFailures") == 1,
            Recovery: FailureActions.Parse(key.GetValue("FailureActions") as byte[]));
    }

    public static async Task<ServiceStatus> QueryServiceAsync(CancellationToken cancellationToken)
    {
        var (code, output) = await RunAsync("sc.exe", ["queryex", InstalledNames.ServiceName], cancellationToken);
        return code == 1060 ? ServiceStatus.Missing : ServiceStatus.Parse(output);
    }

    /// <summary>The PowerShell lines that print the firewall rules with exactly this name as a JSON array.</summary>
    public static string BuildFirewallRulesScript(string ruleName) =>
        "$rules = @(Get-NetFirewallRule -DisplayName '" + ruleName + "' -ErrorAction SilentlyContinue | ForEach-Object { "
        + "$port = $_ | Get-NetFirewallPortFilter; $app = $_ | Get-NetFirewallApplicationFilter; $from = $_ | Get-NetFirewallAddressFilter; "
        + "[pscustomobject]@{ Enabled = [string]$_.Enabled; Direction = [string]$_.Direction; Action = [string]$_.Action; Profile = [string]$_.Profile; "
        + "Protocol = [string]$port.Protocol; LocalPort = (@($port.LocalPort) -join ','); Program = [string]$app.Program; "
        + "RemoteAddress = (@($from.RemoteAddress) -join ',') } }); "
        + "ConvertTo-Json -InputObject $rules -Compress";

    public static IReadOnlyList<FirewallRule> ReadFirewallRules(string ruleName = InstalledNames.FirewallRule)
    {
        var (_, output) = RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", BuildFirewallRulesScript(ruleName)], CancellationToken.None)
            .GetAwaiter().GetResult();
        return FirewallRule.ParseList(output.Trim());
    }

    /// <summary>The account a process really runs as ("NT SERVICE\PhotoLibrary"), or "" when it cannot be read.</summary>
    public static async Task<string> ProcessOwnerAsync(int processId, CancellationToken cancellationToken)
    {
        var script = $"$o = Get-CimInstance Win32_Process -Filter 'ProcessId={processId}' | Invoke-CimMethod -MethodName GetOwner; "
            + "if ($o -and $o.ReturnValue -eq 0) { $o.Domain + '\\' + $o.User }";
        var (_, output) = await RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], cancellationToken);
        return output.Trim();
    }

    /// <summary>
    /// The SID of a service's virtual account ("NT SERVICE\name"): S-1-5-80- and the SHA-1 of the service name in capital letters (UTF-16),
    /// read as five numbers. Used instead of the name, because the name no longer resolves once the service is deleted.
    /// </summary>
    public static SecurityIdentifier ServiceSid(string serviceName)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.Unicode.GetBytes(serviceName.ToUpperInvariant()));
        var parts = Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4).ToString(CultureInfo.InvariantCulture));
        return new SecurityIdentifier("S-1-5-80-" + string.Join("-", parts));
    }

    private static IEnumerable<FileSystemAccessRule> RulesFor(string folder, SecurityIdentifier account) =>
        new DirectoryInfo(folder).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .Where(rule => rule.IdentityReference == account);

    /// <summary>True when the folder's rules give the account Modify (or more) for the folder, its subfolders and files.</summary>
    public static bool FolderGrantsModify(string folder, SecurityIdentifier account) =>
        RulesFor(folder, account).Any(rule =>
            rule.AccessControlType == AccessControlType.Allow
            && rule.FileSystemRights.HasFlag(FileSystemRights.Modify)
            && rule.InheritanceFlags.HasFlag(InheritanceFlags.ContainerInherit)
            && rule.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit));

    /// <summary>True when any rule of the folder names the account.</summary>
    public static bool FolderNamesAccount(string folder, SecurityIdentifier account) => RulesFor(folder, account).Any();
    /// <summary>The values of the Event Log source key, to put a source back that was there before the check (null = there was none).</summary>
    public static IReadOnlyList<(string Name, RegistryValueKind Kind, object Value)>? SaveEventSource()
    {
        using var key = Registry.LocalMachine.OpenSubKey(InstalledNames.EventSourceKey);
        return key?.GetValueNames()
            .Select(name => (name, key.GetValueKind(name), key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!))
            .ToList();
    }

    /// <summary>Makes the Event Log source exactly as it was saved: deleted when there was none, else the same values.</summary>
    public static void RestoreEventSource(IReadOnlyList<(string Name, RegistryValueKind Kind, object Value)>? saved)
    {
        Registry.LocalMachine.DeleteSubKeyTree(InstalledNames.EventSourceKey, throwOnMissingSubKey: false);
        if (saved is null)
        {
            return;
        }

        using var key = Registry.LocalMachine.CreateSubKey(InstalledNames.EventSourceKey);
        foreach (var (name, kind, value) in saved)
        {
            key.SetValue(name, value, kind);
        }
    }

    /// <summary>Runs a Windows tool without a window and returns its exit code and everything it printed.</summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new VisualCheckException($"Cannot start {program}.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await output + await errors);
    }
}
