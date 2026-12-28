using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.10b: the admin's recovery code and "Forgot password?" in the web app, at desktop and phone size. It runs LAST in Part A:
/// it changes the admin's password and signs out the admin's logins (the check's own small server only, never .devdata).
/// </summary>
public sealed partial class FamilyAccountsCheck
{
    private static readonly Regex CodeShape = new("^[0-9A-Z]{4}(-[0-9A-Z]{4}){4}$");

    private async Task RecoveryAsync(CancellationToken token)
    {
        var run = _run;
        const string tag = "[recovery]";
        run.ExpectErrorAnswer("/api/v1/auth/recover", 400); // a wrong code on purpose
        run.ExpectErrorAnswer("/api/v1/admin/recovery-code", 400); // a wrong current password on purpose
        run.ExpectErrorAnswer("/api/v1/auth/me", 401); // the old admin browser after the recovery
        run.ExpectErrorAnswer("/api/v1/auth/refresh", 401);
        run.ExpectErrorAnswer("/api/v1/admin/users", 401);

        // ---- the admin makes a new code on the Password page ----
        var admin = await run.NewPageAsync(1280, 800);
        await LoginPageAsync(admin, _admin);
        await admin.GotoAsync(Url("/account/password"));
        await admin.GetByTestId("recovery-card").WaitForAsync(Opts);
        var status = await admin.GetByTestId("recovery-status").InnerTextAsync();
        run.Check(status.StartsWith("You made your recovery code on", StringComparison.Ordinal),
            $"{tag} the admin's Password page has the Recovery code card, and it says when the code was made (the setup made the first): \"{status}\"");
        await admin.GetByTestId("recovery-new").ClickAsync();
        await admin.GetByTestId("recovery-current-password").FillAsync("not the password");
        await admin.GetByTestId("recovery-make").ClickAsync();
        await admin.GetByTestId("recovery-password-error").WaitForAsync(Opts);
        run.Check(await admin.GetByTestId("recovery-code").CountAsync() == 0, $"{tag} a wrong current password makes no code and says so");
        await admin.GetByTestId("recovery-current-password").FillAsync(_admin.Password);
        await admin.GetByTestId("recovery-make").ClickAsync();
        await admin.GetByTestId("recovery-code").WaitForAsync(Opts);
        var madeCode = (await admin.GetByTestId("recovery-code").InnerTextAsync()).Trim();
        run.Check(CodeShape.IsMatch(madeCode), $"{tag} the right password shows a new code in 5 groups of 4");
        run.Check(await admin.GetByTestId("recovery-close").IsDisabledAsync(), $"{tag} \"Done\" is off until \"I have written the code down\" is ticked");
        await run.ScreenshotAsync(admin, "R1-new-recovery-code-desktop.png", fullPage: true);
        await admin.GetByTestId("recovery-written").CheckAsync();
        await admin.GetByTestId("recovery-close").ClickAsync();
        await admin.GetByTestId("recovery-code").WaitForAsync(Gone);
        run.Check(!(await admin.ContentAsync()).Contains(madeCode, StringComparison.Ordinal), $"{tag} after \"Done\" the code is not on the page any more");

        // ---- a member stays logged in through all of it ----
        var member = await run.NewPageAsync(1280, 800);
        await LoginPageAsync(member, _member);

        // ---- "Forgot password?" from the login page, in a new browser ----
        var page = await run.NewPageAsync(1280, 800);
        var requests = new List<string>();
        page.Request += (_, request) => requests.Add(request.Url);
        await page.GotoAsync(Url("/login"));
        await page.GetByTestId("forgot-password-link").ClickAsync();
        await page.WaitForURLAsync("**/forgot-password", new PageWaitForURLOptions { Timeout = 30_000 });
        await page.GetByTestId("forgot-admin-ways").WaitForAsync(Opts);
        var words = await page.InnerTextAsync("main, body");
        run.Check(words.Contains("Ask the person who runs the server", StringComparison.Ordinal)
                  && words.Contains("Reset the admin password", StringComparison.Ordinal)
                  && words.Contains("recovery code", StringComparison.Ordinal),
            $"{tag} the login page's \"Forgot password?\" opens the page with both ways for the admin and \"ask the admin\" for the family");
        run.Check(!requests.Any(u => u.Contains("/api/v1/auth/recover", StringComparison.Ordinal)), $"{tag} nothing is sent before the form is sent");
        await run.ScreenshotAsync(page, "R2-forgot-password-desktop.png", fullPage: true);

        await FillForgotAsync(page, _admin.UserName, "0000-0000-0000-0000-0000", "a long new password 1");
        await page.GetByTestId("forgot-error").WaitForAsync(Opts);
        run.Check((await page.GetByTestId("forgot-error").InnerTextAsync()).Trim() == RecoveryTexts.NotRight,
            $"{tag} a wrong code: \"{RecoveryTexts.NotRight}\"");

        const string newPassword = "a long new password 1";
        await FillForgotAsync(page, _admin.UserName, madeCode.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal), newPassword);
        await page.GetByTestId("forgot-done").WaitForAsync(Opts);
        var nextCode = (await page.GetByTestId("recovery-code").InnerTextAsync()).Trim();
        run.Check(CodeShape.IsMatch(nextCode) && nextCode != madeCode,
            $"{tag} the right code (typed in small letters with spaces) sets the password and shows a NEW code");
        run.Check(await page.GetByTestId("forgot-go-to-login").IsDisabledAsync(), $"{tag} \"Go to login\" is off until the new code is written down");
        await run.ScreenshotAsync(page, "R3-new-code-after-recovery-desktop.png", fullPage: true);
        await page.GetByTestId("recovery-written").CheckAsync();
        await page.GetByTestId("forgot-go-to-login").ClickAsync();
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });
        _admin = DevCredentials.Create(_admin.UserName, newPassword);
        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(_admin.UserName);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(_admin.Password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await page.GetByTestId("user-name").WaitForAsync(Opts);
        run.Check(true, $"{tag} the admin logs in with the new password");

        using (var reused = await _anonymous.PostAsJsonAsync("api/v1/auth/recover",
                   new RecoverRequest { UserName = _admin.UserName, RecoveryCode = madeCode, NewPassword = "another long password" }, token))
        {
            run.Check(reused.StatusCode == HttpStatusCode.BadRequest, $"{tag} the used code does not work a second time");
        }

        // ---- the old admin browser is signed out; the member is not ----
        await admin.GotoAsync(Url("/admin/users"));
        await StepAsync(run, $"{tag} the admin's OLD browser is sent to the login page", async () =>
        {
            await admin.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 60_000 });
            return true;
        });
        await member.ReloadAsync();
        await member.GetByTestId("user-name").WaitForAsync(Opts);
        run.Check(member.Url.Contains("/login", StringComparison.Ordinal) == false, $"{tag} the member's browser is still logged in");

        // ---- phone size: the page fits, and the next code works too ----
        var phone = await run.NewPageAsync(390, 844, isMobile: true);
        await phone.GotoAsync(Url("/login"));
        await phone.GetByTestId("forgot-password-link").TapAsync();
        await phone.GetByTestId("forgot-admin-ways").WaitForAsync(Opts);
        var linkBox = await phone.GetByTestId("forgot-back-to-login").BoundingBoxAsync();
        run.Check(await NothingSticksOutAsync(phone) && linkBox is { Height: >= 44 }, $"{tag} [phone] the page has no sideways scroll and its links are big enough for a finger");
        await run.ScreenshotAsync(phone, "R4-forgot-password-phone.png", fullPage: true);
        const string phonePassword = "a long new password 2";
        await FillForgotAsync(phone, _admin.UserName, nextCode, phonePassword, tap: true);
        await phone.GetByTestId("forgot-done").WaitForAsync(Opts);
        run.Check(await NothingSticksOutAsync(phone), $"{tag} [phone] the new code fits on the screen");
        await run.ScreenshotAsync(phone, "R5-new-code-phone.png", fullPage: true);
        _admin = DevCredentials.Create(_admin.UserName, phonePassword);
        using (var login = await _anonymous.PostAsJsonAsync("api/v1/auth/login",
                   new LoginRequest { UserName = _admin.UserName, Password = _admin.Password, DeviceName = "Check" }, token))
        {
            run.Check(login.StatusCode == HttpStatusCode.OK, $"{tag} [phone] the recovery at phone size set the password too");
        }

        var log = await ReadServerLogAsync(token);
        run.Check(log.Contains("was set with the recovery code", StringComparison.Ordinal)
                  && !new[] { madeCode, nextCode }.Any(c => log.Replace("-", "", StringComparison.Ordinal).Contains(c.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))
                  && !log.Contains(newPassword, StringComparison.Ordinal),
            $"{tag} the server log names each recovery and never holds a code or a password");
    }

    private static async Task FillForgotAsync(IPage page, string userName, string code, string password, bool tap = false)
    {
        await page.GetByTestId("forgot-user-name").FillAsync(userName);
        await page.GetByTestId("forgot-code").FillAsync(code);
        await page.GetByTestId("forgot-new-password").FillAsync(password);
        await page.GetByTestId("forgot-repeat-password").FillAsync(password);
        if (tap)
        {
            await page.GetByTestId("forgot-submit").TapAsync();
        }
        else
        {
            await page.GetByTestId("forgot-submit").ClickAsync();
        }
    }

    /// <summary>Every file of the check server's log (a new one starts at midnight). The server keeps them open, so they are read shared.</summary>
    private async Task<string> ReadServerLogAsync(CancellationToken token)
    {
        var text = new System.Text.StringBuilder();
        foreach (var file in Directory.GetFiles(Path.Combine(_copyFolder, "logs"), "photolibrary-*.log"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            text.Append(await reader.ReadToEndAsync(token));
        }

        return text.ToString();
    }

    private static async Task<bool> StepAsync(CheckRun run, string step, Func<Task<bool>> action)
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
        return ok;
    }
}
