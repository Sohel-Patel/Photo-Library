using System.Net;
using System.Net.Http.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks.Checks;

public sealed partial class FamilyAccountsCheck
{
    private const string Tag = "[desktop]";

    private async Task DesktopAsync(CancellationToken token)
    {
        var run = _run;
        // Answers that are refused on purpose (a member that was turned off, wrong passwords, short passwords, delete that is blocked).
        run.ExpectErrorAnswer("/api/v1/auth/me", 401);
        run.ExpectErrorAnswer("/api/v1/auth/refresh", 401);
        run.ExpectErrorAnswer("/api/v1/timeline", 401);
        run.ExpectErrorAnswer("/api/v1/assets", 401);
        run.ExpectErrorAnswer("/api/v1/trash", 401);
        run.ExpectErrorAnswer("/api/v1/auth/login", 403);
        run.ExpectErrorAnswer("/api/v1/auth/login", 401);
        run.ExpectErrorAnswer("/api/v1/auth/password", 400);
        run.ExpectErrorAnswer("/api/v1/admin/users", 400);
        run.ExpectErrorAnswer("/api/v1/admin/users", 409);

        var admin = await run.NewPageAsync(1280, 800);
        await LoginPageAsync(admin, _admin);

        await TopBarAndRedirectsAsync(admin);
        await ListNumbersAsync(admin, phone: false);
        await QuotaAsync(admin);
        var memberPage = await TurnOffAndOnAsync(admin);
        await SignOutAsync(admin);
        await ResetPasswordAsync(admin);
        await DeleteRulesAsync(admin);
        await ReportAsync(admin);
        await ConnectionsAsync(admin, token); // task 5.4g
        await AdminHasNoPhotosAsync(admin);
        await MemberSidesAsync(memberPage);
        await AdminPasswordPageAsync(admin);
        await InvitesDesktopAsync(admin, token);
    }

    // ---- 1. the admin's top bar and where Photos / Trash / Connect a phone lead ----

    private async Task TopBarAndRedirectsAsync(IPage page)
    {
        var run = _run;
        await page.GetByTestId("users-table").WaitForAsync(Opts);
        run.Check(page.Url.EndsWith("/admin/users", StringComparison.Ordinal), $"{Tag} after login the admin lands on /admin/users");
        run.Check(await page.GetByTestId("nav-users").IsVisibleAsync() && await page.GetByTestId("nav-report").IsVisibleAsync()
                  && await page.GetByTestId("nav-password").IsVisibleAsync(),
            $"{Tag} the admin's top bar shows Users, Report and Password");
        run.Check(await page.GetByTestId("nav-photos").CountAsync() == 0 && await page.GetByTestId("nav-trash").CountAsync() == 0
                  && await page.GetByTestId("nav-connect-phone").CountAsync() == 0,
            $"{Tag} the admin's top bar has no Photos, Trash or \"Connect a phone\"");
        run.Check((await page.GetByTestId("user-name").InnerTextAsync()).Trim() == _admin.UserName, $"{Tag} the top bar names the admin");

        foreach (var path in new[] { "/", "/trash", "/connect-phone" })
        {
            await page.GotoAsync(Url(path));
            await page.WaitForURLAsync("**/admin/users", new PageWaitForURLOptions { Timeout = 30_000 });
            await page.GetByTestId("users-table").WaitForAsync(Opts);
            var photoPage = await page.Locator(".timeline-grid, [data-testid=show-qr], .trash-grid").CountAsync();
            run.Check(photoPage == 0, $"{Tag} {path} sends the admin to /admin/users and draws nothing of the photo pages");
        }

        await run.ScreenshotAsync(page, "A1-users-desktop.png", fullPage: true);
    }

    // ---- 2. the list: numbers equal what was uploaded and what the API says ----

