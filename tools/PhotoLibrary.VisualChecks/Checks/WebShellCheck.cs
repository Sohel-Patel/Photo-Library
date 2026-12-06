using System.Net;
using System.Net.Http.Json;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.2: the web app shell. Opens the app without a login (goes to the login page), tries a wrong password,
/// logs in (home page with the user name), reloads (still logged in), waits for the automatic refresh, logs out
/// (the old refresh token no longer works), and shows the "Cannot reach the server" page.
/// At desktop and phone size, in a fresh browser each. The dev login is typed into the page and never printed.
/// <para>
/// The automatic refresh needs a short access token: start the server with <c>--Auth:AccessTokenMinutes 1</c>.
/// With a longer token the step is skipped (and says so).
/// </para>
/// </summary>
public sealed class WebShellCheck : IVisualCheck
{
    private const string TokenKey = "photolibrary.tokens";
    private const string WrongPassword = "this-is-not-the-password-1";

    /// <summary>The automatic refresh is only waited for when the whole access token lives this long or less.</summary>
    private static readonly TimeSpan LongestWaitedToken = TimeSpan.FromMinutes(3);

    public string Name => "2.2";

    public string Description =>
        "Web app shell: login, wrong password, home, reload, automatic refresh (needs --Auth:AccessTokenMinutes 1), log out, cannot-reach page";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        await RunStepsAsync(run);
        run.CheckBrowserErrors();
    }

    /// <summary>All steps of this check, without the final console-error judgement (other checks reuse the steps).</summary>
    internal static async Task RunStepsAsync(CheckRun run)
    {
        await CheckSizeAsync(run, "desktop", width: 1280, height: 800, isMobile: false, waitForAutoRefresh: true);
        await CheckSizeAsync(run, "phone", width: 390, height: 844, isMobile: true, waitForAutoRefresh: false);
    }

    private static async Task CheckSizeAsync(CheckRun run, string size, int width, int height, bool isMobile, bool waitForAutoRefresh)
    {
        var page = await run.NewPageAsync(width, height, isMobile);
        var userName = run.Credentials.UserName;

        // 1. Without a login, "/" goes to the login page.
        await page.GotoAsync(run.Url("/"));
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });
        var form = page.Locator("form.login-form");
        await form.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(true, $"[{size}] / without a login goes to the login page");

        // The inputs have real labels (clicking the label works) and autocomplete values, so browsers
        // and phones can save and fill in the password.
        var userInput = page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true });
        var passwordInput = page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true });
        run.Check(await userInput.CountAsync() == 1 && await passwordInput.CountAsync() == 1, $"[{size}] both inputs have a real label (User name, Password)");
        run.Check(await userInput.GetAttributeAsync("autocomplete") == "username", $"[{size}] user name input has autocomplete=\"username\"");
        run.Check(await passwordInput.GetAttributeAsync("autocomplete") == "current-password", $"[{size}] password input has autocomplete=\"current-password\"");
        run.Check(await passwordInput.GetAttributeAsync("type") == "password", $"[{size}] the password is hidden (type=password)");
        run.Check(await HasNoSidewaysScrollAsync(page), $"[{size}] login page: nothing sticks out to the side");
        await run.ScreenshotAsync(page, $"1-login-{size}.png");

        // 2. A wrong password shows the server's message and stays on the login page.
        run.ExpectErrorAnswer("/api/v1/auth/login", 401);
        await userInput.FillAsync(userName);
        await passwordInput.FillAsync(WrongPassword);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        var alert = page.GetByRole(AriaRole.Alert);
        await alert.WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        var message = await alert.InnerTextAsync();
        run.Check(message.Contains("Wrong user name or password", StringComparison.Ordinal), $"[{size}] a wrong password shows the message: \"{message}\"");
        run.Check(page.Url.Contains("/login", StringComparison.Ordinal), $"[{size}] it stays on the login page");
        run.Check(await page.EvaluateAsync<bool>($"() => localStorage.getItem('{TokenKey}') === null"), $"[{size}] nothing is saved after a wrong password");
        await run.ScreenshotAsync(page, $"2-wrong-password-{size}.png");

        // 3. The right password: home page with the user name.
        await passwordInput.FillAsync(run.Credentials.Password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        var shownName = page.GetByTestId("user-name");
        await shownName.WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        run.Check(new Uri(page.Url).AbsolutePath == "/", $"[{size}] after login the app is on the home page");
        run.Check(string.Equals(await shownName.InnerTextAsync(), userName, StringComparison.OrdinalIgnoreCase), $"[{size}] the top bar shows the user name");
        var greeting = await page.Locator("h1").InnerTextAsync();
        run.Check(greeting.StartsWith("Hello, ", StringComparison.Ordinal) && greeting.Contains(userName, StringComparison.OrdinalIgnoreCase), $"[{size}] the home page greets the user by name");
        run.Check(await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log out" }).IsVisibleAsync(), $"[{size}] there is a Log out button");
        run.Check(await page.EvaluateAsync<bool>($"() => localStorage.getItem('{TokenKey}') !== null"), $"[{size}] the tokens are saved in localStorage");
        run.Check(await HasNoSidewaysScrollAsync(page), $"[{size}] home page: nothing sticks out to the side");
        await run.ScreenshotAsync(page, $"3-home-{size}.png");

        // 4. Reload: still logged in, and the login page is not shown, not even for a moment.
        var visitedLoginPage = false;
        page.FrameNavigated += (_, frame) =>
        {
            if (frame == page.MainFrame && new Uri(frame.Url).AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase))
            {
                visitedLoginPage = true;
            }
        };
        await page.ReloadAsync();
        await shownName.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(new Uri(page.Url).AbsolutePath == "/", $"[{size}] after a reload the app is still on the home page");
        run.Check(!visitedLoginPage, $"[{size}] the login page was not shown during the reload");
        run.Check(string.Equals(await shownName.InnerTextAsync(), userName, StringComparison.OrdinalIgnoreCase), $"[{size}] after a reload the top bar still shows the user name");
        await run.ScreenshotAsync(page, $"4-after-reload-{size}.png");

        // 5. The app gets new tokens by itself before the old access token ends (desktop only: it has to wait).
        if (waitForAutoRefresh)
        {
            await CheckAutomaticRefreshAsync(run, page, size, shownName);
        }

        // 6. Log out: back to the login page, tokens deleted, and the server no longer accepts the old refresh token.
        var refreshTokenBeforeLogout = await ReadSavedTokensAsync(page);
        run.Check(refreshTokenBeforeLogout is not null, $"[{size}] the saved tokens can be read before logging out");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log out" }).ClickAsync();
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 15_000 });
        await form.WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        run.Check(true, $"[{size}] Log out goes to the login page");
        run.Check(await page.EvaluateAsync<bool>($"() => localStorage.getItem('{TokenKey}') === null"), $"[{size}] the tokens are deleted after logging out");
        await page.ReloadAsync();
        await form.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(new Uri(page.Url).AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase), $"[{size}] after logging out and reloading, the app stays on the login page");
        await run.ScreenshotAsync(page, $"5-after-logout-{size}.png");

        if (refreshTokenBeforeLogout is not null)
        {
            using var plainHttp = new HttpClient();
            using var answer = await plainHttp.PostAsJsonAsync(
                run.Url("/api/v1/auth/refresh"), new { refreshToken = refreshTokenBeforeLogout.RefreshToken });
            run.Check(answer.StatusCode == HttpStatusCode.Unauthorized, $"[{size}] the old refresh token is refused after logging out (got {(int)answer.StatusCode})");
        }

        // 7. The server cannot be reached: a clear message and "Try again" (the request is blocked in the browser).
        await page.RouteAsync("**/api/v1/server/info", route => route.AbortAsync());
        await page.ReloadAsync();
        var tryAgain = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Try again" });
        await tryAgain.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        var heading = await page.Locator("h1").InnerTextAsync();
        run.Check(heading == "Cannot reach the server", $"[{size}] with the server blocked the app says \"{heading}\"");
        run.Check(await HasNoSidewaysScrollAsync(page), $"[{size}] cannot-reach page: nothing sticks out to the side");
        await run.ScreenshotAsync(page, $"6-cannot-reach-server-{size}.png");

        await page.UnrouteAsync("**/api/v1/server/info");
        await tryAgain.ClickAsync();
        await form.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(true, $"[{size}] after \"Try again\" (server reachable again) the app continues with the login page");
    }

    /// <summary>
    /// Waits for the app to call /auth/refresh by itself. Checks that it answered 200, that it came before the old
    /// access token ended, that localStorage holds a new pair, and that a reload still shows the home page.
    /// </summary>
    private static async Task CheckAutomaticRefreshAsync(CheckRun run, IPage page, string size, ILocator shownName)
    {
        var before = await ReadSavedTokensAsync(page);
        if (before is null)
        {
            run.Check(false, $"[{size}] the saved tokens can be read (needed for the automatic refresh step)");
            return;
        }

        if (before.Lifetime > LongestWaitedToken)
        {
            run.Skip($"[{size}] automatic refresh: the access token lives {before.Lifetime.TotalMinutes:0.#} minutes. "
                + "Start the server with --Auth:AccessTokenMinutes 1 to test it");
            return;
        }

        var wait = before.RefreshAtUtc - DateTimeOffset.UtcNow;
        wait = wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        run.Note($"the access token lives {before.Lifetime.TotalSeconds:0} s: waiting about {wait.TotalSeconds:0} s for the app to refresh by itself...");

        IResponse refreshAnswer;
        try
        {
            refreshAnswer = await page.WaitForResponseAsync(
                response => response.Url.EndsWith("/api/v1/auth/refresh", StringComparison.Ordinal) && response.Request.Method == "POST",
                new PageWaitForResponseOptions { Timeout = (float)(wait + TimeSpan.FromSeconds(30)).TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            run.Check(false, $"[{size}] the app refreshed the tokens by itself (it did not within {(wait + TimeSpan.FromSeconds(30)).TotalSeconds:0} s)");
            return;
        }

        var arrived = DateTimeOffset.UtcNow;
        run.Check(refreshAnswer.Status == 200, $"[{size}] the app refreshed the tokens by itself and the server answered {refreshAnswer.Status}");
        run.Check(arrived < before.ExpiresAtUtc, $"[{size}] the refresh came before the old access token ended ({(before.ExpiresAtUtc - arrived).TotalSeconds:0} s early)");

        // The app saves the new pair a moment after the answer arrives.
        try
        {
            await page.WaitForFunctionAsync(
                $"(oldToken) => {{ const t = JSON.parse(localStorage.getItem('{TokenKey}') || 'null'); return !!t && t.AccessToken !== oldToken; }}",
                before.AccessToken,
                new PageWaitForFunctionOptions { Timeout = 10_000 });
        }
        catch (TimeoutException)
        {
            // Judged below: the saved pair is still the old one.
        }

        var after = await ReadSavedTokensAsync(page);
        run.Check(after is not null && after.AccessToken != before.AccessToken, $"[{size}] localStorage holds a new access token");
        run.Check(after is not null && after.RefreshToken != before.RefreshToken, $"[{size}] localStorage holds a new refresh token (the old one worked only once)");

        // The new pair really works: after a reload the person is still logged in.
        await page.ReloadAsync();
        await shownName.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(new Uri(page.Url).AbsolutePath == "/", $"[{size}] after the automatic refresh and a reload the app is still on the home page");
    }

    /// <summary>The token pair saved in localStorage, or null when there is none. Never print what it returns.</summary>
    private static async Task<SavedTokens?> ReadSavedTokensAsync(IPage page)
    {
        var json = await page.EvaluateAsync<string?>($"() => localStorage.getItem('{TokenKey}')");
        return SavedTokens.TryParse(json, out var tokens) ? tokens : null;
    }

    /// <summary>True when the page is not wider than the screen (no sideways scrolling, which is a common problem on phones).</summary>
    private static Task<bool> HasNoSidewaysScrollAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth");
}
