using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.10d, check <c>4.10</c> Part A: the reset of the admin password on the server PC (<c>reset-admin-password</c>), run as a REAL
/// process against a real server on a temp folder (<see cref="TempServer"/>, prefix <c>4.10-</c>, its own <c>--ConfigFile</c>).
/// It never uses the machine's config file, <c>.devdata</c> or Administrator rights: the Debug build gets the Debug-only switch
/// <c>--pretend-administrator</c> (refused outside <c>.local</c>), and the passwords are typed into its input. On the published exe
/// (<c>PL_SERVER_EXE</c>) the switch does not exist: then only the refusals are checked (the real Administrator run is check 4.1
/// Part B, steps B12r and B13r, and the owner's hand test, on the PC without the family's server).
/// </summary>
public sealed class AdminResetCheck : IVisualCheck
{
    private const string AdminName = "check-admin";
    private static readonly LocatorWaitForOptions Opts = new() { Timeout = 30_000 };

    public string Name => "4.10";

    public string Description =>
        "Reset of the admin password on the server PC (Part A): the reset program against a running and a stopped temp server, the old admin browser is signed out, "
        + "nothing else changes, a missing library and a damaged database are only reported";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        run.ExpectErrorAnswer("/api/v1/auth/refresh", 401); // the old admin browser after the reset
        run.ExpectErrorAnswer("/api/v1/auth/me", 401);
        run.ExpectErrorAnswer("/api/v1/admin/users", 401);
        run.ExpectErrorAnswer("/api/v1/admin/overview", 401);
        run.ExpectErrorAnswer("/api/v1/admin/recovery-code", 401);

        await using var server = await TempServer.StartAsync(run.Server, cancellationToken, prefix: "4.10-", makeConfigJson: BuildConfig);
        var library = Path.Combine(server.Folder, "library");
        var published = TempServer.ReadServerExe() is not null;
        using var http = new HttpClient { BaseAddress = server.Address, Timeout = TimeSpan.FromSeconds(30) };

        // ---- a small family: the admin and one member, made the normal way ----
        var adminPassword = CheckAccounts.MadeUpPassword();
        using (var setup = await http.PostAsJsonAsync("api/v1/setup", new SetupRequest { UserName = AdminName, Password = adminPassword, ServerName = "Reset check" }, cancellationToken))
        {
            run.Check(setup.StatusCode == HttpStatusCode.Created, "setup: the admin account is made");
        }

        var admin = DevCredentials.Create(AdminName, adminPassword);
        var member = DevCredentials.Create("check-member", CheckAccounts.MadeUpPassword());
        await CheckAccounts.AddMemberAsync(http, admin, member, cancellationToken);
        var memberLogin = await LoginAsync(http, member.UserName, member.Password, cancellationToken);
        run.Check(memberLogin is not null, "setup: a family member joined by an invite and is logged in");

        if (published)
        {
            await PublishedExeAsync(run, server, cancellationToken);
            return;
        }

