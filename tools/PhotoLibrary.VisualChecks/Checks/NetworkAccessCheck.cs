using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.2f: the web app works through the computer's network address (what a phone on the home Wi-Fi uses),
/// not only through localhost. On plain http to a network address the browser has no <c>navigator.locks</c>, so
/// this check makes sure that login and the automatic refresh still work without it, also with two tabs open.
/// <para>
/// Run it with the server started as <c>--Auth:AccessTokenMinutes 1</c> and with
/// <c>--server http://&lt;network address from the server log&gt;:5080</c>.
/// Traffic from this computer to its own address does not pass the Windows Firewall, so only a real phone
/// tests the firewall rule.
/// </para>
/// </summary>
public sealed class NetworkAccessCheck : IVisualCheck
{
    private const string TokenKey = "photolibrary.tokens";
    private static readonly TimeSpan LongestWaitedToken = TimeSpan.FromMinutes(3);

    public string Name => "2.2f";

    public string Description =>
        "Phone access: all of check 2.2 through the network address (no navigator.locks), plus two tabs through one refresh";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        // 1. This only means something through the network address.
        run.Check(!run.Server.IsLoopback, $"The server address is a network address, not localhost (host: {run.Server.Host})");
        if (run.Server.IsLoopback)
        {
            run.Note("Use the address from the server log, for example --server http://192.168.1.20:5080");
            return;
        }

        // 2. The browser really has no navigator.locks here (plain http, not localhost).
        var probe = await run.NewPageAsync();
        await probe.GotoAsync(run.Url("/"));
        await probe.Locator("form.login-form").WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(!await probe.EvaluateAsync<bool>("() => window.isSecureContext"), "The page is not a secure context (plain http)");
        run.Check(await probe.EvaluateAsync<bool>("() => typeof navigator.locks === 'undefined'"), "navigator.locks is not available, so the no-lock path is tested");

        // 3. Everything check 2.2 does, through the network address.
        await WebShellCheck.RunStepsAsync(run);

        // 4. Two tabs of one browser, through one automatic refresh.
        await CheckTwoTabsAsync(run);

        run.CheckBrowserErrors();
    }

    private static async Task CheckTwoTabsAsync(CheckRun run)
    {
        var tab1 = await run.NewPageAsync();
        await tab1.GotoAsync(run.Url("/"));
        await tab1.Locator("form.login-form").WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        await tab1.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(run.Credentials.UserName);
        await tab1.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(run.Credentials.Password);
        await tab1.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        var name1 = tab1.GetByTestId("user-name");
        await name1.WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });

        // Tab 2 shares localStorage with tab 1: it is logged in without typing anything.
        var tab2 = await run.NewTabAsync(tab1);
        await tab2.GotoAsync(run.Url("/"));
        var name2 = tab2.GetByTestId("user-name");
        await name2.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(true, "[two tabs] the second tab is logged in at once (the tokens are shared through localStorage)");

        var before = await ReadSavedTokensAsync(tab1);
        if (before is null)
        {
            run.Check(false, "[two tabs] the saved tokens can be read");
            return;
        }

        if (before.Lifetime > LongestWaitedToken)
        {
            run.Skip($"[two tabs] the access token lives {before.Lifetime.TotalMinutes:0.#} minutes. Start the server with --Auth:AccessTokenMinutes 1 to test it");
            return;
        }

        // Count what each tab sends to /auth/refresh.
        var refreshAnswers = new List<int>();
        void Count(object? _, IResponse response)
        {
            if (response.Url.EndsWith("/api/v1/auth/refresh", StringComparison.Ordinal) && response.Request.Method == "POST")
            {
                lock (refreshAnswers)
                {
                    refreshAnswers.Add(response.Status);
                }
            }
        }

        tab1.Response += Count;
        tab2.Response += Count;

        var wait = before.RefreshAtUtc - DateTimeOffset.UtcNow;
        wait = wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        run.Note($"the access token lives {before.Lifetime.TotalSeconds:0} s: waiting about {wait.TotalSeconds:0} s plus the tabs' random extra time for the refresh...");

        try
        {
            await tab1.WaitForFunctionAsync(
                $"(oldToken) => {{ const t = JSON.parse(localStorage.getItem('{TokenKey}') || 'null'); return !!t && t.AccessToken !== oldToken; }}",
                before.AccessToken,
                new PageWaitForFunctionOptions { Timeout = (float)(wait + TimeSpan.FromSeconds(30)).TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            run.Check(false, "[two tabs] one of the tabs refreshed the tokens by itself (nothing happened in time)");
            return;
        }

        // The other tab's timer fires up to a quarter of the last 20 % later (3 s for a 1-minute token): let it.
        var extra = TimeSpan.FromSeconds(before.Lifetime.TotalSeconds * 0.2 * 0.25 + 3);
        await Task.Delay(extra);

        int[] answers;
        lock (refreshAnswers)
        {
            answers = [.. refreshAnswers];
        }

        run.Check(answers.Length == 1 && answers[0] == 200, $"[two tabs] exactly one refresh reached the server and it answered 200 (refreshes: {answers.Length})");

        // Both tabs still work with the new pair.
        await tab1.ReloadAsync();
        await tab2.ReloadAsync();
        await name1.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        await name2.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        run.Check(new Uri(tab1.Url).AbsolutePath == "/" && new Uri(tab2.Url).AbsolutePath == "/", "[two tabs] after the refresh and a reload both tabs are still logged in");

        // Tidy up: log out (revokes the device on the server).
        await tab1.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log out" }).ClickAsync();
        await tab1.WaitForURLAsync(new Regex("/login"), new PageWaitForURLOptions { Timeout = 15_000 });
    }

    private static async Task<SavedTokens?> ReadSavedTokensAsync(IPage page)
    {
        var json = await page.EvaluateAsync<string?>($"() => localStorage.getItem('{TokenKey}')");
        return SavedTokens.TryParse(json, out var tokens) ? tokens : null;
    }
}
