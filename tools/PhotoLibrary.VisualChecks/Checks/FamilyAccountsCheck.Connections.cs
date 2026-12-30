using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.4g in check 4.6 Part A: "Phone connections" on the Users page, the switch, and closing the "new security key" warning.
/// A refused phone on the home network cannot be made here (this server listens on this computer only): the server's own tests do that.
/// </summary>
public sealed partial class FamilyAccountsCheck
{
    private const string PlainPhone = "Old phone";
    private const string EncryptedPhone = "New phone";
    private const string NewKeyWarning = "This server has a new security key. Copy the old key file back, or connect every phone again.";
    private readonly int _httpsPort = PublishedServer.FindFreePort();

    private string[] HttpsArguments => ["--HttpsPort", _httpsPort.ToString(CultureInfo.InvariantCulture)];

    private async Task LoginAsPhoneAsync(Uri server, string phone, CancellationToken token)
    {
        // Only for this check: the certificate is the server's own, and the phone app's key check has its own checks (5.4).
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        using var http = new HttpClient(handler) { BaseAddress = server };
        using var login = await http.PostAsJsonAsync(
            "api/v1/auth/login", new LoginRequest { UserName = _anna.UserName, Password = _anna.Password, DeviceName = phone }, token);
        login.EnsureSuccessStatusCode();
    }

    private static ILocator Connection(IPage page, string phone) => page.GetByTestId("connection").Filter(new LocatorFilterOptions { HasText = phone });

    private async Task<bool> OnlyEncryptedOnServerAsync() =>
        (await _adminApi.GetFromJsonAsync<EncryptionResponse>("api/v1/admin/encryption"))!.OnlyEncrypted;

    private async Task ConnectionsAsync(IPage admin, CancellationToken token)
    {
        var run = _run;
        await LoginAsPhoneAsync(_server, PlainPhone, token);
        await LoginAsPhoneAsync(new Uri($"https://localhost:{_httpsPort}/"), EncryptedPhone, token);
        await admin.ReloadAsync();
        await admin.GetByTestId("connection-list").WaitForAsync(Opts);

        var plain = (await Connection(admin, PlainPhone).GetByTestId("connection-status").InnerTextAsync()).Trim();
        var encrypted = (await Connection(admin, EncryptedPhone).GetByTestId("connection-status").InnerTextAsync()).Trim();
        run.Check(plain == "Not encrypted: update the app" && encrypted == "Encrypted", $"{Tag} the Users page names both phones: \"{plain}\" and \"{encrypted}\"");
        run.Check((await admin.GetByTestId("only-encrypted-state").InnerTextAsync()).Trim() == "Off" && !await OnlyEncryptedOnServerAsync(),
            $"{Tag} the switch \"Only encrypted connections for phones\" is off by default");
        await run.ScreenshotAsync(admin, "A8b-connections-desktop.png", fullPage: true);

        await admin.GetByTestId("only-encrypted-button").ClickAsync();
        await admin.GetByTestId("confirm-dialog").WaitForAsync(Opts);
        var names = await admin.GetByTestId("not-encrypted-names").InnerTextAsync();
        run.Check(names.Contains($"{_anna.UserName}: {PlainPhone}", StringComparison.Ordinal) && !names.Contains(EncryptedPhone, StringComparison.Ordinal),
            $"{Tag} before it is turned on, the question names the phones that are not encrypted yet, and only these");
        run.Note((await admin.GetByTestId("confirm-message").InnerTextAsync()).Trim());
        await run.ScreenshotAsync(admin, "A8b-question-desktop.png");
        await admin.GetByTestId("confirm-cancel").ClickAsync();
        await WaitForDialogGoneAsync(admin);
        run.Check(!await OnlyEncryptedOnServerAsync(), $"{Tag} Cancel leaves it off");

        await admin.GetByTestId("only-encrypted-button").ClickAsync();
        await ConfirmAsync(admin);
        await WaitForTextAsync(admin.GetByTestId("only-encrypted-state"), "On");
        run.Check(await OnlyEncryptedOnServerAsync(), $"{Tag} \"Turn on\" turns it on");
        await admin.ReloadAsync();
        await WaitForTextAsync(admin.GetByTestId("only-encrypted-state"), "On");
        run.Check(true, $"{Tag} on the server PC (localhost, plain HTTP) the page still opens and still says On");

        await admin.GetByTestId("only-encrypted-button").ClickAsync();
        await ConfirmAsync(admin);
        await WaitForTextAsync(admin.GetByTestId("only-encrypted-state"), "Off");
        run.Check(!await OnlyEncryptedOnServerAsync(), $"{Tag} it can be turned off again");

        await NewKeyWarningAsync(admin);
    }