    private async Task ListNumbersAsync(IPage page, bool phone)
    {
        var run = _run;
        var tag = phone ? "[phone]" : Tag;
        await page.GetByTestId(phone ? "users-cards" : "users-table").WaitForAsync(Opts);
        var api = await ApiUsersAsync();
        run.Check(api.Count == 4 && api[0].Role == Roles.Admin, $"{tag} the API lists 4 accounts, the admin first: {string.Join(", ", api.Select(u => u.UserName))}");

        var me = api.Single(u => u.UserName == _member.UserName);
        var anna = api.Single(u => u.UserName == _anna.UserName);
        var ben = api.Single(u => u.UserName == _ben.UserName);
        var hasVideo = _uploadedNames.Any(n => n.EndsWith(".mp4", StringComparison.Ordinal));
        run.Check(me.PhotoCount == 2 && me.VideoCount == (hasVideo ? 1 : 0) && me.TrashCount == 1,
            $"{tag} the dev user: 3 photos uploaded and 1 in the trash gives 2 photos, {(hasVideo ? 1 : 0)} video, 1 in the trash (API: {me.PhotoCount}/{me.VideoCount}/{me.TrashCount})");
        run.Check(anna is { PhotoCount: 2, VideoCount: 0, TrashCount: 0 } && ben is { PhotoCount: 0, VideoCount: 0, TrashCount: 0 },
            $"{tag} check-anna has 2 photos, check-ben nothing");
        run.Check(me.UsedBytes == BytesOf("Mia-") && anna.UsedBytes == BytesOf("Anna-") && ben.UsedBytes == 0,
            $"{tag} the storage used equals the sum of the uploaded file sizes ({me.UsedBytes} and {anna.UsedBytes} bytes; the trash counts too)");
        run.Check(me.LastSeenUtc is not null && me.PhoneCount >= 1 && anna.LastSeenUtc is not null,
            $"{tag} the members that logged in have a \"last seen\" and at least one phone");
        run.Check(api.All(u => u.Enabled), $"{tag} every account is on");

        var p = phone ? "card" : "row";
        foreach (var user in api)
        {
            var item = Item(page, user.UserName, phone);
            await item.WaitForAsync(Opts);
            if (user.Role == Roles.Admin)
            {
                if (!phone)
                {
                    var dashes = (await item.GetByTestId("row-photos").InnerTextAsync()).Trim() == "-" && (await item.GetByTestId("row-used").InnerTextAsync()).Trim() == "-"
                                 && (await item.GetByTestId("row-quota").InnerTextAsync()).Trim() == "-";
                    run.Check(dashes, $"{tag} the admin's row has dashes where a member has numbers (the admin has no library) and no actions");
                }

                run.Check(await item.GetByTestId("admin-no-actions").CountAsync() == 1 && await item.GetByTestId($"{(phone ? "card" : "table")}-menu-button").CountAsync() == 0,
                    $"{tag} the admin's {(phone ? "card" : "row")} offers no actions");
                continue;
            }

            var photos = (await item.GetByTestId($"{p}-photos").InnerTextAsync()).Trim();
            var videos = (await item.GetByTestId($"{p}-videos").InnerTextAsync()).Trim();
            var trash = (await item.GetByTestId($"{p}-trash").InnerTextAsync()).Trim();
            var used = (await item.GetByTestId($"{p}-used").InnerTextAsync()).Trim();
            var quota = (await item.GetByTestId($"{p}-quota").InnerTextAsync()).Trim();
            var phones = (await item.GetByTestId($"{p}-phones").InnerTextAsync()).Trim();
            var seen = (await item.GetByTestId($"{p}-seen").InnerTextAsync()).Trim();
            run.Check(photos == user.PhotoCount.ToString() && videos == user.VideoCount.ToString() && trash == user.TrashCount.ToString(),
                $"{tag} {user.UserName}: the page shows {photos} photos, {videos} videos, {trash} in the trash (same as the API)");
            run.Check(SizeTextMatches(used, user.UsedBytes), $"{tag} {user.UserName}: the page shows storage used \"{used}\" for {user.UsedBytes} bytes");
            run.Check(quota == "No limit" && phones == user.PhoneCount.ToString(), $"{tag} {user.UserName}: no limit yet, {phones} phone(s), last seen \"{seen}\"");
        }

        var overview = (await _adminApi.GetFromJsonAsync<AdminOverviewResponse>("api/v1/admin/overview"))!;
        run.Check(overview.AccountCount == 4 && overview.TotalUsedBytes == me.UsedBytes + anna.UsedBytes,
            $"{tag} the numbers at the top: total used {overview.TotalUsedBytes} bytes, {overview.AccountCount} accounts");
        var usedText = (await page.GetByTestId("overview-used").InnerTextAsync()).Trim();
        run.Check(SizeTextMatches(usedText, overview.TotalUsedBytes) && (await page.GetByTestId("overview-accounts").InnerTextAsync()).Trim() == "4",
            $"{tag} the line at the top shows \"{usedText}\" used and 4 accounts");
        run.Check(await NothingSticksOutAsync(page), $"{tag} nothing sticks out to the side");
    }

    // ---- 3. quota: set, lower than used, bad number, remove ----

