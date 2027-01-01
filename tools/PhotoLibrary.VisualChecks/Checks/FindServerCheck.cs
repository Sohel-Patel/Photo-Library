using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.9: phones find the server again by themselves. Part A runs on this PC, Part C (<c>FindServerCheck.Emulator.cs</c>) on the Android emulator,
/// Part B (<c>PhoneBackupAccessCheck.NewAddress.cs</c>) on a real phone on the home Wi-Fi, with the owner there. Which part runs:
/// <c>PL_CHECK_49_PARTS</c>, else C when <c>--device</c> names an emulator, B when it names a phone, and A without a device.
/// Part A (no phone, no Administrator): a real server process
/// on an empty temp folder (<see cref="TempServer"/>, prefix <c>4.9-</c>, port of <c>--server</c>) announces itself on the REAL home network, and
/// <see cref="MdnsListener"/> plays the phone.
/// <list type="number">
/// <item>A1 setup mode and A2 a library without an account: nothing is announced, also when asked.</item>
/// <item>A3 after the setup: announced by itself, with only the service type, the server id and the port.</item>
/// <item>A4 a question gets an answer: to everybody, and straight back to a simple DNS program.</item>
/// <item>A5 a clean stop (Ctrl+C) says goodbye.</item>
/// <item>A6 "library not found" mode: nothing is announced.</item>
/// </list>
/// Windows must call this PC's network "Private", or the server (rightly) announces nothing and A3 fails.
/// </summary>
public sealed partial class FindServerCheck : IVisualCheck
{
    public const string Prefix = "4.9-";

    private const string ServerName = "Find check server";

    /// <summary>How long the check listens before it says "nothing was announced": the server looks every 5 s.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(8);

    public string Name => "4.9";

    public string Description => "Finding the server: Part A, the server announces itself on the home network (type, id and port only), answers questions, says goodbye; never in setup or \"library not found\" mode. Part B (--device <phone>, the owner is there): a real phone finds the server at a new port and a new address by itself, and refuses fakes. Part C (--device emulator-5554): the app refuses every wrong server";

    public bool NeedsLogin => false;

    /// <summary>The parts of a run: what the variable says, or the part that fits the device.</summary>
    public static IReadOnlyList<string> ChooseParts(string? fromVariable, string? device)
    {
        if (string.IsNullOrWhiteSpace(fromVariable))
        {
            return [device is null ? "A" : Phone.Emulator.IsEmulator(device) ? "C" : "B"];
        }

        var parts = fromVariable.ToUpperInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(part => part is "A" or "B" or "C")
            ? parts
            : throw new VisualCheckException("PL_CHECK_49_PARTS can hold A, B and C.");
    }

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var parts = ChooseParts(Environment.GetEnvironmentVariable("PL_CHECK_49_PARTS"), run.Device);
        run.Note($"check 4.9, part(s) {string.Join(", ", parts)}");
        if (parts.Contains("A"))
        {
            await PartAAsync(run, cancellationToken);
        }

        if (parts.Contains("B"))
        {
            await PhoneBackupAccessCheck.RunNewAddressAsync(run, cancellationToken);
        }

