using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.4 in check 4.6: "Phone connections" on the Users page, and closing the "new security key" warning.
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

    private async Task ConnectionsAsync(IPage admin, CancellationToken token)
    {
        var run = _run;
        await LoginAsPhoneAsync(_server, PlainPhone, token); // plain, from this computer: the server saves it as not encrypted
        await LoginAsPhoneAsync(new Uri($"https://localhost:{_httpsPort}/"), EncryptedPhone, token);
        await admin.ReloadAsync();
        await admin.GetByTestId("connection-list").WaitForAsync(Opts);

        var status = (await Connection(admin, PlainPhone).GetByTestId("connection-status").InnerTextAsync()).Trim();
        run.Check(status == "Needs the update" && await Connection(admin, EncryptedPhone).CountAsync() == 0,
            $"{Tag} the Users page lists only the phone that still needs the update: \"{status}\"");
        run.Check(await admin.GetByTestId("only-encrypted-button").CountAsync() == 0, $"{Tag} there is no switch any more");

        // This server listens on this computer only, so it has no address for another device: a pretend one, to judge the page.
        await admin.RouteAsync("**/api/v1/admin/encryption", PretendWebAddressAsync);
        await admin.ReloadAsync();
        await admin.GetByTestId("web-qr").WaitForAsync(Opts);
        run.Check((await admin.GetByTestId("web-addresses").InnerTextAsync()).Trim() == PretendWebAddress, $"{Tag} the page shows the secure address for other devices, with a QR code");
        await run.ScreenshotAsync(admin, "A8b-connections-desktop.png", fullPage: true);
        await admin.UnrouteAsync("**/api/v1/admin/encryption");

        await NewKeyWarningAsync(admin);
    }

    private const string PretendWebAddress = "https://192.168.1.20:5443/";

    private static async Task PretendWebAddressAsync(IRoute route)
    {
        var answer = await route.FetchAsync();
        var body = JsonNode.Parse(await answer.TextAsync())!.AsObject();
        body["webAddresses"] = new JsonArray(PretendWebAddress);
        await route.FulfillAsync(new RouteFulfillOptions { Response = answer, Body = body.ToJsonString() });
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
        await page.RouteAsync("**/api/v1/admin/encryption", PretendWebAddressAsync);
        await page.ReloadAsync();
        await page.GetByTestId("web-qr").WaitForAsync(Opts);
        await page.GetByTestId("web-qr").ScrollIntoViewIfNeededAsync();
        await _run.ScreenshotAsync(page, "B6b-connections-phone.png");
        await InsideScreenAsync(page, page.GetByTestId("web-qr"), "the QR code of the secure address");
        await SmallButtonsAsync(page, $"{PhoneTag} phone connections");
        _run.Check(await NothingSticksOutAsync(page), $"{PhoneTag} phone connections: nothing sticks out to the side");
        await page.UnrouteAsync("**/api/v1/admin/encryption");
    }
}
