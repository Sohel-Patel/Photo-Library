using System.Net.Http.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.2: a server without any account sends every address to the "Setup needed" page.
/// Run it against a second server on an EMPTY storage root, for example
/// <c>dotnet run --project src/PhotoLibrary.Server -- --StorageRoot C:\temp\empty-root --Port 5081</c>.
/// No login is needed (there is no account yet).
/// </summary>
public sealed class SetupNeededCheck : IVisualCheck
{
    public string Name => "2.2-setup";

    public string Description => "Empty server (no account yet): every address goes to the Setup needed page";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        // The check only makes sense on an empty server: say so clearly if it is not one.
        using var plainHttp = new HttpClient();
        var info = await plainHttp.GetFromJsonAsync<ServerInfoResponse>(run.Url("/api/v1/server/info"), cancellationToken);
        run.Check(info is { SetupDone: false }, "The server has no account yet (server/info says setupDone: false). Use an empty storage root for this check");
        if (info is not { SetupDone: false })
        {
            return;
        }

        await CheckSizeAsync(run, "desktop", width: 1280, height: 800, isMobile: false);
        await CheckSizeAsync(run, "phone", width: 390, height: 844, isMobile: true);
        run.CheckBrowserErrors();
    }

    private static async Task CheckSizeAsync(CheckRun run, string size, int width, int height, bool isMobile)
    {
        var page = await run.NewPageAsync(width, height, isMobile);

        // "/" goes to the Setup needed page.
        await page.GotoAsync(run.Url("/"));
        await page.WaitForURLAsync("**/setup-needed", new PageWaitForURLOptions { Timeout = 30_000 });
        var heading = page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Setup needed" });
        await heading.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(true, $"[{size}] / goes to the Setup needed page");

        var text = await page.Locator("main").InnerTextAsync();
        run.Check(text.Contains("no account yet", StringComparison.OrdinalIgnoreCase), $"[{size}] the page says that the server has no account yet");
        run.Check(await page.Locator("form.login-form").CountAsync() == 0, $"[{size}] there is no login form (nobody can log in yet)");
        run.Check(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"), $"[{size}] nothing sticks out to the side");
        await run.ScreenshotAsync(page, $"1-setup-needed-{size}.png");

        // The login page makes no sense without an account: it goes to the same page.
        await page.GotoAsync(run.Url("/login"));
        await page.WaitForURLAsync("**/setup-needed", new PageWaitForURLOptions { Timeout = 30_000 });
        await heading.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(await page.Locator("form.login-form").CountAsync() == 0, $"[{size}] /login also goes to the Setup needed page");
    }
}
