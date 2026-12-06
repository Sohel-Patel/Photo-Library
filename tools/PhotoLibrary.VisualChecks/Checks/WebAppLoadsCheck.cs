using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.2b: the server serves the web app at "/" and at app addresses such as "/login",
/// and the app starts in the browser (desktop and phone size) without errors.
/// </summary>
public sealed class WebAppLoadsCheck : IVisualCheck
{
    public string Name => "2.2b";

    public string Description => "The server serves the web app: it starts at / and /login, desktop and phone size, no errors";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        await CheckSizeAsync(run, "desktop", width: 1280, height: 800, isMobile: false);
        await CheckSizeAsync(run, "phone", width: 390, height: 844, isMobile: true);

        // An unknown API address is still a 404 from the API, not the web app.
        using var anonymous = new HttpClient();
        using var apiResponse = await anonymous.GetAsync(run.Url("/api/v1/no-such-endpoint"), cancellationToken);
        var apiType = apiResponse.Content.Headers.ContentType?.MediaType;
        run.Check(
            (int)apiResponse.StatusCode == 404 && apiType != "text/html",
            $"An unknown API address gives 404, not the web app (got {(int)apiResponse.StatusCode}, {apiType})");

        run.CheckBrowserErrors();
    }

    private static async Task CheckSizeAsync(CheckRun run, string size, int width, int height, bool isMobile)
    {
        var page = await run.NewPageAsync(width, height, isMobile);

        var home = await page.GotoAsync(run.Url("/"));
        run.Check(home?.Status == 200, $"[{size}] / gives 200 (got {home?.Status})");
        var cacheControl = home is null ? null : await home.HeaderValueAsync("cache-control");
        run.Check(cacheControl == "no-cache", $"[{size}] index.html is sent with Cache-Control: no-cache (got '{cacheControl}')");
        run.Check(await AppStartedAsync(page), $"[{size}] the app starts at / (the loading circle is replaced)");
        await run.ScreenshotAsync(page, $"1-home-{size}.png");

        var login = await page.GotoAsync(run.Url("/login"));
        run.Check(login?.Status == 200, $"[{size}] /login gives 200 (got {login?.Status})");
        run.Check(await AppStartedAsync(page), $"[{size}] the app starts at /login");
        await run.ScreenshotAsync(page, $"2-login-address-{size}.png");
    }

    /// <summary>True when Blazor has replaced the loading circle in &lt;div id="app"&gt; with a page.</summary>
    private static async Task<bool> AppStartedAsync(IPage page)
    {
        try
        {
            await page.WaitForFunctionAsync(
                "() => { const app = document.getElementById('app'); return app && !app.querySelector('.loading-progress') && app.innerText.trim().length > 0; }",
                null,
                new PageWaitForFunctionOptions { Timeout = 30_000 });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}
