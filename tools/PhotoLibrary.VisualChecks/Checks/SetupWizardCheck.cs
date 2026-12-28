using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Contracts.Setup;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.3: the setup wizard, from an EMPTY server to the home page, at desktop and phone size.
/// For each size a new server is started on an empty temp folder (see <see cref="TempServer"/>; run
/// <c>dotnet build</c> first, and keep the port of <c>--server</c> free). It never touches the real config file.
/// <list type="bullet">
/// <item>every step shows, Back and Next work, and each error message sits directly under its own field;</item>
/// <item>the server restarts after the storage folder is chosen, and the wizard goes on by itself;</item>
/// <item>after setup: reload, /setup, and the API (a second setup is refused);</item>
/// <item>desktop only: the server PROCESS is stopped and started again, and the login page shows the server name.</item>
/// </list>
/// No login is needed: there is no account yet.
/// </summary>
public sealed class SetupWizardCheck : IVisualCheck
{
    private const string Password = "correct horse battery";

    public string Name => "2.3";

    public string Description => "Setup wizard on a temporary empty server: all steps, messages, restart, API after setup (starts its own server)";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        await CheckSizeAsync(run, "desktop", width: 1280, height: 800, isMobile: false, cancellationToken);
        await CheckSizeAsync(run, "phone", width: 390, height: 844, isMobile: true, cancellationToken);
        run.CheckBrowserErrors();
    }

    private static async Task CheckSizeAsync(CheckRun run, string size, int width, int height, bool isMobile, CancellationToken cancellationToken)
    {
        await using var server = await TempServer.StartAsync(run.Server, cancellationToken);
        var page = await run.NewPageAsync(width, height, isMobile);
        var step = 0;

        // A shot of every step. A step that fails also gets one, named "fail".
        async Task ShotAsync(string name) => await run.ScreenshotAsync(page, $"{++step}-{name}-{size}.png");
        async Task<bool> NoSideScrollAsync() =>
            await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth");

        // ---------- Step 1: the storage folder ----------
        var ok = await StepAsync(run, $"[{size}] /login goes to the wizard too (nobody can log in before setup)", async () =>
        {
            await page.GotoAsync(run.Url("/login"));
            await page.WaitForURLAsync("**/setup", new PageWaitForURLOptions { Timeout = 60_000 }); // the first load of the app is slow
            await WaitForStepAsync(page, 1, 60_000);
            return true;
        });
        if (!ok)
        {
            await ShotAsync("fail");
            return;
        }

        ok = await StepAsync(run, $"[{size}] / goes to the wizard: step 1 of 5, \"Where should your photos be kept?\"", async () =>
        {
            await page.GotoAsync(run.Url("/"));
            await page.WaitForURLAsync("**/setup", new PageWaitForURLOptions { Timeout = 60_000 }); // the first load of the app is slow
            await WaitForStepAsync(page, 1, 60_000);
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Where should your photos be kept?" }).WaitForAsync();
            return true;
        });
        if (!ok)
        {
            await ShotAsync("fail");
            return;
        }

        run.Check(await page.Locator(".drive-option").CountAsync() > 0, $"[{size}] step 1 lists the drives of this computer");
        await StepAsync(run, $"[{size}] step 1 shows the free space of the suggested folder", async () =>
        {
            await page.Locator("[data-testid=folder-space]").WaitForAsync();
            return (await page.Locator("[data-testid=folder-space]").InnerTextAsync()).Contains("free of");
        });
        run.Check(await NoSideScrollAsync(), $"[{size}] step 1: nothing sticks out to the side");
        await ShotAsync("storage");

        // A folder that is not a full path: the message sits under the folder box, and Next does not move on.
        var folderBox = page.GetByLabel("Folder", new PageGetByLabelOptions { Exact = true });
        await folderBox.FillAsync("photos");
        await Button(page, "Check this folder").ClickAsync();
        await StepAsync(run, $"[{size}] a folder that is not a full path: a red \"Cannot use\" message appears below the folder box", async () =>
        {
            var message = page.Locator("[data-testid=folder-report] [data-testid=issue-NotFullPath]");
            await message.WaitForAsync();
            var below = await page.EvaluateAsync<bool>(
                "() => document.querySelector('#storage-folder').compareDocumentPosition(document.querySelector('[data-testid=issue-NotFullPath]')) & Node.DOCUMENT_POSITION_FOLLOWING");
            return below && (await message.InnerTextAsync()).Contains("full folder path");
        });
        await Button(page, "Use this folder").ClickAsync();
        await page.WaitForTimeoutAsync(500);
        run.Check(await StepTextAsync(page) == "Step 1 of 5", $"[{size}] \"Use this folder\" does not move on while the folder is not usable");
        await ShotAsync("storage-error");

        // The real folder (it does not exist yet: the server makes it). On the system drive there is a warning to confirm.
        await folderBox.FillAsync(server.StorageFolder);
        await Button(page, "Check this folder").ClickAsync();
        await page.Locator("[data-testid=folder-report]").WaitForAsync();
        var needsTick = await page.Locator("#confirm-warnings").CountAsync() > 0;
        if (needsTick)
        {
            run.Note("this folder gets a warning (probably: the temp folder is on the system drive)");
            await Button(page, "Use this folder").ClickAsync();
            await StepAsync(run, $"[{size}] without the tick, the message under the folder box says to tick \"Use this folder anyway\"", async () =>
            {
                var error = page.Locator("#storage-folder + [data-testid=error-path]");
                await error.WaitForAsync();
                return (await error.InnerTextAsync()).Contains("Use this folder anyway");
            });
            await ShotAsync("storage-warning");
            await page.GetByLabel("Use this folder anyway").CheckAsync();
        }
        else
        {
            run.Skip($"[{size}] the tick \"Use this folder anyway\" (this folder gets no warning on this computer)");
        }

        await Button(page, "Use this folder").ClickAsync();
        await StepAsync(run, $"[{size}] while the server restarts, the page says \"Preparing the storage folder\"", async () =>
        {
            await page.Locator("[data-testid=busy-message]").WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
            return (await page.Locator("[data-testid=busy-message]").InnerTextAsync()).Contains("Preparing the storage folder");
        });
        ok = await StepAsync(run, $"[{size}] after the restart the wizard goes on: step 2 of 5, \"Create the admin account\"", async () =>
        {
            await WaitForStepAsync(page, 2, 90_000);
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Create the admin account" }).WaitForAsync();
            return true;
        });
        if (!ok)
        {
            await ShotAsync("fail");
            return;
        }

        run.Check(ConfigHasStorageRoot(server), $"[{size}] the config file now has the chosen folder, and the folder has its database");

        // ---------- Step 2: the admin account ----------
        var adminWords = await page.Locator("[data-testid=admin-explain]").InnerTextAsync();
        run.Check(adminWords.Contains("only for running the server", StringComparison.Ordinal) && adminWords.Contains("invite your family", StringComparison.Ordinal),
            $"[{size}] step 2 says the admin account is only for running the server and that the family joins with an invite");
        run.Check(await NoSideScrollAsync(), $"[{size}] step 2: nothing sticks out to the side");
        await ShotAsync("admin");

        await Button(page, "Back").ClickAsync();
        await StepAsync(run, $"[{size}] Back shows step 1 again, with the chosen folder fixed (no folder box)", async () =>
        {
            await WaitForStepAsync(page, 1);
            var fixedFolder = await page.Locator("[data-testid=fixed-folder]").InnerTextAsync();
            return fixedFolder.Contains("storage", StringComparison.OrdinalIgnoreCase)
                && await page.Locator("#storage-folder").CountAsync() == 0;
        });
        await Button(page, "Next").ClickAsync();
        await WaitForStepAsync(page, 2);

        await Button(page, "Next").ClickAsync(); // nothing typed yet
        await StepAsync(run, $"[{size}] empty user name and password: each message sits under its own box", async () =>
        {
            var userError = page.Locator("#setup-user-name + [data-testid=error-userName]");
            var passwordError = page.Locator("#setup-password ~ [data-testid=error-password]");
            await userError.WaitForAsync();
            await passwordError.WaitForAsync();
            return await StepTextAsync(page) == "Step 2 of 5";
        });
        await ShotAsync("admin-errors");

        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync("admin");
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(Password);
        await page.GetByLabel("Password again").FillAsync(Password + "x");
        await Button(page, "Next").ClickAsync();
        await StepAsync(run, $"[{size}] two different passwords: the message sits directly under \"Password again\"", async () =>
        {
            await page.Locator("#setup-password-again + [data-testid=error-passwordAgain]").WaitForAsync();
            return await StepTextAsync(page) == "Step 2 of 5";
        });

        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync("short");
        await page.GetByLabel("Password again").FillAsync("short");
        await Button(page, "Next").ClickAsync();
        await StepAsync(run, $"[{size}] a password that is too short: the message sits under the password box and names the minimum", async () =>
        {
            var error = page.Locator("#setup-password ~ [data-testid=error-password]");
            await error.WaitForAsync();
            return (await error.InnerTextAsync()).Contains("at least 8");
        });
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(Password);

        await page.GetByLabel("Password again").FillAsync(Password);
        await Button(page, "Next").ClickAsync();
        ok = await StepAsync(run, $"[{size}] good admin details: step 3 of 5, \"How much space may it use?\"", async () =>
        {
            await WaitForStepAsync(page, 3);
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "How much space may it use?" }).WaitForAsync();
            return true;
        });
        if (!ok)
        {
            await ShotAsync("fail");
            return;
        }

        // ---------- Step 3: the storage limit ----------
        run.Check(await page.Locator("[data-testid=limit-disk-space]").IsVisibleAsync()
            && await page.Locator("[data-testid=no-limit]").IsVisibleAsync(),
            $"[{size}] step 3 shows the free space and says \"No limit\" by default");
        run.Check(await NoSideScrollAsync(), $"[{size}] step 3: nothing sticks out to the side");
        await ShotAsync("limit");

        await page.GetByLabel("Set a limit").CheckAsync();
        var limitBox = page.GetByLabel("Limit in GB");
        await limitBox.FillAsync("0");
        await Button(page, "Next").ClickAsync();
        await StepAsync(run, $"[{size}] a limit of 0: the message sits directly under the limit box", async () =>
        {
            await page.Locator("#setup-limit-gb + [data-testid=error-maxStorageGb]").WaitForAsync();
            return await StepTextAsync(page) == "Step 3 of 5";
        });
        await limitBox.FillAsync("99999999");
        await Button(page, "Next").ClickAsync();
        await StepAsync(run, $"[{size}] a limit bigger than the disk: the message says how big the disk is", async () =>
        {
            var error = page.Locator("#setup-limit-gb + [data-testid=error-maxStorageGb]");
            await error.WaitForAsync();
            return (await error.InnerTextAsync()).Contains("The disk is only");
        });
        await ShotAsync("limit-error");

        await Button(page, "Back").ClickAsync();
        await StepAsync(run, $"[{size}] Back shows step 2 again with what was typed", async () =>
        {
            await WaitForStepAsync(page, 2);
            return await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).InputValueAsync() == "admin";
        });
        await Button(page, "Next").ClickAsync();
        await WaitForStepAsync(page, 3);
        await page.GetByLabel("Limit in GB").FillAsync("5");
        await Button(page, "Next").ClickAsync();
        ok = await StepAsync(run, $"[{size}] a good limit: step 4 of 5, \"Name your server\"", async () =>
        {
            await WaitForStepAsync(page, 4);
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Name your server" }).WaitForAsync();
            return true;
        });
        if (!ok)
        {
            await ShotAsync("fail");
            return;
        }

        // ---------- Step 4: the server name ----------
        var nameBox = page.GetByLabel("Server name");
        run.Check((await nameBox.InputValueAsync()).Length > 0, $"[{size}] step 4: the box starts with the computer's name");
        run.Check(await NoSideScrollAsync(), $"[{size}] step 4: nothing sticks out to the side");
        await ShotAsync("name");

        await nameBox.FillAsync("");
        await Button(page, "Finish").ClickAsync();
        await StepAsync(run, $"[{size}] an empty server name: the message sits directly under the name box", async () =>
        {
            await page.Locator("#setup-server-name + [data-testid=error-serverName]").WaitForAsync();
            return await StepTextAsync(page) == "Step 4 of 5";
        });

        await nameBox.FillAsync("Check server");
        await Button(page, "Finish").ClickAsync();
        ok = await StepAsync(run, $"[{size}] Finish: step 5 of 5, \"Check server is ready\"", async () =>
        {
            await WaitForStepAsync(page, 5, 60_000);
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Check server is ready" }).WaitForAsync();
            return true;
        });
        if (!ok)
        {
            await ShotAsync("fail");
            return;
        }

        // ---------- Step 5: done ----------
        // Task 4.10: the first recovery code is shown once, and the page waits until "I have written the code down" is ticked (Q5).
        var recoveryCode = (await page.Locator("[data-testid=recovery-code]").InnerTextAsync()).Trim();
        run.Check(System.Text.RegularExpressions.Regex.IsMatch(recoveryCode, "^[0-9A-Z]{4}(-[0-9A-Z]{4}){4}$"),
            $"[{size}] step 5 shows the admin's recovery code in 5 groups of 4");
        run.Check(await Button(page, "Open the admin pages").IsDisabledAsync() && await page.Locator("[data-testid=invite-link]").CountAsync() == 0,
            $"[{size}] step 5: \"Open the admin pages\" is off and there is no invite link until the code is written down");
        await ShotAsync("recovery-code");
        await page.Locator("[data-testid=recovery-written]").CheckAsync();
        await StepAsync(run, $"[{size}] ticking \"I have written the code down\" turns the button on", async () =>
        {
            await page.Locator("[data-testid=invite-link]").WaitForAsync();
            return await Button(page, "Open the admin pages").IsEnabledAsync();
        });

        var hasAddress = await page.Locator("[data-testid=phone-address]").CountAsync() > 0;
        var hasMessage = await page.Locator("[data-testid=phone-message]").CountAsync() > 0;
        run.Check(hasAddress || hasMessage, $"[{size}] step 5 tells where to open the server on the phone (or why that is not possible)");
        run.Note(hasAddress
            ? $"phone address: {await page.Locator("[data-testid=phone-address]").First.InnerTextAsync()}"
            : "no phone address (see the message on the page)");
        run.Check(await page.Locator("[data-testid=invite-link]").CountAsync() == 1 && await page.Locator("[data-testid=connect-phone-link]").CountAsync() == 0
            && (await page.Locator("[data-testid=invite-link]").GetAttributeAsync("href")) == "admin/invites",
            $"[{size}] step 5 links to \"Invite a family member\" (the Invites page), not to \"Connect a phone\"");
        run.Check(await Button(page, "Back").CountAsync() == 0, $"[{size}] step 5 has no Back button (the account exists now)");
        run.Check(await NoSideScrollAsync(), $"[{size}] step 5: nothing sticks out to the side");
        await ShotAsync("done");

        await Button(page, "Open the admin pages").ClickAsync();
        await StepAsync(run, $"[{size}] \"Open the admin pages\": the admin lands on the users page (no photos page), and the top bar shows the server name", async () =>
        {
            await page.WaitForURLAsync(run.Url("/admin/users"), new PageWaitForURLOptions { Timeout = 30_000 });
            await WaitForHomeAsync(page);
            return (await page.Locator("[data-testid=server-name]").InnerTextAsync()).Trim() == "Check server";
        });
        await ShotAsync("home");

        // ---------- After setup ----------
        await page.ReloadAsync();
        await StepAsync(run, $"[{size}] reload: still logged in, the admin is on the users page", async () =>
        {
            await WaitForHomeAsync(page);
            return true;
        });
        run.Check(!(await page.ContentAsync()).Contains(recoveryCode, StringComparison.Ordinal) && await page.Locator("[data-testid=users-no-recovery-code]").CountAsync() == 0,
            $"[{size}] after the setup the recovery code is not on any page any more (shown once), and the users page does not ask for one");

        // The wizard asks setup/state, gets 409 ("setup is done") and goes to the home page: that answer is expected.
        run.ExpectErrorAnswer("/api/v1/setup/state", 409);
        await page.GotoAsync(run.Url("/setup"));
        await StepAsync(run, $"[{size}] /setup after setup goes on to the admin's users page", async () =>
        {
            await page.WaitForURLAsync(run.Url("/admin/users"), new PageWaitForURLOptions { Timeout = 30_000 });
            await WaitForHomeAsync(page);
            return true;
        });

        await CheckApiAfterSetupAsync(run, server, size, cancellationToken);

        // ---------- The server process is stopped and started again (desktop only: it takes a while) ----------
        if (isMobile)
        {
            run.Skip($"[{size}] restart of the server process (checked at desktop size only)");
            return;
        }

        await server.RestartAsync(cancellationToken);
        var fresh = await run.NewPageAsync(width, height, isMobile); // a new browser: nobody is logged in
        ok = await StepAsync(run, $"[{size}] after a restart of the server process: / goes to the login page, which shows the server name", async () =>
        {
            await fresh.GotoAsync(run.Url("/"));
            await fresh.WaitForURLAsync(new Regex("/login"), new PageWaitForURLOptions { Timeout = 60_000 });
            await fresh.Locator("[data-testid=server-name]").WaitForAsync();
            // TextContent, not InnerText: the login page draws the name in capital letters (CSS), but the text is "Check server".
            return (await fresh.Locator("[data-testid=server-name]").TextContentAsync())?.Trim() == "Check server";
        });
        if (!ok)
        {
            await run.ScreenshotAsync(fresh, $"{++step}-fail-{size}.png");
            return;
        }

        await run.ScreenshotAsync(fresh, $"{++step}-login-{size}.png");
        await fresh.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync("admin");
        await fresh.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(Password);
        await Button(fresh, "Log in").ClickAsync();
        await StepAsync(run, $"[{size}] logging in with the account from the wizard works", async () =>
        {
            await WaitForHomeAsync(fresh);
            return true;
        });
    }

    /// <summary>The API after setup: it knows the server name, and refuses a second setup and a second storage choice.</summary>
    private static async Task CheckApiAfterSetupAsync(CheckRun run, TempServer server, string size, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { BaseAddress = server.Address };

        var info = await http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", cancellationToken);
        run.Check(info is { SetupDone: true, StorageReady: true, ServerName: "Check server" },
            $"[{size}] server/info: setup done, storage ready, server name \"Check server\"");

        using var secondSetup = await http.PostAsJsonAsync(
            "api/v1/setup", new SetupRequest { UserName = "intruder", Password = "another long password" }, cancellationToken);
        run.Check(secondSetup.StatusCode == HttpStatusCode.Conflict, $"[{size}] a second setup is refused (409)");

        using var secondStorage = await http.PostAsJsonAsync(
            "api/v1/setup/storage", new ChooseStorageRequest { Path = server.StorageFolder }, cancellationToken);
        run.Check(secondStorage.StatusCode == HttpStatusCode.Conflict, $"[{size}] choosing the storage folder again is refused (409)");
    }

    // ----- Small helpers -----

    private static ILocator Button(IPage page, string name) =>
        page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true });

    /// <summary>Waits for the page of the logged-in admin: the "Users" heading (the admin has no photos, task 4.6e), and the admin's name in the top bar.</summary>
    private static async Task WaitForHomeAsync(IPage page)
    {
        var timeout = new LocatorWaitForOptions { Timeout = 30_000 };
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Users", Exact = true }).WaitForAsync(timeout);
        await page.GetByTestId("user-name").Filter(new LocatorFilterOptions { HasTextString = "admin" }).WaitForAsync(timeout);
    }

    private static async Task<string> StepTextAsync(IPage page) =>
        (await page.Locator("[data-testid=step-counter]").InnerTextAsync()).Trim();

    private static Task WaitForStepAsync(IPage page, int step, int timeoutMs = 30_000) =>
        page.Locator("[data-testid=step-counter]")
            .Filter(new LocatorFilterOptions { HasText = $"Step {step} of 5" })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });

    /// <summary>The config file has the folder the wizard chose, and that folder already has its database.</summary>
    private static bool ConfigHasStorageRoot(TempServer server)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(server.ConfigFile));
            var root = json.RootElement.GetProperty("StorageRoot").GetString();
            return root is not null
                && string.Equals(Path.GetFullPath(root), Path.GetFullPath(server.StorageFolder), StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(server.StorageFolder, "data", "library.db"));
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Runs one step. A step that cannot finish (the page never shows what it should) is a FAIL, not a crash.</summary>
    private static async Task<bool> StepAsync(CheckRun run, string text, Func<Task<bool>> action)
    {
        try
        {
            var ok = await action();
            run.Check(ok, text);
            return ok;
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            run.Check(false, text);
            run.Note(ex.Message.Split('\n')[0]);
            return false;
        }
    }
}
