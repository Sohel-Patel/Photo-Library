using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>Task 4.6f: the admin's Invites page (desktop and phone size) and the /invite page.</summary>
public sealed partial class FamilyAccountsCheck
{
    /// <summary>The address the invite links must start with (the setting <c>PairingAddresses:0</c> of the check's server; the page itself is opened at localhost, which must never go into a QR code).</summary>
    private const string FixedInviteAddress = "http://127.0.0.1:5999";

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <summary>Clicks the button that makes an invite and returns the API's answer (null when it was not a 201).</summary>
    private static async Task<InviteCreatedResponse?> MakeInviteAsync(IPage page, bool phone)
    {
        var response = await page.RunAndWaitForResponseAsync(
            () => phone ? page.GetByTestId("make-invite").TapAsync() : page.GetByTestId("make-invite").ClickAsync(),
            r => r.Url.EndsWith("/api/v1/admin/invites", StringComparison.Ordinal) && r.Request.Method == "POST",
            new PageRunAndWaitForResponseOptions { Timeout = 30_000 });
        return response.Status == 201 ? (await response.JsonAsync())?.Deserialize<InviteCreatedResponse>(WebJson) : null;
    }

    private async Task<List<InviteListItem>> ApiInvitesAsync() =>
        await _adminApi.GetFromJsonAsync<List<InviteListItem>>("api/v1/admin/invites") ?? [];

    private static ILocator ListItemWith(IPage page, string label) =>
        page.GetByTestId("invite-item").Filter(new LocatorFilterOptions { HasTextString = label });

    /// <summary>Reads the QR picture on the page back with ZXing (like a phone would).</summary>
    private static async Task<string?> ReadQrAsync(IPage page)
    {
        var qr = page.GetByTestId("invite-qr");
        await qr.WaitForAsync(Opts);
        await page.WaitForFunctionAsync("() => { const i = document.querySelector('[data-testid=invite-qr]'); return i && i.complete && i.naturalWidth > 0; }");
        return QrReader.Decode(await qr.ScreenshotAsync());
    }

    // ---- the desktop run: the whole story of the page ----

