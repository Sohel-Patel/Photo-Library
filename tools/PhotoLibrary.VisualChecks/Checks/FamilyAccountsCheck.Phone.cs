using Microsoft.Playwright;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Admin.Users;
using System.Net.Http.Json;

namespace PhotoLibrary.VisualChecks.Checks;

public sealed partial class FamilyAccountsCheck
{
    private const string PhoneTag = "[phone]";

    /// <summary>Phone size (390 x 844, touch): cards instead of the table, dialogs and menus inside the screen, nothing sticks out, big buttons.</summary>
    private async Task PhoneAsync(CancellationToken token)
    {
        var run = _run;
        var page = await run.NewPageAsync(390, 844, isMobile: true);
        await LoginPageAsync(page, _admin);
        await page.GetByTestId("users-cards").WaitForAsync(Opts);

        run.Check(!await page.GetByTestId("users-table").IsVisibleAsync() && await page.GetByTestId("users-cards").IsVisibleAsync(),
            $"{PhoneTag} the users page shows cards, not the table");
        await PhoneNumbersAsync(page);
        await run.ScreenshotAsync(page, "B1-users-phone.png", fullPage: true);
        await SmallButtonsAsync(page, $"{PhoneTag} users page");

        // The menu and the dialogs of one card fit on the screen.
        await OpenMenuAsync(page, _anna.UserName, phone: true);
        await run.ScreenshotAsync(page, "B2-menu-phone.png");
        await InsideScreenAsync(page, Item(page, _anna.UserName, true).GetByTestId("action-quota"), "the action menu");
        await SmallButtonsAsync(page, $"{PhoneTag} action menu");

        await Item(page, _anna.UserName, true).GetByTestId("action-quota").TapAsync();
        await page.GetByTestId("confirm-dialog").WaitForAsync(Opts);
        await run.ScreenshotAsync(page, "B3-quota-dialog-phone.png");
        await InsideScreenAsync(page, page.GetByTestId("confirm-dialog"), "the limit dialog");
        await InsideScreenAsync(page, page.GetByTestId("confirm-ok"), "its OK button");
        await page.GetByTestId("quota-none").UncheckAsync();
        await page.GetByTestId("quota-input").FillAsync("0.000002");
        await page.GetByTestId("quota-warning").WaitForAsync(Opts);
        await InsideScreenAsync(page, page.GetByTestId("confirm-dialog"), "the limit dialog with its warning");
        await SmallButtonsAsync(page, $"{PhoneTag} limit dialog");
        await page.GetByTestId("confirm-ok").TapAsync();
        await WaitForDialogGoneAsync(page);
        await NoticeAsync(page);
        var limited = await ApiUserAsync(_anna.UserName);
        run.Check(limited.QuotaBytes is not null, $"{PhoneTag} a limit set by touch is saved ({limited.QuotaBytes} bytes)");
        await run.ScreenshotAsync(page, "B4-quota-saved-phone.png");

        // Put it back to "No limit".
        await StartActionAsync(page, _anna.UserName, "action-quota", phone: true);
        await page.GetByTestId("quota-none").CheckAsync();
        await page.GetByTestId("confirm-ok").TapAsync();
        await WaitForDialogGoneAsync(page);
        run.Check((await ApiUserAsync(_anna.UserName)).QuotaBytes is null, $"{PhoneTag} \"No limit\" removes it again");

        // The reset-password dialog with the keyboard-sized screen.
        await StartActionAsync(page, _anna.UserName, "action-password", phone: true);
        await page.GetByTestId("reset-new").FillAsync("short");
        await page.GetByTestId("reset-repeat").FillAsync("other");
        await page.GetByTestId("confirm-ok").TapAsync();
        await page.GetByTestId("dialog-error").WaitForAsync(Opts);
        await run.ScreenshotAsync(page, "B5-reset-password-phone.png");
        await InsideScreenAsync(page, page.GetByTestId("confirm-dialog"), "the password dialog with its error");
        await InsideScreenAsync(page, page.GetByTestId("confirm-ok"), "its OK button");
        await page.GetByTestId("confirm-cancel").TapAsync();
        await WaitForDialogGoneAsync(page);

        // Delete is off for an account with photos, and the reason is readable on the card.
        await OpenMenuAsync(page, _anna.UserName, phone: true);
        var card = Item(page, _anna.UserName, true);
        run.Check(await card.GetByTestId("action-delete").IsDisabledAsync() && (await card.GetByTestId("delete-reason").InnerTextAsync()).Contains("Turn it off instead", StringComparison.Ordinal),
            $"{PhoneTag} \"Delete account\" is off for an account with photos, and the card says why");
        await run.ScreenshotAsync(page, "B6-delete-blocked-phone.png");
        run.Check(await NothingSticksOutAsync(page), $"{PhoneTag} nothing sticks out to the side");

        await ConnectionsPhoneAsync(page); // task 5.4g
        await InvitesPhoneAsync(page, token);

        // Report page.
        await page.GetByTestId("nav-report").TapAsync();
        await page.GetByTestId("report-totals").WaitForAsync(Opts);
        await page.GetByTestId("report-cards").WaitForAsync(Opts);
        await run.ScreenshotAsync(page, "B7-report-phone.png", fullPage: true);
        run.Check(await NothingSticksOutAsync(page), $"{PhoneTag} the report page: nothing sticks out to the side");
        await SmallButtonsAsync(page, $"{PhoneTag} report page");

        // Password page.
        await page.GetByTestId("nav-password").TapAsync();
        await page.GetByTestId("password-submit").WaitForAsync(Opts);
        await run.ScreenshotAsync(page, "B8-password-phone.png", fullPage: true);
        await InsideScreenAsync(page, page.GetByTestId("password-submit"), "the Change password button");
        run.Check(await NothingSticksOutAsync(page), $"{PhoneTag} the password page: nothing sticks out to the side");
        await SmallButtonsAsync(page, $"{PhoneTag} password page");
        await page.CloseAsync();
    }

