using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.2: the web app shell. Opens the app without a login (goes to the login page), tries a wrong password,
/// logs in (home page with the user name), and logs out. At desktop and phone size, in a fresh browser each.
/// The dev login is typed into the page and never printed.
/// </summary>
public sealed class WebShellCheck : IVisualCheck
{
    private const string TokenKey = "photolibrary.tokens";
    private const string WrongPassword = "this-is-not-the-password-1";

    public string Name => "2.2";

    public string Description => "Web app shell: login page, wrong password message, home page with the user name, log out (desktop and phone)";

    public async Task RunAsync(CheckRun run, DevApi api, CancellationToken cancellationToken)
    {
        await CheckSizeAsync(run, "desktop", width: 1280, height: 800, isMobile: false);
        await CheckSizeAsync(run, "phone", width: 390, height: 844, isMobile: true);
        run.CheckBrowserErrors();
    }

    private static async Task CheckSizeAsync(CheckRun run, string size, int width, int height, bool isMobile)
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

        // 4. Log out: back to the login page, tokens deleted.
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log out" }).ClickAsync();
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 15_000 });
        await form.WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        run.Check(true, $"[{size}] Log out goes to the login page");
        run.Check(await page.EvaluateAsync<bool>($"() => localStorage.getItem('{TokenKey}') === null"), $"[{size}] the tokens are deleted after logging out");
        await run.ScreenshotAsync(page, $"4-after-logout-{size}.png");
    }

    /// <summary>True when the page is not wider than the screen (no sideways scrolling, which is a common problem on phones).</summary>
    private static Task<bool> HasNoSidewaysScrollAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth");
}