    private async Task InvitesDesktopAsync(IPage page, CancellationToken token)
    {
        var run = _run;
        const string tag = "[desktop invites]";
        run.ExpectErrorAnswer("/api/v1/invites/accept", 401); // this check uses a cancelled invite on purpose
        var requests = new List<IRequest>();
        page.Request += (_, request) => requests.Add(request);

        // ---- the top bar link and the page: nothing is made before the click ----
        await page.GotoAsync(Url("/admin/users"));
        await page.GetByTestId("users-table").WaitForAsync(Opts);
        run.Check(await page.GetByTestId("nav-invites").IsVisibleAsync(), $"{tag} the admin's top bar has an Invites link");
        await page.GetByTestId("nav-invites").ClickAsync();
        await page.GetByTestId("invite-steps").WaitForAsync(Opts);
        await page.GetByTestId("invite-list").WaitForAsync(Opts);
        run.Check(page.Url.EndsWith("/admin/invites", StringComparison.Ordinal), $"{tag} the link opens /admin/invites");
        run.Check(await page.GetByTestId("make-invite").IsVisibleAsync() && await page.GetByTestId("invite-label").IsVisibleAsync() && await page.GetByTestId("invite-qr").CountAsync() == 0,
            $"{tag} the page shows the steps, the label box and \"Make an invite\"; no QR code yet");
        run.Check(!requests.Any(r => r.Method == "POST" && r.Url.EndsWith("/api/v1/admin/invites", StringComparison.Ordinal)),
            $"{tag} opening the page made no invite (no POST to admin/invites)");
        var steps = await page.GetByTestId("invite-steps").InnerTextAsync();
        run.Check(steps.Contains("Scan QR code", StringComparison.Ordinal), $"{tag} the steps tell the person to tap \"Scan QR code\"");

        // The invites made by the check's own setup are in the list, with the name of the member each one made.
        var usedRows = await page.Locator("[data-testid=invite-item][data-invite-state=Used]").AllInnerTextsAsync();
        // check-ben was deleted by the delete step (an empty account), so his invite says only "Used"; the two members that still exist are named.
        var benGone = !(await ApiUsersAsync()).Any(u => u.UserName == _ben.UserName);
        run.Check(new[] { _member.UserName, _anna.UserName }.All(name => usedRows.Any(r => r.Contains($"Used by {name}", StringComparison.Ordinal)))
                  && (!benGone || usedRows.Any(r => r.Contains("check-ben", StringComparison.Ordinal) && !r.Contains("Used by", StringComparison.Ordinal))),
            $"{tag} the list shows \"Used by <name>\" for the members that exist, and only \"Used\" for the one that was deleted");
        await run.ScreenshotAsync(page, "C1-invites-empty-desktop.png", fullPage: true);

        // ---- make an invite with a label ----
        await page.GetByTestId("invite-label").FillAsync("Check Mum");
        var first = await MakeInviteAsync(page, phone: false);
        run.Check(first is not null, $"{tag} \"Make an invite\" made an invite (201)");
        if (first is null)
        {
            return;
        }

        var decoded = await ReadQrAsync(page);
        var link = first.InviteLink;
        run.Check(decoded == link, $"{tag} the QR picture on the page, read back with ZXing, is exactly the link the API made");
        run.Check(link.StartsWith(FixedInviteAddress + "/invite#v=1&id=", StringComparison.Ordinal), $"{tag} the QR text starts with the setting's address and /invite#v=1&id=");
        run.Check(!link.Contains("localhost", StringComparison.OrdinalIgnoreCase) && !link.Contains("127.0.0.1:" + _server.Port, StringComparison.Ordinal),
            $"{tag} no localhost and no address of the page's own port in the QR (the page was opened at localhost)");
        run.Check(!link.Contains(_admin.Password, StringComparison.Ordinal) && !link.Contains(_member.Password, StringComparison.Ordinal)
                  && !link.Contains(_admin.UserName, StringComparison.OrdinalIgnoreCase) && !link.Contains(_member.UserName, StringComparison.OrdinalIgnoreCase),
            $"{tag} no password and no user name is in the QR text");
        var code = CheckAccounts.CodeOf(link);
        run.Check(code.Length == 22, $"{tag} the secret code in it has 22 characters");
        run.Check(!(await page.ContentAsync()).Contains(code, StringComparison.Ordinal), $"{tag} the secret code is not written anywhere in the page's text (only inside the picture)");
        var addressTexts = await page.GetByTestId("invite-address").AllInnerTextsAsync();
        run.Check(addressTexts.Contains(FixedInviteAddress), $"{tag} the address is also shown as text for typing: {string.Join(", ", addressTexts)}");
        var shownLabel = await page.GetByTestId("invite-shown-label").InnerTextAsync();
        run.Check(shownLabel.Contains("Check Mum", StringComparison.Ordinal), $"{tag} the page names who the invite is for: \"{shownLabel.Trim()}\"");
        run.Check(await page.GetByTestId("invite-label").InputValueAsync() == "", $"{tag} the label box is empty again for the next invite");

        var first1 = await page.GetByTestId("invite-countdown").InnerTextAsync();
        run.Check(Regex.IsMatch(first1, @"\b(59:\d\d|60:00)\b"), $"{tag} the time left is shown (the invite lives 60 minutes): \"{first1.Trim()}\"");
        await Task.Delay(2500, token);
        var later = await page.GetByTestId("invite-countdown").InnerTextAsync();
        run.Check(later != first1, $"{tag} the countdown moves (\"{first1.Trim()}\" then \"{later.Trim()}\")");
        run.Check(await NothingSticksOutAsync(page), $"{tag} nothing sticks out to the side");
        await run.ScreenshotAsync(page, "C2-invite-qr-desktop.png", fullPage: true);

        // ---- the list ----
        var row = ListItemWith(page, "Check Mum");
        await row.First.WaitForAsync(Opts);
        var rowText = await row.First.InnerTextAsync();
        run.Check(Regex.IsMatch(rowText, @"Waiting, (59|60) minutes left") && await row.First.GetByTestId("invite-cancel").CountAsync() == 1,
            $"{tag} the list shows the new invite with its label, the minutes left and a Cancel button: \"{rowText.Replace('\n', ' ')}\"");
        var apiList = await ApiInvitesAsync();
        run.Check(apiList.Count == await page.GetByTestId("invite-item").CountAsync(),
            $"{tag} the list on the page has as many rows as the API ({apiList.Count})");
        run.Check(!JsonSerializer.Serialize(apiList).Contains(code, StringComparison.Ordinal) && !(await page.GetByTestId("invite-list").InnerTextAsync()).Contains(code, StringComparison.Ordinal),
            $"{tag} neither the API's list nor the page's list holds the secret code");

        // ---- a second invite while the first is open (several may be open) ----
        run.Check(await page.GetByTestId("invite-another-hint").IsVisibleAsync(), $"{tag} while an invite waits, the page says that making another one hides the code");
        var second = await MakeInviteAsync(page, phone: false);
        run.Check(second is not null && second.Id != first.Id, $"{tag} \"Make another invite\" made a second invite");
        if (second is null)
        {
            return;
        }

        await page.GetByTestId("invite-qr").WaitForAsync(Opts);
        run.Check(await ReadQrAsync(page) == second.InviteLink, $"{tag} the page now shows the second invite's QR code (read back with ZXing)");
        var open = (await ApiInvitesAsync()).Where(i => i.State == InviteStates.Waiting).ToList();
        run.Check(open.Count == 2, $"{tag} both invites are open at once (the first one was NOT cancelled): API says {open.Count} waiting");
        run.Check(await page.GetByTestId("invite-item").Filter(new LocatorFilterOptions { HasTextString = "No label" }).CountAsync() == 1,
            $"{tag} the invite without a label is called \"No label\" in the list");

        // ---- cancel the first one from the list ----
        await row.First.GetByTestId("invite-cancel").ClickAsync();
        await ListItemWith(page, "Check Mum").First.Filter(new LocatorFilterOptions { HasTextString = "Cancelled" }).WaitForAsync(Opts);
        run.Check((await ApiInvitesAsync()).Single(i => i.Id == first.Id).State == InviteStates.Cancelled, $"{tag} \"Cancel invite\" in the list cancelled the first invite (API)");
        run.Check(await ListItemWith(page, "Check Mum").First.GetByTestId("invite-cancel").CountAsync() == 0, $"{tag} a cancelled invite has no Cancel button any more");
        run.Check(await page.GetByTestId("invite-qr").IsVisibleAsync(), $"{tag} the QR code of the second invite is still on the page");
        var cancelled = await TryAcceptAsync(code, "check-cancelled-invitee");
        run.Check(cancelled.Status == HttpStatusCode.Unauthorized && cancelled.Title == "This invite was cancelled.", $"{tag} the cancelled invite is refused by the server: {(int)cancelled.Status} \"{cancelled.Title}\"");

        // ---- a phone uses the second invite: the page names the new member ----
        var newcomer = DevCredentials.Create("check-newcomer", CheckAccounts.MadeUpPassword());
        var accepted = await TryAcceptAsync(CheckAccounts.CodeOf(second.InviteLink), newcomer.UserName, newcomer.Password);
        run.Check(accepted.Status == HttpStatusCode.OK, $"{tag} a phone uses the second invite (200 with tokens)");
        var usedBox = page.GetByTestId("invite-used");
        await usedBox.WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
        run.Check((await usedBox.InnerTextAsync()).Contains($"{newcomer.UserName} joined", StringComparison.Ordinal), $"{tag} within 10 s the page says \"{newcomer.UserName} joined with this invite\"");
        run.Check(await page.GetByTestId("invite-qr").CountAsync() == 0, $"{tag} the QR code is gone from the page once the invite was used");
        run.Check((await page.Locator("[data-testid=invite-item][data-invite-state=Used]").AllInnerTextsAsync()).Any(t => t.Contains($"Used by {newcomer.UserName}", StringComparison.Ordinal)),
            $"{tag} the list says \"Used by {newcomer.UserName}\"");
        await run.ScreenshotAsync(page, "C3-invite-used-desktop.png", fullPage: true);
        var again = await TryAcceptAsync(CheckAccounts.CodeOf(second.InviteLink), "check-second-try");
        run.Check(again.Status == HttpStatusCode.Unauthorized && again.Title == "This invite was already used.", $"{tag} the same invite a second time: \"{again.Title}\"");
        var newcomerRow = (await ApiUsersAsync()).SingleOrDefault(u => u.UserName == newcomer.UserName);
        run.Check(newcomerRow is { Role: Roles.User, PhotoCount: 0 }, $"{tag} the invite made a member (not an admin) with no photos");
        if (newcomerRow is not null)
        {
            using var removed = await ApiAsync(HttpMethod.Delete, $"api/v1/admin/users/{newcomerRow.Id:D}");
            run.Check(removed.StatusCode == HttpStatusCode.NoContent, $"{tag} the empty test account is deleted again (so the later steps see the same accounts)");
        }

        // ---- leaving the page cancels nothing ----
        var third = await MakeInviteAsync(page, phone: false);
        run.Check(third is not null, $"{tag} a third invite was made");
        await page.GetByTestId("nav-users").ClickAsync();
        await page.GetByTestId("users-table").WaitForAsync(Opts);
        run.Check(third is not null && (await ApiInvitesAsync()).Single(i => i.Id == third.Id).State == InviteStates.Waiting,
            $"{tag} leaving the page did NOT cancel the invite (API still says Waiting)");
        await page.GetByTestId("nav-invites").ClickAsync();
        await page.GetByTestId("invite-list").WaitForAsync(Opts);
        run.Check(await page.GetByTestId("invite-qr").CountAsync() == 0 && await page.Locator("[data-testid=invite-item][data-invite-state=Waiting]").CountAsync() == 1,
            $"{tag} coming back: no QR code (the secret is not kept), but the open invite is in the list");

        // ---- cancelling the one that is shown: the page says so ----
        var fourth = await MakeInviteAsync(page, phone: false);
        await page.GetByTestId("invite-qr").WaitForAsync(Opts);
        run.Check(fourth is not null, $"{tag} a fourth invite was made");
        // Cancel every open invite from the list (the shown one is among them), so the page ends clean.
        while (await page.GetByTestId("invite-cancel").CountAsync() > 0)
        {
            await page.GetByTestId("invite-cancel").First.ClickAsync();
            await Task.Delay(400, token);
        }

        await page.GetByTestId("invite-cancelled").WaitForAsync(Opts);
        run.Check(await page.GetByTestId("invite-qr").CountAsync() == 0 && (await ApiInvitesAsync()).All(i => i.State != InviteStates.Waiting),
            $"{tag} after cancelling the shown invite the page says it was cancelled, and no invite is left open");

        // ---- who may call the invite endpoints ----
        using (var anonymous = await _anonymous.GetAsync("api/v1/admin/invites", token))
        {
            run.Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, $"{tag} nobody logged in: GET admin/invites gives 401 ({(int)anonymous.StatusCode})");
        }