        if (parts.Contains("C"))
        {
            await PartCAsync(run, cancellationToken);
        }
    }

    private static async Task PartAAsync(CheckRun run, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new VisualCheckException("Check 4.9 Part A runs only on Windows: the server announces itself only there.");
        }

        await using var phone = new MdnsListener();
        run.Note($"this PC on the home network: {string.Join(", ", phone.OwnIPv4)}");
        var neighbours = await phone.LeaveOutWhoIsAlreadyThereAsync(cancellationToken);
        if (neighbours > 0)
        {
            run.Note($"{neighbours} other PhotoLibrary server(s) on this PC already announce themselves: left out");
        }

        await using var server = await TempServer.StartAsync(run.Server, cancellationToken, prefix: Prefix, announce: true);
        using var http = new HttpClient { BaseAddress = server.Address, Timeout = TimeSpan.FromSeconds(10) };

        // A1 setup mode.
        run.Check(await IsSilentAsync(phone, cancellationToken), "A1 setup mode: nothing is announced, also when a phone asks");

        // A2 a library, but no account yet.
        await server.StopServerAsync();
        var config = JsonNode.Parse(await File.ReadAllTextAsync(server.ConfigFile, cancellationToken))!.AsObject();
        config["StorageRoot"] = server.StorageFolder;
        await File.WriteAllTextAsync(server.ConfigFile, config.ToJsonString(), cancellationToken);
        await server.StartServerAsync(cancellationToken);
        run.Check(await IsSilentAsync(phone, cancellationToken), "A2 no account yet: nothing is announced, also when a phone asks");

        // A3 the setup is done.
        var setupAt = DateTime.UtcNow;
        var accounts = await CheckAccounts.SetUpAsync(http, DevCredentials.Create("find-member", CheckAccounts.MadeUpPassword()), ServerName, cancellationToken);
        var hello = await phone.WaitForAsync(setupAt, heard => !heard.IsGoodbye, TimeSpan.FromSeconds(20), cancellationToken);
        run.Check(hello is not null, hello is null
            ? "A3 after the setup the server is announced (NOT heard: is this PC's network \"Private\" in Windows?)"
            : $"A3 after the setup the server is announced by itself ({(hello.At - setupAt).TotalSeconds:0.0} s after the setup began)");
        var info = await http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", cancellationToken)
            ?? throw new VisualCheckException("server/info was empty.");
        if (hello is null)
        {
            return;
        }

        var serverId = info.ServerId ?? throw new VisualCheckException("server/info has no server id after the setup.");
        var problems = MdnsListener.Problems(hello.Message, serverId, run.Server.Port, phone.OwnIPv4);
        run.Check(problems.Count == 0, $"A3 it says only the service type, the server id, port {run.Server.Port} and this PC's address{Listed(problems)}");

        // A4 questions.
        await Task.Delay(TimeSpan.FromSeconds(6), cancellationToken); // the second hello is over, so what comes now is the answer
        var askedAt = DateTime.UtcNow;
        await phone.AskAsync(cancellationToken);
        var answer = await phone.WaitForAsync(askedAt, heard => !heard.IsGoodbye, TimeSpan.FromSeconds(3), cancellationToken);
        run.Check(answer is not null && MdnsListener.Problems(answer.Message, serverId, run.Server.Port, phone.OwnIPv4).Count == 0,
            $"A4 a phone's question gets the same announcement ({(answer is null ? "no answer" : $"{(answer.At - askedAt).TotalMilliseconds:0} ms")})");
        var direct = await phone.AskDirectlyAsync(4711, cancellationToken);
        run.Check(direct is { Id: 4711 } && MdnsListener.Problems(direct, serverId, run.Server.Port, phone.OwnIPv4).Count == 0,
            "A4 a simple DNS program gets its answer straight back, with its own number");

        // A5 a clean stop.
        var stopAt = DateTime.UtcNow;
        var clock = Stopwatch.StartNew();
        await ConsoleStop.PressCtrlCAsync(server.ProcessId, cancellationToken);
        var stopped = await server.WaitForExitAsync(TimeSpan.FromSeconds(30));
        run.Check(stopped, $"A5 the server stops cleanly after Ctrl+C ({clock.Elapsed.TotalSeconds:0.0} s)");
        var goodbye = await phone.WaitForAsync(stopAt, heard => heard.IsGoodbye, TimeSpan.FromSeconds(2), cancellationToken);
        run.Check(goodbye is not null, "A5 it says goodbye, so phones forget it at once");
        run.Check(await IsSilentAsync(phone, cancellationToken), "A5 after the stop nothing is announced any more");

        // Everything that was said, from the first hello to the goodbye.
        var words = new[] { Environment.MachineName, Environment.UserName, ServerName, info.Version, accounts.Admin.UserName, accounts.Member.UserName };
        var all = phone.HeardSince(setupAt);
        var found = all.SelectMany(heard => MdnsListener.WordsFoundIn(heard.Bytes, words)).Distinct().ToList();
        run.Check(all.Count > 0 && found.Count == 0,
            $"A5 in all {all.Count} packets: no PC name, Windows user, server name, version or account name{(found.Count == 0 ? "" : $" ({found.Count} of them found)")}");

        // A6 the disk with the library is missing.
        await server.StopServerAsync();
        Directory.Move(server.StorageFolder, server.StorageFolder + "-away");
        await server.StartServerAsync(cancellationToken);
        using (var missing = await http.GetAsync("api/v1/server/info", cancellationToken))
        {
            run.Check((int)missing.StatusCode == 503, $"A6 the library's folder is away: \"library not found\" mode (got {(int)missing.StatusCode})");
        }

        run.Check(await IsSilentAsync(phone, cancellationToken), "A6 in that mode nothing is announced, also when a phone asks");
        run.CheckBrowserErrors();
    }

    private static string Listed(IReadOnlyList<string> problems) => problems.Count == 0 ? "" : $" ({string.Join("; ", problems)})";

    /// <summary>Asks at the start and in the middle, and listens a little longer than the server needs to look again.</summary>
    private static async Task<bool> IsSilentAsync(MdnsListener phone, CancellationToken cancellationToken)
    {
        var since = DateTime.UtcNow;
        await phone.AskAsync(cancellationToken);
        await Task.Delay(Silence / 2, cancellationToken);
        await phone.AskAsync(cancellationToken);
        await Task.Delay(Silence / 2, cancellationToken);
        return phone.HeardSince(since).Count == 0;
    }
}