        // ---- 1. the admin is logged in in a browser; the reset runs while the server RUNS ----
        var page = await run.NewPageAsync(1280, 800);
        await LogInAsync(page, server, AdminName, adminPassword);
        var serverPid = server.ProcessId;
        var filesBefore = Snapshot(library);
        var newPassword = "reset on this pc 1";
        var reset = await RunResetAsync(server, [newPassword, newPassword], cancellationToken);
        run.Note($"reset output:{Environment.NewLine}{Indent(reset.Output)}");
        run.Check(reset.ExitCode == 0, $"1: the reset ends with exit code 0 (got {reset.ExitCode})");
        run.Check(reset.Output.Contains($"The admin account is:  {AdminName}", StringComparison.Ordinal), "1: it shows the admin's user name");
        run.Check(!reset.Output.Contains(newPassword, StringComparison.Ordinal), "1: the password is never shown");
        run.Check(server.ProcessId == serverPid && await AnswersAsync(http), "1: the server kept running (no stop, no restart)");
        run.Check(await LoginAsync(http, AdminName, newPassword, cancellationToken) is not null && await LoginAsync(http, AdminName, adminPassword, cancellationToken) is null,
            "1: the new password works at once, the old one does not");
        await StepAsync(run, "1: the admin's OLD browser is sent to the login page (within the 30 s refresh time)", async () =>
        {
            var started = Stopwatch.StartNew();
            while (started.Elapsed < TimeSpan.FromSeconds(75) && !page.Url.Contains("/login", StringComparison.Ordinal))
            {
                await page.GotoAsync(new Uri(server.Address, "admin/users").AbsoluteUri);
                await page.WaitForTimeoutAsync(5_000);
            }

            run.Note($"the old browser reached the login page after {started.Elapsed.TotalSeconds:0} s");
            return page.Url.Contains("/login", StringComparison.Ordinal);
        });
        await run.ScreenshotAsync(page, "1-old-admin-browser-on-login.png");
        await LogInAsync(page, server, AdminName, newPassword);
        run.Check(true, "1: the admin logs in on the web page with the new password");
        using (var me = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/me"))
        {
            me.Headers.Authorization = new("Bearer", memberLogin!.AccessToken);
            run.Check((await http.SendAsync(me, cancellationToken)).StatusCode == HttpStatusCode.OK, "1: the family member is still logged in");
        }

        run.Check(Snapshot(library) == filesBefore, "1: no photo, thumbnail or other file of the library changed (only the database and a safety copy)");
        var logs = Directory.GetFiles(Path.Combine(library, "logs"), "admin-reset-*.log");
        run.Check(logs.Length == 1 && File.ReadAllText(logs[0]).Contains($"'{AdminName}' was reset on this PC", StringComparison.Ordinal)
                  && !File.ReadAllText(logs[0]).Contains(newPassword, StringComparison.Ordinal),
            "1: one line in the library's log folder (admin-reset-*.log), without the password");

        // ---- 2. the server is stopped: the reset works too ----
        await server.StopServerAsync();
        var stoppedPassword = "reset on this pc 2";
        reset = await RunResetAsync(server, ["short", "short", stoppedPassword, stoppedPassword], cancellationToken);
        run.Note($"reset output (server stopped):{Environment.NewLine}{Indent(reset.Output)}");
        run.Check(reset.ExitCode == 0 && reset.Output.Contains("Passwords must be at least", StringComparison.Ordinal),
            $"2: with the server stopped: a too short password is refused with the rule, then the reset works (exit {reset.ExitCode})");
        await server.StartServerAsync(cancellationToken);
        using (var answer = await http.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = AdminName, Password = stoppedPassword, DeviceName = "Reset check" }, cancellationToken))
        {
            run.Check(answer.IsSuccessStatusCode, $"2: after the start the new password works ({(int)answer.StatusCode} {(answer.IsSuccessStatusCode ? "" : await answer.Content.ReadAsStringAsync(cancellationToken))})");
        }

        // ---- 3. the library disk is "unplugged": nothing is made ----
        await server.StopServerAsync();
        var away = library + "-away";
        await MoveFolderAsync(library, away);
        reset = await RunResetAsync(server, ["never used 123", "never used 123"], cancellationToken);
        run.Check(reset.ExitCode == 3 && reset.Output.Contains("Your photo library was not found", StringComparison.Ordinal) && !Directory.Exists(library),
            $"3: a missing library: exit 3, \"Your photo library was not found\", the folder is not made (exit {reset.ExitCode})");
        await MoveFolderAsync(away, library);

        // ---- 4. a damaged database: nothing is written ----
        var database = Path.Combine(library, "data", "library.db");
        var aside = Path.Combine(server.Folder, "database-aside");
        Directory.CreateDirectory(aside);
        foreach (var file in Directory.GetFiles(Path.Combine(library, "data"), "library.db*"))
        {
            File.Move(file, Path.Combine(aside, Path.GetFileName(file)));
        }

        var garbage = new byte[128 * 1024];
        new Random(10).NextBytes(garbage);
        File.WriteAllBytes(database, garbage);
        reset = await RunResetAsync(server, ["never used 123", "never used 123"], cancellationToken);
        run.Check(reset.ExitCode == 4 && reset.Output.Contains("looks damaged", StringComparison.Ordinal) && File.ReadAllBytes(database).AsSpan().SequenceEqual(garbage),
            $"4: a damaged database: exit 4, \"looks damaged\", not one byte changed (exit {reset.ExitCode})");
        File.Delete(database);
        foreach (var file in Directory.GetFiles(aside))
        {
            File.Move(file, Path.Combine(library, "data", Path.GetFileName(file)));
        }

        // ---- 5. without Administrator (no switch) and from a pipe: refused, no UAC prompt ----
        reset = await RunResetAsync(server, ["never used 123", "never used 123"], cancellationToken, pretend: false);
        run.Check(reset.ExitCode is 5 or 1, $"5: without Administrator rights (or from a pipe) the reset refuses and asks no UAC question (exit {reset.ExitCode})");
        await server.StartServerAsync(cancellationToken);
        run.Check(await LoginAsync(http, AdminName, stoppedPassword, cancellationToken) is not null, "5: after all refusals the password is still the one of step 2");
        run.CheckBrowserErrors();
    }

    /// <summary>The published exe (PL_SERVER_EXE) has no Debug switch: only the refusals.</summary>
    private static async Task PublishedExeAsync(CheckRun run, TempServer server, CancellationToken cancellationToken)
    {
        var reset = await RunResetAsync(server, ["never used 123", "never used 123"], cancellationToken, pretend: true);
        run.Check(reset.ExitCode == 1 && reset.Output.Contains("only for the developer's checks", StringComparison.Ordinal),
            $"published exe: {"--pretend-administrator"} is refused (exit {reset.ExitCode})");
        reset = await RunResetAsync(server, ["never used 123", "never used 123"], cancellationToken, pretend: false);
        run.Check(reset.ExitCode is 5 or 1, $"published exe: without Administrator (from a pipe) it refuses and asks no UAC question (exit {reset.ExitCode})");
        run.Note("the real Administrator run of the installed program is check 4.1 Part B steps B12r and B13r and the owner's hand test (on the PC without the family's server)");
    }

    private sealed record ResetRun(int ExitCode, string Output);

    /// <summary>Runs <c>reset-admin-password</c> as its own process with the temp server's config file, and types the lines.</summary>
    private static async Task<ResetRun> RunResetAsync(TempServer server, string[] typed, CancellationToken cancellationToken, bool pretend = true)
    {
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var serverExe = TempServer.ReadServerExe();
        List<string> arguments = ["reset-admin-password", "--ConfigFile", server.ConfigFile];
        if (pretend)
        {
            arguments.Add("--pretend-administrator");
        }

        var start = serverExe is null
            ? new ProcessStartInfo("dotnet") { WorkingDirectory = repoRoot }
            : new ProcessStartInfo(serverExe) { WorkingDirectory = Path.GetDirectoryName(serverExe)! };
        if (serverExe is null)
        {
            foreach (var part in new[] { "run", "--project", Path.Combine("src", "PhotoLibrary.Server"), "--no-build", "--no-launch-profile", "--" })
            {
                start.ArgumentList.Add(part);
            }
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = TempServer.EnvironmentFor(serverExe);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("PHOTOLIBRARY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name); // never a developer's own setting (a real library)
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        foreach (var line in typed)
        {
            await process.StandardInput.WriteLineAsync(line);
        }

        process.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(limit.Token);
        return new ResetRun(process.ExitCode, await output + await errors);
    }

    /// <summary>Windows can hold a file of a killed process for a moment: try again for up to 10 s (like check 4.2).</summary>
    private static async Task MoveFolderAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 40)
            {
                await Task.Delay(250);
            }
        }
    }

    private static string BuildConfig(string folder, int port) =>
        new JsonObject
        {
            ["StorageRoot"] = Path.Combine(folder, "library"),
            ["Port"] = port,
            ["LibraryRecheckSeconds"] = 3,
        }.ToJsonString();

    private static async Task<TokenResponse?> LoginAsync(HttpClient http, string userName, string password, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("api/v1/auth/login",
            new LoginRequest { UserName = userName, Password = password, DeviceName = "Reset check" }, cancellationToken);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken) : null;
    }

    private static async Task<bool> AnswersAsync(HttpClient http)
    {
        try
        {
            return (await http.GetAsync("api/v1/server/info")).StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private static async Task LogInAsync(IPage page, TempServer server, string userName, string password)
    {
        await page.GotoAsync(new Uri(server.Address, "login").AbsoluteUri);
        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(userName);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await page.GetByTestId("user-name").WaitForAsync(Opts);
    }

    /// <summary>The files of the library that a reset must never touch (photos, thumbnails, keys, the marker), with their sizes.</summary>
    private static string Snapshot(string library) =>
        string.Join(Environment.NewLine, Directory.GetFiles(library, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(library, f))
            .Where(f => !f.StartsWith("logs", StringComparison.OrdinalIgnoreCase) && !f.StartsWith("backups", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(f).StartsWith("library.db", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(f => $"{f} {new FileInfo(Path.Combine(library, f)).Length}"));

    private static string Indent(string text) =>
        string.Join(Environment.NewLine, text.Split('\n').Select(line => "         " + line.TrimEnd('\r')));

    private static async Task StepAsync(CheckRun run, string step, Func<Task<bool>> action)
    {
        bool ok;
        try
        {
            ok = await action();
        }
        catch (Exception ex) when (ex is TimeoutException or PlaywrightException)
        {
            run.Note($"{step}: {ex.Message.Split('\n')[0]}");
            ok = false;
        }

        run.Check(ok, step);
    }
}