    private async Task QuotaAsync(IPage page)
    {
        var run = _run;
        var annaBefore = await ApiUserAsync(_anna.UserName);
        await StartActionAsync(page, _anna.UserName, "action-quota", phone: false);
        run.Check((await page.GetByTestId("confirm-title").InnerTextAsync()).Contains(_anna.UserName, StringComparison.Ordinal)
                  && (await page.GetByTestId("confirm-message").InnerTextAsync()).Contains("uses", StringComparison.Ordinal),
            $"{Tag} the limit question names the account and what it uses now");
        await run.ScreenshotAsync(page, "A2-quota-dialog-desktop.png");

        // A bad number: the dialog stays open with words; nothing is sent.
        await page.GetByTestId("quota-none").UncheckAsync();
        await page.GetByTestId("quota-input").FillAsync("abc");
        await ConfirmAsync(page);
        await page.GetByTestId("dialog-error").WaitForAsync(Opts);
        run.Check((await page.GetByTestId("dialog-error").InnerTextAsync()).Contains("number of GB", StringComparison.Ordinal)
                  && await page.GetByTestId("confirm-dialog").IsVisibleAsync() && (await ApiUserAsync(_anna.UserName)).QuotaBytes is null,
            $"{Tag} a limit of \"abc\" is refused in the dialog with words, the dialog stays open and nothing changes");

        // Lower than used (about 100 KB): allowed, the page warns while typing and after saving.
        await page.GetByTestId("quota-input").FillAsync("0.000002");
        await page.GetByTestId("quota-warning").WaitForAsync(Opts);
        var warning = (await page.GetByTestId("quota-warning").InnerTextAsync()).Trim();
        run.Check(warning.Contains($"{_anna.UserName} already uses", StringComparison.Ordinal) && warning.Contains("more than", StringComparison.Ordinal),
            $"{Tag} a limit below what is used shows the warning while typing: \"{warning}\"");
        await ConfirmAsync(page);
        await WaitForDialogGoneAsync(page);
        var notice = await NoticeAsync(page);
        var after = await ApiUserAsync(_anna.UserName);
        run.Check(after.QuotaBytes is { } q && Math.Abs(q - 0.000002 * 1024 * 1024 * 1024) <= 1 && notice.Contains("already uses", StringComparison.Ordinal),
            $"{Tag} saved: the API says {after.QuotaBytes} bytes, the page says \"{notice}\"");
        // The notice comes BEFORE the page has read the list again (see WaitForTextAsync): on the faster published build the row was
        // still "No limit" when it was read at once. So the row gets up to 30 s to show the new limit.
        var rowQuota = await WaitForRowQuotaAsync(page, _anna.UserName, after.QuotaBytes);
        run.Check(after.QuotaBytes is { } stored && SizeTextMatches(rowQuota, stored), $"{Tag} the row shows the limit \"{rowQuota}\"");

        using var annaApi = await LoginAsync(_anna.UserName, _anna.Password);
        var status = await annaApi.GetFromJsonAsync<ServerStatusResponse>("api/v1/server/status");
        run.Check(status!.UserQuotaBytes == after.QuotaBytes && !status.UploadsAccepted && !string.IsNullOrWhiteSpace(status.Reason),
            $"{Tag} check-anna's own server/status shows the limit and no new uploads: \"{status.Reason}\"");
        run.Check(after.PhotoCount == annaBefore.PhotoCount && after.UsedBytes == annaBefore.UsedBytes,
            $"{Tag} nothing of check-anna's was deleted by the lower limit");
        await run.ScreenshotAsync(page, "A3-quota-saved-desktop.png");

        // Remove it with "No limit".
        await StartActionAsync(page, _anna.UserName, "action-quota", phone: false);
        run.Check(!await page.GetByTestId("quota-none").IsCheckedAsync() && await page.GetByTestId("quota-input").InputValueAsync() != "",
            $"{Tag} the dialog starts with the limit that is set");
        await page.GetByTestId("quota-none").CheckAsync();
        run.Check(await page.GetByTestId("quota-input").IsDisabledAsync(), $"{Tag} \"No limit\" switches the number field off");
        await ConfirmAsync(page);
        await WaitForDialogGoneAsync(page);
        await NoticeAsync(page);
        await WaitForTextAsync(Item(page, _anna.UserName, false).GetByTestId("row-quota"), "No limit"); // the notice shows before the list is read again
        run.Check((await ApiUserAsync(_anna.UserName)).QuotaBytes is null
                  && (await Item(page, _anna.UserName, false).GetByTestId("row-quota").InnerTextAsync()).Trim() == "No limit",
            $"{Tag} \"No limit\" removes it: the API and the row say no limit");
        status = await annaApi.GetFromJsonAsync<ServerStatusResponse>("api/v1/server/status");
        run.Check(status!.UserQuotaBytes is null && status.UploadsAccepted, $"{Tag} check-anna can upload again");
    }

    /// <summary>A client of one account of the check's server, logged in (a made-up phone).</summary>
    private async Task<HttpClient> LoginAsync(string userName, string password)
    {
        var http = new HttpClient { BaseAddress = _server };
        await DevApi.LoginAsync(http, DevCredentials.Create(userName, password), CancellationToken.None);
        return http;
    }

    // ---- 4. turn off and on; the member's open page ----

