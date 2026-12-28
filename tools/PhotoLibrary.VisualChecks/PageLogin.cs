using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks;

/// <summary>Logs in through the login page, like a person does. The dev login is typed into the page and never printed.</summary>
public static class PageLogin
{
    /// <summary>
    /// Opens the app, logs in with the dev login and waits until the top bar shows the user name.
    /// <paramref name="server"/>: another server than the one of the run (check 2.4's Release server); null = the run's server.
    /// <paramref name="login"/>: another person than the dev login (a made-up one on a check's own server).
    /// </summary>
    public static async Task LoginAsync(CheckRun run, IPage page, Uri? server = null, DevCredentials? login = null)
    {
        login ??= run.Credentials;
        await page.GotoAsync(server is null ? run.Url("/") : new Uri(server, "/").AbsoluteUri);
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });

        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(login.UserName);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(login.Password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();

        await page.GetByTestId("user-name").WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
    }
}