        using (var memberHttp = await LoginAsync(_member.UserName, _member.Password))
        {
            using var asMember = await memberHttp.GetAsync("api/v1/admin/invites", token);
            using var makeAsMember = await memberHttp.PostAsJsonAsync("api/v1/admin/invites", new InviteCreateRequest(), token);
            run.Check(asMember.StatusCode == HttpStatusCode.Forbidden && makeAsMember.StatusCode == HttpStatusCode.Forbidden,
                $"{tag} a member cannot list or make invites (403 and 403: {(int)asMember.StatusCode}, {(int)makeAsMember.StatusCode})");
        }

        await InvitePageAsync();
    }

    private async Task<(HttpStatusCode Status, string? Title)> TryAcceptAsync(string code, string userName, string? password = null)
    {
        using var response = await _anonymous.PostAsJsonAsync("api/v1/invites/accept",
            new InviteAcceptRequest { Code = code, UserName = userName, Password = password ?? CheckAccounts.MadeUpPassword(), DeviceName = "Check phone" });
        string? title = null;
        if (!response.IsSuccessStatusCode)
        {
            title = (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("title", out var t) ? t.GetString() : null;
        }

        return (response.StatusCode, title);
    }

    // ---- the /invite page (a phone's camera app opens the QR link in a browser) ----

    private async Task InvitePageAsync()
    {
        var run = _run;
        const string tag = "[/invite]";
        var secret = "AbCdEfGhIjKlMnOpQrStUv";
        var page = await run.NewPageAsync(390, 844, isMobile: true);
        var requests = new List<IRequest>();
        page.Request += (_, request) => requests.Add(request);

        await page.GotoAsync(Url($"/invite#v=1&id=0123456789abcdef0123456789abcdef&code={secret}"));
        var text = page.GetByTestId("invite-instructions");
        await text.WaitForAsync(Opts);
        var words = await text.InnerTextAsync();
        run.Check(words.Contains("PhotoLibrary app", StringComparison.Ordinal) && words.Contains("Scan QR code", StringComparison.Ordinal),
            $"{tag} the page needs no login and tells the person to open the app and tap Scan QR code");
        run.Check(!requests.Any(r => r.Url.Contains(secret, StringComparison.Ordinal) || (r.PostData ?? "").Contains(secret, StringComparison.Ordinal)),
            $"{tag} no request carries the secret code (a browser does not send the part after #)");
        run.Check(!requests.Any(r => r.Url.Contains("/invites/", StringComparison.Ordinal)), $"{tag} the page asks the server nothing about invites");
        run.Check(await NothingSticksOutAsync(page), $"{tag} nothing sticks out to the side");
        await run.ScreenshotAsync(page, "C6-invite-page-phone.png");
        await page.CloseAsync();
    }

    // ---- the phone-size run: the page fits a small screen ----

    private async Task InvitesPhoneAsync(IPage page, CancellationToken token)
    {
        var run = _run;
        const string tag = "[phone invites]";
        await page.GetByTestId("nav-invites").TapAsync();
        await page.GetByTestId("invite-steps").WaitForAsync(Opts);
        await page.GetByTestId("invite-list").WaitForAsync(Opts);
        await run.ScreenshotAsync(page, "C4-invites-phone.png", fullPage: true);
        await SmallButtonsAsync(page, $"{tag} page");
        await page.GetByTestId("invite-label").FillAsync("Phone size label that is long, 40 chars max....");
        var typed = await page.GetByTestId("invite-label").InputValueAsync();
        run.Check(typed.Length <= InviteCreateRequest.MaxLabelLength, $"{tag} the label box stops at {InviteCreateRequest.MaxLabelLength} characters (typed {typed.Length})");
        var made = await MakeInviteAsync(page, phone: true);
        run.Check(made is not null, $"{tag} a tap on \"Make an invite\" made an invite");
        if (made is null)
        {
            return;
        }

        run.Check(await ReadQrAsync(page) == made.InviteLink, $"{tag} the QR picture, read back with ZXing, is the link the API made");
        await InsideScreenAsync(page, page.GetByTestId("invite-qr"), "the QR code");
        await InsideScreenAsync(page, page.GetByTestId("make-invite"), "the \"Make another invite\" button");
        var box = await page.GetByTestId("invite-qr").BoundingBoxAsync();
        run.Check(box is { Width: >= 200 }, $"{tag} the QR code is big enough to scan ({box?.Width:0} px wide)");
        run.Check(await NothingSticksOutAsync(page), $"{tag} nothing sticks out to the side");
        await SmallButtonsAsync(page, $"{tag} page with a QR code");
        await run.ScreenshotAsync(page, "C5-invite-qr-phone.png", fullPage: true);

        // Clean up: cancel every open invite made here.
        while (await page.GetByTestId("invite-cancel").CountAsync() > 0)
        {
            await page.GetByTestId("invite-cancel").First.TapAsync();
            await Task.Delay(400, token);
        }

        run.Check((await ApiInvitesAsync()).All(i => i.State != InviteStates.Waiting), $"{tag} Cancel by touch works (no invite is left open)");
    }
}