    /// <summary>
    /// Only the PAGE is judged here, with a pretend answer that has the warning. That the real server gives the warning, and that it stays closed
    /// until the key changes again, is tested with a real server process (<c>NewKeyWarning_StaysClosed_UntilTheKeyChangesAgain</c>).
    /// </summary>
    private async Task NewKeyWarningAsync(IPage admin)
    {
        var closed = false;
        await admin.RouteAsync("**/api/v1/admin/overview", async route =>
        {
            var answer = await route.FetchAsync();
            var overview = JsonNode.Parse(await answer.TextAsync())!.AsObject();
            overview["warnings"] = closed ? new JsonArray() : new JsonArray(NewKeyWarning);
            overview["newKeyWarning"] = closed ? null : NewKeyWarning;
            await route.FulfillAsync(new RouteFulfillOptions { Response = answer, Body = overview.ToJsonString() });
        });
        await admin.RouteAsync("**/api/v1/admin/new-key-warning/close", async route =>
        {
            closed = true;
            await route.ContinueAsync();
        });

        await admin.GetByTestId("nav-report").ClickAsync();
        await admin.GetByTestId("security-warning").WaitForAsync(Opts);
        _run.Check(true, $"{Tag} the Report page shows the \"new security key\" warning too");
        await admin.GetByTestId("nav-users").ClickAsync();
        await admin.GetByTestId("users-table").WaitForAsync(Opts);
        await admin.GetByTestId("security-warning").WaitForAsync(Opts);
        var button = admin.GetByTestId("close-new-key-warning");
        _run.Check((await button.InnerTextAsync()).Trim() == "Close. I will connect every phone again", $"{Tag} its button says that the phones must be connected again");
        await _run.ScreenshotAsync(admin, "A8c-new-key-warning-desktop.png");
        await button.ClickAsync();
        await admin.GetByTestId("security-warning").WaitForAsync(Gone);
        _run.Check(true, $"{Tag} the button closes the warning");
        await admin.UnrouteAsync("**/api/v1/admin/overview");
        await admin.UnrouteAsync("**/api/v1/admin/new-key-warning/close");
    }

    private async Task ConnectionsPhoneAsync(IPage page)
    {
        await page.GetByTestId("connections").ScrollIntoViewIfNeededAsync();
        await page.GetByTestId("only-encrypted-button").TapAsync();
        await page.GetByTestId("confirm-dialog").WaitForAsync(Opts);
        await _run.ScreenshotAsync(page, "B6b-only-encrypted-question-phone.png");
        await InsideScreenAsync(page, page.GetByTestId("confirm-dialog"), "the question about encrypted connections");
        await InsideScreenAsync(page, page.GetByTestId("confirm-ok"), "its OK button");
        await SmallButtonsAsync(page, $"{PhoneTag} phone connections");
        await page.GetByTestId("confirm-cancel").TapAsync();
        await WaitForDialogGoneAsync(page);
        _run.Check(await NothingSticksOutAsync(page), $"{PhoneTag} phone connections: nothing sticks out to the side");
    }
}
