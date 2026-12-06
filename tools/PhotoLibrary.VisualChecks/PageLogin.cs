using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks;

/// <summary>Logs in through the login page, like a person does. The dev login is typed into the page and never printed.</summary>
public static class PageLogin
{
    /// <summary>Opens the app, logs in with the dev login and waits until the top bar shows the user name.</summary>
    public static async Task LoginAsync(CheckRun run, IPage page)
    {
        await page.GotoAsync(run.Url("/"));
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });

        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(run.Credentials.UserName);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(run.Credentials.Password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();

        await page.GetByTestId("user-name").WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
    }
}