    private async Task<IPage> TurnOffAndOnAsync(IPage admin)
    {
        var run = _run;
        var member = await run.NewPageAsync(1280, 800);
        await LoginPageAsync(member, _member);
        await member.GetByTestId("nav-trash").ClickAsync(); // the member's page is open and logged in
        await member.WaitForURLAsync("**/trash", new PageWaitForURLOptions { Timeout = 30_000 });
        run.Check(await member.GetByTestId("nav-users").CountAsync() == 0 && await member.GetByTestId("nav-photos").IsVisibleAsync(),
            $"{Tag} the member's page is open and shows the member's own top bar (no Users or Report)");

        // Cancel first: nothing changes.
        await StartActionAsync(admin, _member.UserName, "action-turn-off", phone: false);
        var title = await admin.GetByTestId("confirm-title").InnerTextAsync();
        var message = await admin.GetByTestId("confirm-message").InnerTextAsync();
        run.Check(title == $"Turn off {_member.UserName}?" && message.Contains("The photos are kept.", StringComparison.Ordinal) && message.Contains("signed out", StringComparison.Ordinal),
            $"{Tag} \"Turn off\" asks first: \"{title}\" and says the photos are kept");
        await admin.GetByTestId("confirm-cancel").ClickAsync();
        await WaitForDialogGoneAsync(admin);
        run.Check((await ApiUserAsync(_member.UserName)).Enabled, $"{Tag} Cancel changed nothing");

        await StartActionAsync(admin, _member.UserName, "action-turn-off", phone: false);
        await ConfirmAsync(admin);
        await WaitForDialogGoneAsync(admin);
        await NoticeAsync(admin);
        await WaitForTextAsync(Item(admin, _member.UserName, false).GetByTestId("row-status"), "Off"); // the notice shows before the list is read again
        run.Check(!(await ApiUserAsync(_member.UserName)).Enabled
                  && (await Item(admin, _member.UserName, false).GetByTestId("row-status").InnerTextAsync()).Trim() == "Off"
                  && await Item(admin, _member.UserName, false).GetAttributeAsync("data-state") == "off",
            $"{Tag} turned off: the API and the row say Off");
        await run.ScreenshotAsync(admin, "A4-turned-off-desktop.png", fullPage: true);
        await OpenMenuAsync(admin, _member.UserName, false);
        run.Check(await Item(admin, _member.UserName, false).GetByTestId("action-turn-on").IsVisibleAsync()
                  && await Item(admin, _member.UserName, false).GetByTestId("action-turn-off").CountAsync() == 0,
            $"{Tag} an account that is off offers \"Turn on\" instead of \"Turn off\"");

        // The member's open page: the next request ends in the login page with the words.
        var asked = DateTime.UtcNow;
        await member.GetByTestId("nav-photos").ClickAsync();
        await member.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 15_000 });
        await member.GetByTestId("login-notice").WaitForAsync(Opts);
        var notice = (await member.GetByTestId("login-notice").InnerTextAsync()).Trim();
        run.Check(notice == "This account is turned off. Ask the person who runs the server.",
            $"{Tag} the member's open page goes to the login page with \"{notice}\" ({(DateTime.UtcNow - asked).TotalSeconds:0.0} s after the next click)");
        await run.ScreenshotAsync(member, "A5-member-turned-off-login.png");

        // A right password still says the same; a wrong one says only "wrong password".
        await member.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(_member.UserName);
        await member.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(_member.Password);
        await member.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await member.Locator("form.login-form .error-box").WaitForAsync(Opts);
        run.Check((await member.Locator("form.login-form .error-box").InnerTextAsync()).Contains("turned off", StringComparison.Ordinal),
            $"{Tag} a right password of a turned-off account says \"turned off\"");
        await member.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync("not the password at all");
        await member.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await member.WaitForFunctionAsync("() => (document.querySelector('form.login-form .error-box')?.textContent || '').includes('Wrong')");
        run.Check(true, $"{Tag} a wrong password still says only \"Wrong user name or password\" (nobody learns who is turned off)");

        // Turn on again; the member logs in with the same password.
        await StartActionAsync(admin, _member.UserName, "action-turn-on", phone: false);
        await ConfirmAsync(admin);
        await WaitForDialogGoneAsync(admin);
        await NoticeAsync(admin);
        await WaitForTextAsync(Item(admin, _member.UserName, false).GetByTestId("row-status"), "On"); // the notice shows before the list is read again
        run.Check((await ApiUserAsync(_member.UserName)).Enabled && (await Item(admin, _member.UserName, false).GetByTestId("row-status").InnerTextAsync()).Trim() == "On",
            $"{Tag} turned on again: the API and the row say On");
        await member.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(_member.Password);
        await member.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await member.GetByTestId("user-name").WaitForAsync(Opts);
        run.Check(true, $"{Tag} the member logs in again with the same password");
        return member;
    }

    // ---- 5. sign out of all phones ----

    private async Task SignOutAsync(IPage admin)
    {
        var run = _run;
        using var phone1 = await LoginAsync(_anna.UserName, _anna.Password);
        using var secondLogin = await _anonymous.PostAsJsonAsync("api/v1/auth/login",
            new LoginRequest { UserName = _anna.UserName, Password = _anna.Password, DeviceName = "Second phone" });
        var second = await secondLogin.Content.ReadFromJsonAsync<TokenResponse>();
        var before = await ApiUserAsync(_anna.UserName);
        var memberPhonesBefore = (await ApiUserAsync(_member.UserName)).PhoneCount;
        await admin.ReloadAsync();
        await admin.GetByTestId("users-table").WaitForAsync(Opts);
        run.Check(before.PhoneCount >= 3 && (await Item(admin, _anna.UserName, false).GetByTestId("row-phones").InnerTextAsync()).Trim() == before.PhoneCount.ToString(),
            $"{Tag} check-anna has {before.PhoneCount} phones in the API and on the page");

        await StartActionAsync(admin, _anna.UserName, "action-sign-out", phone: false);
        run.Check((await admin.GetByTestId("confirm-title").InnerTextAsync()).Contains("out of all phones", StringComparison.Ordinal), $"{Tag} \"Sign out of all phones\" asks first");
        await ConfirmAsync(admin);
        await WaitForDialogGoneAsync(admin);
        var notice = await NoticeAsync(admin);
        var after = await ApiUserAsync(_anna.UserName);
        // The notice shows before the list is read again (the faster published build read the old "5" here once).
        await WaitForTextAsync(Item(admin, _anna.UserName, false).GetByTestId("row-phones"), "0");

        run.Check(notice == $"{_anna.UserName} is signed out of {before.PhoneCount} phones." && after.PhoneCount == 0
                  && (await Item(admin, _anna.UserName, false).GetByTestId("row-phones").InnerTextAsync()).Trim() == "0",
            $"{Tag} signed out: \"{notice}\", the API and the row now say 0 phones");
        using var refresh = await _anonymous.PostAsJsonAsync("api/v1/auth/refresh", new RefreshRequest { RefreshToken = second!.RefreshToken });
        run.Check(refresh.StatusCode == HttpStatusCode.Unauthorized, $"{Tag} a phone of check-anna cannot get new tokens any more ({(int)refresh.StatusCode})");
        using var oldAccess = await phone1.GetAsync("api/v1/server/status");
        run.Check(oldAccess.StatusCode == HttpStatusCode.Unauthorized, $"{Tag} an access token of check-anna stops at once ({(int)oldAccess.StatusCode})");
        using var login = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = _anna.Password, DeviceName = "After sign-out" });
        run.Check(login.StatusCode == HttpStatusCode.OK, $"{Tag} check-anna can log in again with the password");
        run.Check((await ApiUserAsync(_member.UserName)).PhoneCount == memberPhonesBefore, $"{Tag} another member's phones were not touched ({memberPhonesBefore} before and after)");
    }

    // ---- 6. reset password ----

    private async Task ResetPasswordAsync(IPage admin)
    {
        var run = _run;
        var oldPassword = _anna.Password;
        const string newPassword = "Anna-new-secret-77";
        await StartActionAsync(admin, _anna.UserName, "action-password", phone: false);
        await admin.GetByTestId("reset-new").FillAsync(newPassword);
        await admin.GetByTestId("reset-repeat").FillAsync("something else entirely");
        await ConfirmAsync(admin);
        await admin.GetByTestId("dialog-error").WaitForAsync(Opts);
        run.Check((await admin.GetByTestId("dialog-error").InnerTextAsync()).Trim() == "The two passwords are not the same."
                  && await admin.GetByTestId("confirm-dialog").IsVisibleAsync(),
            $"{Tag} two different passwords: \"not the same\", the dialog stays open");

        await admin.GetByTestId("reset-new").FillAsync("short");
        await admin.GetByTestId("reset-repeat").FillAsync("short");
        await ConfirmAsync(admin);
        await admin.WaitForFunctionAsync("() => [...document.querySelectorAll('[data-testid=dialog-error]')].some(e => e.textContent.includes('at least'))");
        run.Check(await admin.GetByTestId("confirm-dialog").IsVisibleAsync(), $"{Tag} a password that is too short is refused with the server's words, the dialog stays open");
        using var stillOld = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = oldPassword, DeviceName = "Check" });
        run.Check(stillOld.StatusCode == HttpStatusCode.OK, $"{Tag} nothing changed yet: the old password still works");
        await run.ScreenshotAsync(admin, "A6-reset-password-desktop.png");

        // Good passwords, sent with the Enter key.
        await admin.GetByTestId("reset-new").FillAsync(newPassword);
        await admin.GetByTestId("reset-repeat").FillAsync(newPassword);
        await admin.GetByTestId("reset-repeat").PressAsync("Enter");
        await WaitForDialogGoneAsync(admin);
        var notice = await NoticeAsync(admin);
        run.Check(notice == $"Tell {_anna.UserName} the new password. The phones of {_anna.UserName} are signed out." && !notice.Contains(newPassword, StringComparison.Ordinal),
            $"{Tag} the Enter key sets it; the page says \"{notice}\" and never shows the password");
        using var old = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = oldPassword, DeviceName = "Check" });
        using var good = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = newPassword, DeviceName = "Check" });
        run.Check(old.StatusCode == HttpStatusCode.Unauthorized && good.StatusCode == HttpStatusCode.OK,
            $"{Tag} the old password stops ({(int)old.StatusCode}) and the new one works ({(int)good.StatusCode})");
        _anna = DevCredentials.Create(_anna.UserName, newPassword);
        run.Check(!(await admin.ContentAsync()).Contains(newPassword, StringComparison.Ordinal), $"{Tag} the new password is nowhere in the page");
    }

    // ---- 7. delete: blocked while there are photos, allowed when empty ----

    private async Task DeleteRulesAsync(IPage admin)
    {
        var run = _run;
        foreach (var name in new[] { _member.UserName, _anna.UserName })
        {
            await OpenMenuAsync(admin, name, phone: false);
            var item = Item(admin, name, false);
            var user = await ApiUserAsync(name);
            var reason = (await item.GetByTestId("delete-reason").InnerTextAsync()).Trim();
            var expected = $"This account still has {user.PhotoCount + user.VideoCount + user.TrashCount} photos and videos ({user.TrashCount} in the trash). Turn it off instead.";
            run.Check(await item.GetByTestId("action-delete").IsDisabledAsync() && reason == expected,
                $"{Tag} {name}: \"Delete account\" is off and the page says \"{reason}\"");
            run.Check(!user.CanDelete && user.CannotDeleteReason == expected, $"{Tag} {name}: the API agrees (canDelete false, same words)");
            using var direct = await ApiAsync(HttpMethod.Delete, $"api/v1/admin/users/{user.Id:D}");
            run.Check(direct.StatusCode == HttpStatusCode.Conflict, $"{Tag} {name}: a direct DELETE call is refused with 409 ({(int)direct.StatusCode})");
        }

        await run.ScreenshotAsync(admin, "A7-delete-blocked-desktop.png", fullPage: true);

        // check-ben is empty: it can be deleted.
        await OpenMenuAsync(admin, _ben.UserName, phone: false);
        run.Check(await Item(admin, _ben.UserName, false).GetByTestId("action-delete").IsEnabledAsync() && await Item(admin, _ben.UserName, false).GetByTestId("delete-reason").CountAsync() == 0,
            $"{Tag} check-ben has nothing: \"Delete account\" is on");
        await Item(admin, _ben.UserName, false).GetByTestId("action-delete").ClickAsync();
        await admin.GetByTestId("confirm-dialog").WaitForAsync(Opts);
        run.Check((await admin.GetByTestId("confirm-title").InnerTextAsync()).Contains(_ben.UserName, StringComparison.Ordinal), $"{Tag} \"Delete account\" asks first");
        await ConfirmAsync(admin);
        await WaitForDialogGoneAsync(admin);
        await NoticeAsync(admin);
        await Item(admin, _ben.UserName, false).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = 30_000 });
        run.Check((await ApiUsersAsync()).All(u => u.UserName != _ben.UserName) && await Item(admin, _ben.UserName, false).CountAsync() == 0,
            $"{Tag} check-ben is deleted: gone from the API and from the page");
        using var login = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _ben.UserName, Password = _ben.Password, DeviceName = "Check" });
        run.Check(login.StatusCode == HttpStatusCode.Unauthorized, $"{Tag} check-ben cannot log in any more ({(int)login.StatusCode})");
    }

    // ---- 8. the report page: counts only ----

    private async Task ReportAsync(IPage admin)
    {
        var run = _run;
        await admin.GetByTestId("nav-report").ClickAsync();
        await admin.GetByTestId("report-totals").WaitForAsync(Opts);
        await admin.GetByTestId("report-users").WaitForAsync(Opts);
        var api = (await _adminApi.GetFromJsonAsync<LibraryReportResponse>("api/v1/admin/library-report"))!;
        run.Check(admin.Url.EndsWith("/admin/report", StringComparison.Ordinal) && (await admin.GetByTestId("report-assets").InnerTextAsync()).Trim() == api.Assets.ToString(),
            $"{Tag} the Report link opens /admin/report and shows {api.Assets} items (same as the API)");
        foreach (var user in api.PerUser)
        {
            var row = admin.Locator($"tr[data-testid=report-user-row][data-user='{user.UserName}']");
            var cells = await row.Locator("td").AllInnerTextsAsync();
            run.Check(cells[0] == user.Photos.ToString() && cells[1] == user.Videos.ToString() && cells[2] == user.InTrash.ToString() && SizeTextMatches(cells[3], user.Bytes),
                $"{Tag} report row of {user.UserName}: {string.Join(" | ", cells)} (API: {user.Photos}/{user.Videos}/{user.InTrash}, {user.Bytes} bytes)");
        }

        var everything = await admin.ContentAsync() + "\n" + await admin.Locator("body").InnerTextAsync();
        var leaked = _uploadedNames.Concat(["library/", "library\\", ".jpg", ".mp4", _firstAssetId.ToString("D"), "sig="])
            .Where(s => everything.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
        run.Check(leaked.Count == 0,
            $"{Tag} the report page holds no file name, no folder and no id of any photo (looked for {_uploadedNames.Count} names + 6 more){(leaked.Count == 0 ? "" : ": found " + string.Join(", ", leaked))}");
        await run.ScreenshotAsync(admin, "A8-report-desktop.png", fullPage: true);
        run.Check(await NothingSticksOutAsync(admin), $"{Tag} nothing sticks out to the side");

        await admin.GetByTestId("nav-users").ClickAsync();
        await admin.GetByTestId("users-table").WaitForAsync(Opts);
    }

    // ---- 9. the admin's token gets 403 for every photo address ----

    private async Task AdminHasNoPhotosAsync(IPage admin)
    {
        var run = _run;
        var token = _adminApi.DefaultRequestHeaders.Authorization!.Parameter!;
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token };
        var withoutSignature = new Uri(_server, _firstSignedLink).GetLeftPart(UriPartial.Path);
        var addresses = new[]
        {
            $"/api/v1/assets?month={_firstMonth}",
            "/api/v1/timeline/buckets",
            "/api/v1/trash",
            $"/api/v1/assets/{_firstAssetId:D}/thumbnail",
            $"/api/v1/assets/{_firstAssetId:D}/original",
            "/api/v1/server/status",
        };
        var answers = new List<string>();
        var allRefused = true;
        foreach (var address in addresses)
        {
            var response = await admin.Context.APIRequest.GetAsync(Url(address), new APIRequestContextOptions { Headers = headers });
            answers.Add($"{response.Status}");
            allRefused &= response.Status == 403;
        }

        run.Check(allRefused, $"{Tag} with a real admin login, the browser gets 403 for the month list, the timeline, the trash, a thumbnail, an original and server/status ({string.Join(", ", answers)})");
        var link = await admin.Context.APIRequest.GetAsync(withoutSignature, new APIRequestContextOptions { Headers = headers });
        run.Check(link.Status is 403 or 404, $"{Tag} a real photo's file address with the admin's login but no signature gives {link.Status}");
        var pairing = await admin.Context.APIRequest.PostAsync(Url("/api/v1/devices/pairing-codes"), new APIRequestContextOptions { Headers = headers });
        run.Check(pairing.Status == 403, $"{Tag} the admin cannot make a pairing code ({pairing.Status})");
    }

    // ---- 10. a member's side: no admin pages, "Change password" ----

    private async Task MemberSidesAsync(IPage member)
    {
        var run = _run;
        await member.GotoAsync(Url("/admin/users"));
        await member.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Page not found" }).WaitForAsync(Opts);
        run.Check(await member.GetByTestId("users-table").CountAsync() == 0, $"{Tag} a member who opens /admin/users sees \"Page not found\" and no table");
        await member.GotoAsync(Url("/admin/report"));
        await member.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Page not found" }).WaitForAsync(Opts);
        run.Check(true, $"{Tag} the same for /admin/report");
        await member.GotoAsync(Url("/"));
        await member.GetByTestId("user-name").WaitForAsync(Opts);
        run.Check(await member.GetByTestId("nav-photos").IsVisibleAsync() && await member.GetByTestId("nav-connect-phone").IsVisibleAsync() && await member.GetByTestId("nav-password").IsVisibleAsync(),
            $"{Tag} the member's own pages are unchanged (Photos, Trash, Connect a phone, Password)");

        // check-anna changes her password on the page: wrong current, not the same, good; this browser stays logged in, another phone is signed out.
        const string third = "Anna-third-secret-88";
        var page = await run.NewPageAsync(1280, 800);
        await LoginPageAsync(page, _anna);
        using var otherLogin = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = _anna.Password, DeviceName = "Other phone" });
        var other = await otherLogin.Content.ReadFromJsonAsync<TokenResponse>();
        await page.GetByTestId("nav-password").ClickAsync();
        await page.GetByTestId("password-submit").WaitForAsync(Opts);
        run.Check(page.Url.EndsWith("/account/password", StringComparison.Ordinal), $"{Tag} the Password link opens /account/password");
        await FillPasswordPageAsync(page, "wrong current password", third, third);
        await page.GetByTestId("current-error").WaitForAsync(Opts);
        run.Check((await page.GetByTestId("current-error").InnerTextAsync()).Contains("not right", StringComparison.Ordinal), $"{Tag} a wrong current password says so, under its field");
        await FillPasswordPageAsync(page, _anna.Password, third, "different");
        await page.GetByTestId("new-error").WaitForAsync(Opts);
        run.Check((await page.GetByTestId("new-error").InnerTextAsync()).Contains("not the same", StringComparison.Ordinal), $"{Tag} two different new passwords: \"not the same\"");
        await FillPasswordPageAsync(page, _anna.Password, "short", "short");
        await page.WaitForFunctionAsync("() => (document.querySelector('[data-testid=new-error]')?.textContent || '').includes('at least')");
        run.Check(true, $"{Tag} a new password that is too short is refused with the server's words");
        await run.ScreenshotAsync(page, "A9-password-page-error-desktop.png");
        await FillPasswordPageAsync(page, _anna.Password, third, third);
        await page.GetByTestId("password-done").WaitForAsync(Opts);
        run.Check((await page.GetByTestId("password-done").InnerTextAsync()).Trim() == "Your password is changed. Your other phones and browsers are signed out.",
            $"{Tag} the page says \"Your password is changed. Your other phones and browsers are signed out.\"");
        await run.ScreenshotAsync(page, "A10-password-page-done-desktop.png");
        using var oldLogin = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = _anna.Password, DeviceName = "Check" });
        using var newLogin = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = third, DeviceName = "Check" });
        using var otherRefresh = await _anonymous.PostAsJsonAsync("api/v1/auth/refresh", new RefreshRequest { RefreshToken = other!.RefreshToken });
        run.Check(oldLogin.StatusCode == HttpStatusCode.Unauthorized && newLogin.StatusCode == HttpStatusCode.OK && otherRefresh.StatusCode == HttpStatusCode.Unauthorized,
            $"{Tag} the old password stops, the new one works, the other phone is signed out ({(int)oldLogin.StatusCode} / {(int)newLogin.StatusCode} / {(int)otherRefresh.StatusCode})");
        await page.GetByTestId("nav-trash").ClickAsync();
        await page.WaitForURLAsync("**/trash", new PageWaitForURLOptions { Timeout = 30_000 });
        run.Check(await page.GetByTestId("user-name").IsVisibleAsync() && !page.Url.Contains("/login", StringComparison.Ordinal), $"{Tag} this browser stays logged in");
        _anna = DevCredentials.Create(_anna.UserName, third);
    }

    private static async Task FillPasswordPageAsync(IPage page, string current, string next, string repeat)
    {
        await page.GetByTestId("current-password").FillAsync(current);
        await page.GetByTestId("new-password").FillAsync(next);
        await page.GetByTestId("repeat-password").FillAsync(repeat);
        await page.GetByTestId("password-submit").ClickAsync();
    }

    // ---- 11. the admin's own password ----

    private async Task AdminPasswordPageAsync(IPage admin)
    {
        var run = _run;
        const string newPassword = "Admin-new-secret-99";
        await admin.GetByTestId("nav-password").ClickAsync();
        await admin.GetByTestId("password-submit").WaitForAsync(Opts);
        await FillPasswordPageAsync(admin, _admin.Password, newPassword, newPassword);
        await admin.GetByTestId("password-done").WaitForAsync(Opts);
        using var oldLogin = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _admin.UserName, Password = _admin.Password, DeviceName = "Check" });
        using var newLogin = await _anonymous.PostAsJsonAsync("api/v1/auth/login", new LoginRequest { UserName = _admin.UserName, Password = newPassword, DeviceName = "Check" });
        run.Check(oldLogin.StatusCode == HttpStatusCode.Unauthorized && newLogin.StatusCode == HttpStatusCode.OK,
            $"{Tag} the admin changes the own password on the same page: old stops ({(int)oldLogin.StatusCode}), new works ({(int)newLogin.StatusCode})");
        await admin.GetByTestId("nav-users").ClickAsync();
        await admin.GetByTestId("users-table").WaitForAsync(Opts);
        run.Check(admin.Url.EndsWith("/admin/users", StringComparison.Ordinal), $"{Tag} the admin stays logged in in this browser");
        _admin = DevCredentials.Create(_admin.UserName, newPassword);
        await DevApi.LoginAsync(_adminApi, _admin, CancellationToken.None);
    }
}