    /// <summary>The element is fully inside the window (no part cut off at the sides or the bottom).</summary>
    private async Task InsideScreenAsync(IPage page, ILocator element, string what)
    {
        var box = await element.BoundingBoxAsync();
        var size = page.ViewportSize!;
        var inside = box is not null && box.X >= -0.5 && box.Y >= -0.5 && box.X + box.Width <= size.Width + 0.5 && box.Y + box.Height <= size.Height + 0.5;
        _run.Check(inside, $"{PhoneTag} {what} is inside the screen ({(box is null ? "no box" : $"x {box.X:0}..{box.X + box.Width:0}, y {box.Y:0}..{box.Y + box.Height:0} of {size.Width} x {size.Height}")})");
    }

    /// <summary>Every visible button and link in the page is at least 44 px high (a finger).</summary>
    private async Task SmallButtonsAsync(IPage page, string where)
    {
        var small = await page.EvaluateAsync<string[]>(@"() => [...document.querySelectorAll('button, a[href], input[type=checkbox], input[type=text], input[type=password]')]
            .filter(e => { const r = e.getBoundingClientRect(); const s = getComputedStyle(e); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; })
            .filter(e => (e.closest('label') ?? e).getBoundingClientRect().height < 43.5 && !e.closest('.sr-only'))
            .map(e => (e.getAttribute('data-testid') || e.textContent.trim().slice(0, 20) || e.tagName) + ' ' + Math.round(e.getBoundingClientRect().height))");
        _run.Check(small.Length == 0, $"{where}: every button, link and field is at least 44 px high{(small.Length == 0 ? "" : ": too small: " + string.Join(", ", small))}");
    }
}

public sealed partial class FamilyAccountsCheck
{
    /// <summary>Every card shows the same numbers as the API (the desktop run changed some accounts, so nothing is assumed about them).</summary>
    private async Task PhoneNumbersAsync(IPage page)
    {
        var api = await ApiUsersAsync();
        foreach (var user in api.Where(u => u.Role != PhotoLibrary.Contracts.Auth.Roles.Admin))
        {
            var card = Item(page, user.UserName, true);
            await card.WaitForAsync(Opts);
            var photos = (await card.GetByTestId("card-photos").InnerTextAsync()).Trim();
            var videos = (await card.GetByTestId("card-videos").InnerTextAsync()).Trim();
            var trash = (await card.GetByTestId("card-trash").InnerTextAsync()).Trim();
            var used = (await card.GetByTestId("card-used").InnerTextAsync()).Trim();
            _run.Check(photos == user.PhotoCount.ToString() && videos == user.VideoCount.ToString() && trash == user.TrashCount.ToString() && SizeTextMatches(used, user.UsedBytes),
                $"{PhoneTag} card of {user.UserName}: {photos} photos, {videos} videos, {trash} in the trash, \"{used}\" used (same as the API)");
        }

        var adminCard = Item(page, api[0].UserName, true);
        _run.Check(await adminCard.GetByTestId("admin-no-actions").CountAsync() == 1, $"{PhoneTag} the admin's card offers no actions");
        _run.Check(await NothingSticksOutAsync(page), $"{PhoneTag} nothing sticks out to the side");
    }
}
